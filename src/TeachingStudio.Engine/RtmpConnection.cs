using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace TeachingStudio.Engine;

/// <summary>The service answered, and does not take the stream: most often the stream key is wrong.</summary>
public sealed class StreamRefusedException(string message) : Exception(message);

/// <summary>The service closed the connection without a word instead of taking the stream.</summary>
public sealed class StreamEndedException(string step) : Exception($"It closed the connection at \"{step}\".");

/// <summary>
/// One connection to a live service (RTMP, encrypted with TLS for rtmps addresses): opens it with the stream key, then
/// sends pictures and sound. The key is only ever sent to the address given, and is in no message or log.
/// </summary>
internal sealed class RtmpConnection : IAsyncDisposable
{
    private const int SendChunk = 4096;
    private const byte SetChunkSize = 1, Acknowledgement = 3, UserControl = 4, WindowSize = 5, Sound = 8, Picture = 9, Data = 18, Command = 20;

    /// <summary>For tests against a server of their own with a certificate nobody signed.</summary>
    internal static RemoteCertificateValidationCallback? TestCertificates { get; set; }

    private readonly TcpClient _tcp;
    private readonly Stream _stream;
    private readonly string _key;
    private readonly SemaphoreSlim _sending = new(1);
    private readonly CancellationTokenSource _closing = new();
    private readonly Dictionary<double, TaskCompletionSource<object?>> _answers = [];
    private readonly TaskCompletionSource _published = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] _in = new byte[16384];
    private int _inAt, _inEnd;
    private long _received, _acknowledged;
    private uint _window = 2_500_000;
    private double _transaction;
    private uint _streamId;
    private StreamRefusedException? _refused;

    private RtmpConnection(TcpClient tcp, Stream stream, string key)
    {
        _tcp = tcp;
        _stream = stream;
        _key = key;
    }

    /// <summary>Completes when the connection ends, with the reason.</summary>
    public Task<string> Closed => _closed.Task;

    /// <param name="address">rtmp://host/app or rtmps://host/app</param>
    /// <param name="key">The stream key.</param>
    /// <param name="cancel">Gives up.</param>
    public static async Task<RtmpConnection> OpenAsync(Uri address, string key, CancellationToken cancel)
    {
        var secure = address.Scheme.Equals("rtmps", StringComparison.OrdinalIgnoreCase);
        // What waits is in our own queue, where it is seen, not in a large buffer of Windows.
        var tcp = new TcpClient { NoDelay = true, SendBufferSize = 256 * 1024 };
        RtmpConnection? connection = null;
        try
        {
            await tcp.ConnectAsync(address.Host, address.Port > 0 ? address.Port : secure ? 443 : 1935, cancel);
            Stream stream = tcp.GetStream();
            if (secure)
            {
                var tls = new SslStream(stream, false, TestCertificates);
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = address.Host }, cancel);
                stream = tls;
            }
            connection = new RtmpConnection(tcp, stream, key);
            await connection.HandshakeAsync(cancel);
            _ = connection.ListenAsync();
            await connection.PublishAsync(address, cancel);
            return connection;
        }
        catch
        {
            if (connection is not null) await connection.DisposeAsync();
            tcp.Dispose();
            throw;
        }
    }

    public Task SendAsync(StreamPacket packet, uint milliseconds, CancellationToken cancel) =>
        SendAsync(packet.IsVideo ? 6 : 4, packet.IsVideo ? Picture : Sound, _streamId, milliseconds, packet.Body, cancel);

    /// <summary>Describes the stream: size, frame rate, bitrates.</summary>
    public Task SendDescriptionAsync(IEnumerable<(string Name, object Value)> description, CancellationToken cancel) =>
        SendAsync(5, Data, _streamId, 0, Amf.Write("@setDataFrame", "onMetaData", new Amf.List(description)), cancel);

    /// <summary>Tells the service that the stream is over, then closes.</summary>
    public async Task EndAsync()
    {
        using var soon = new CancellationTokenSource(2000);
        try
        {
            await CommandAsync("FCUnpublish", soon.Token, null, _key);
            await CommandAsync("deleteStream", soon.Token, null, (double)_streamId);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { /* it is gone already */ }
    }

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync();
        _closed.TrySetResult("closed");
        _ = _published.Task.Exception; // looked at, whoever waited for it
        try { await _stream.DisposeAsync(); } catch (IOException) { /* it is closed either way */ }
        _tcp.Dispose();
    }

    // ------------------------------------------------------------------ opening

    private async Task HandshakeAsync(CancellationToken cancel)
    {
        var hello = new byte[1537];
        hello[0] = 3;
        Random.Shared.NextBytes(hello.AsSpan(9));
        await _stream.WriteAsync(hello, cancel);
        await _stream.FlushAsync(cancel);
        var theirs = new byte[1537];
        await _stream.ReadExactlyAsync(theirs, cancel);
        if (theirs[0] != 3) throw new IOException("The address did not answer like a live service.");
        await _stream.WriteAsync(theirs.AsMemory(1), cancel); // their bytes come back as proof
        await _stream.FlushAsync(cancel);
        await _stream.ReadExactlyAsync(theirs.AsMemory(1), cancel);
    }

    private async Task PublishAsync(Uri address, CancellationToken cancel)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, SendChunk);
        await SendAsync(2, SetChunkSize, 0, 0, size, cancel, chunk: 128);

        var app = address.AbsolutePath.Trim('/');
        await AskAsync("connect", cancel, new Amf.Object([("app", app), ("type", "nonprivate"), ("flashVer", "FMLE/3.0 (compatible; FMSc/1.0)"),
            ("tcUrl", address.GetLeftPart(UriPartial.Path).TrimEnd('/'))]));
        await CommandAsync("releaseStream", cancel, null, _key);
        await CommandAsync("FCPublish", cancel, null, _key);
        _streamId = (uint)(await AskAsync("createStream", cancel, [null]) as double? ?? 1);
        await SendAsync(5, Command, _streamId, 0, Amf.Write("publish", ++_transaction, null, _key, "live"), cancel);
        var done = await Task.WhenAny(_published.Task, _closed.Task).WaitAsync(cancel);
        if (done == _published.Task || _published.Task.IsFaulted) await _published.Task;
        else throw new StreamEndedException("publish");
    }

    private Task CommandAsync(string name, CancellationToken cancel, params object?[] arguments) =>
        SendAsync(3, Command, 0, 0, Amf.Write([name, ++_transaction, .. arguments]), cancel);

    /// <summary>Sends a command and waits for the value the service answers with.</summary>
    private async Task<object?> AskAsync(string name, CancellationToken cancel, params object?[] arguments)
    {
        var answer = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_answers) _answers[_transaction + 1] = answer;
        await CommandAsync(name, cancel, arguments);
        var done = await Task.WhenAny(answer.Task, _closed.Task).WaitAsync(cancel);
        if (done == answer.Task) return await answer.Task;
        throw _refused ?? new StreamEndedException(name) as Exception;
    }

    // ------------------------------------------------------------------ sending

    private async Task SendAsync(int channel, byte type, uint streamId, uint milliseconds, ReadOnlyMemory<byte> body, CancellationToken cancel, int chunk = SendChunk)
    {
        var message = Pack(channel, type, streamId, milliseconds, body.Span, chunk);
        await _sending.WaitAsync(cancel);
        try
        {
            await _stream.WriteAsync(message, cancel);
            await _stream.FlushAsync(cancel);
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>A message in chunks: a full header first, then one byte before every further chunk.</summary>
    internal static byte[] Pack(int channel, byte type, uint streamId, uint milliseconds, ReadOnlySpan<byte> body, int chunk = SendChunk)
    {
        var longTime = milliseconds >= 0xFFFFFF; // from 4 hours 40 minutes on, the time has a place of its own
        var chunks = Math.Max(1, (body.Length + chunk - 1) / chunk);
        var message = new byte[12 + body.Length + (chunks - 1) + (longTime ? 4 * chunks : 0)];
        var to = message.AsSpan();
        to[0] = (byte)channel;
        Write24(to[1..], longTime ? 0xFFFFFF : milliseconds);
        Write24(to[4..], (uint)body.Length);
        to[7] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(to[8..], streamId);
        to = to[12..];
        for (var i = 0; i < chunks; i++)
        {
            if (i > 0)
            {
                to[0] = (byte)(0xC0 | channel);
                to = to[1..];
            }
            if (longTime)
            {
                BinaryPrimitives.WriteUInt32BigEndian(to, milliseconds);
                to = to[4..];
            }
            var part = body.Slice(i * chunk, Math.Min(chunk, body.Length - i * chunk));
            part.CopyTo(to);
            to = to[part.Length..];
        }
        return message;
    }

    private static void Write24(Span<byte> to, uint value) => (to[0], to[1], to[2]) = ((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    // ------------------------------------------------------------------ listening

    private sealed class Incoming
    {
        public uint Time, Length;
        public byte Type;
        public bool LongTime;
        public byte[] Body = [];
        public int Have;
    }

    private async Task ListenAsync()
    {
        var reason = "the service closed the connection.";
        try
        {
            var channels = new Dictionary<int, Incoming>();
            var chunk = 128;
            var head = new byte[11];
            while (true)
            {
                await ReadAsync(head, 1);
                var format = head[0] >> 6;
                var channel = head[0] & 0x3F;
                if (channel == 0) { await ReadAsync(head, 1); channel = 64 + head[0]; }
                else if (channel == 1) { await ReadAsync(head, 2); channel = 64 + head[0] + head[1] * 256; }
                if (!channels.TryGetValue(channel, out var m)) channels[channel] = m = new Incoming();
                if (format < 3)
                {
                    await ReadAsync(head, format == 0 ? 11 : format == 1 ? 7 : 3);
                    m.Time = Read24(head);
                    m.LongTime = m.Time == 0xFFFFFF;
                    if (format < 2) (m.Length, m.Type) = (Read24(head.AsSpan(3)), head[6]);
                }
                if (m.LongTime) await ReadAsync(head, 4);
                if (m.Length > 1_000_000) throw new IOException("the service sent something that is not RTMP.");
                if (m.Have == 0) m.Body = new byte[m.Length];
                var part = Math.Min(chunk, (int)m.Length - m.Have);
                await ReadAsync(m.Body, part, m.Have);
                m.Have += part;
                if (m.Have < m.Length) continue;
                m.Have = 0;
                switch (m.Type)
                {
                    case SetChunkSize when m.Length >= 4: chunk = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(m.Body) & 0x7FFFFFFF, 1, 1 << 24); break;
                    case WindowSize when m.Length >= 4: _window = Math.Max(1000, BinaryPrimitives.ReadUInt32BigEndian(m.Body)); break;
                    case UserControl when m.Length >= 6 && m.Body[1] == 6: // "are you there?"
                        await SendAsync(2, UserControl, 0, 0, new byte[] { 0, 7, m.Body[2], m.Body[3], m.Body[4], m.Body[5] }, _closing.Token);
                        break;
                    case Command: Heard(Amf.Read(m.Body)); break;
                }
                if (_received - _acknowledged >= _window / 2)
                {
                    _acknowledged = _received;
                    var count = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(count, (uint)_received);
                    await SendAsync(2, Acknowledgement, 0, 0, count, _closing.Token);
                }
            }
        }
        catch (StreamRefusedException e)
        {
            _refused = e;
            _published.TrySetException(e);
            reason = e.Message;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or EndOfStreamException)
        {
            if (e is IOException and not EndOfStreamException && e.InnerException is SocketException socket) reason = socket.Message;
        }
        catch (Exception e)
        {
            reason = e.Message;
        }
        _closed.TrySetResult(reason);
    }

    private void Heard(List<object?> message)
    {
        if (message.Count < 2 || message[0] is not string name) return;
        switch (name)
        {
            case "_result" or "_error" when message[1] is double transaction:
                TaskCompletionSource<object?>? answer;
                lock (_answers) _answers.Remove(transaction, out answer);
                if (name == "_result") answer?.TrySetResult(message.ElementAtOrDefault(3));
                else if (answer is not null) throw new StreamRefusedException(Describe(message.ElementAtOrDefault(3)));
                break;
            case "onStatus":
                var info = message.ElementAtOrDefault(3) as Dictionary<string, object?>;
                if (info?.GetValueOrDefault("code") as string == "NetStream.Publish.Start") _published.TrySetResult();
                else if (info?.GetValueOrDefault("level") as string == "error") throw new StreamRefusedException(Describe(info));
                break;
        }
    }

    /// <summary>What the service says, without the key it may repeat.</summary>
    private string Describe(object? info)
    {
        var text = info is Dictionary<string, object?> d ? (d.GetValueOrDefault("description") ?? d.GetValueOrDefault("code")) as string : info as string;
        return string.IsNullOrWhiteSpace(text) ? "the service refused the stream." : text.Replace(_key, "…");
    }

    private static uint Read24(ReadOnlySpan<byte> from) => (uint)(from[0] << 16 | from[1] << 8 | from[2]);

    private async ValueTask ReadAsync(byte[] target, int count, int at = 0)
    {
        while (count > 0)
        {
            if (_inAt == _inEnd)
            {
                (_inAt, _inEnd) = (0, await _stream.ReadAsync(_in, _closing.Token));
                if (_inEnd == 0) throw new EndOfStreamException();
                _received += _inEnd;
            }
            var part = Math.Min(count, _inEnd - _inAt);
            Buffer.BlockCopy(_in, _inAt, target, at, part);
            _inAt += part;
            at += part;
            count -= part;
        }
    }
}

/// <summary>The values in RTMP commands (AMF0).</summary>
internal static class Amf
{
    public sealed record Object(IEnumerable<(string Name, object Value)> Fields);
    public sealed record List(IEnumerable<(string Name, object Value)> Fields);

    public static byte[] Write(params object?[] values)
    {
        var to = new MemoryStream();
        foreach (var value in values) Write(to, value);
        return to.ToArray();
    }

    private static void Write(MemoryStream to, object? value)
    {
        Span<byte> number = stackalloc byte[8];
        switch (value)
        {
            case null: to.WriteByte(5); break;
            case bool b: to.WriteByte(1); to.WriteByte(b ? (byte)1 : (byte)0); break;
            case string s: to.WriteByte(2); Name(to, s); break;
            case Object o: to.WriteByte(3); Fields(to, o.Fields); break;
            case List l:
                to.WriteByte(8);
                BinaryPrimitives.WriteInt32BigEndian(number, l.Fields.Count());
                to.Write(number[..4]);
                Fields(to, l.Fields);
                break;
            default:
                to.WriteByte(0);
                BinaryPrimitives.WriteDoubleBigEndian(number, Convert.ToDouble(value));
                to.Write(number);
                break;
        }
    }

    private static void Name(MemoryStream to, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        to.WriteByte((byte)(bytes.Length >> 8));
        to.WriteByte((byte)bytes.Length);
        to.Write(bytes);
    }

    private static void Fields(MemoryStream to, IEnumerable<(string Name, object Value)> fields)
    {
        foreach (var (name, value) in fields)
        {
            Name(to, name);
            Write(to, value);
        }
        to.Write([0, 0, 9]);
    }

    public static List<object?> Read(byte[] data)
    {
        var values = new List<object?>();
        var at = 0;
        try
        {
            while (at < data.Length) values.Add(ReadValue(data, ref at));
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException) { /* what was readable counts */ }
        return values;
    }

    private static object? ReadValue(byte[] data, ref int at)
    {
        switch (data[at++])
        {
            case 0:
                at += 8;
                return BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan(at - 8, 8));
            case 1: return data[at++] != 0;
            case 2: return ReadName(data, ref at);
            case 3: return ReadFields(data, ref at);
            case 5 or 6: return null;
            case 8:
                at += 4;
                return ReadFields(data, ref at);
            case 10:
                at += 4;
                var list = new List<object?>();
                for (var left = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at - 4, 4)); left > 0; left--) list.Add(ReadValue(data, ref at));
                return list;
            default: throw new InvalidDataException();
        }
    }

    private static string ReadName(byte[] data, ref int at)
    {
        var length = data[at] << 8 | data[at + 1];
        at += 2 + length;
        return Encoding.UTF8.GetString(data, at - length, length);
    }

    private static Dictionary<string, object?> ReadFields(byte[] data, ref int at)
    {
        var fields = new Dictionary<string, object?>();
        while (true)
        {
            var name = ReadName(data, ref at);
            if (name.Length == 0 && data[at] == 9)
            {
                at++;
                return fields;
            }
            fields[name] = ReadValue(data, ref at);
        }
    }
}
