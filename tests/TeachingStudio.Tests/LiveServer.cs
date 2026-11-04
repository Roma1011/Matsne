using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TeachingStudio.Engine;

namespace TeachingStudio.Tests;

/// <summary>A live service on this computer, for tests: takes RTMP or RTMPS streams and keeps what it was sent.</summary>
internal sealed class LiveServer : IAsyncDisposable
{
    public enum Manner { Takes, SaysNo, HangsUp }

    public sealed record Piece(int Connection, byte Type, long Time, byte[] Body)
    {
        public bool IsPicture => Type == 9 && Body[1] == 1;
        public bool IsKey => IsPicture && Body[0] == 0x17;
        public bool IsSound => Type == 8 && Body[1] == 1;
    }

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2? _certificate;
    private readonly ConcurrentDictionary<int, TcpClient> _clients = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _connections;

    public LiveServer(bool secure = false)
    {
        if (secure)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
            _certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        }
        _listener.Start();
        Address = $"{(secure ? "rtmps" : "rtmp")}://localhost:{((IPEndPoint)_listener.LocalEndpoint).Port}/app";
        _ = AcceptAsync();
    }

    public string Address { get; }
    public Manner Behaves { get; set; } = Manner.Takes;
    /// <summary>Bytes per second it takes; 0: as fast as they come.</summary>
    public int Speed { get; set; }
    public ConcurrentQueue<Piece> Pieces { get; } = [];
    public ConcurrentQueue<string> Commands { get; } = [];
    public ConcurrentQueue<string> Problems { get; } = [];
    public string? Key { get; private set; }
    public Dictionary<string, object?>? Description { get; private set; }
    public int Connections => _connections;
    public int Pongs { get; private set; }

    /// <summary>The internet goes: every connection breaks.</summary>
    public void BreakConnections()
    {
        foreach (var client in _clients.Values) client.Close();
    }

    public ValueTask DisposeAsync()
    {
        _listener.Stop();
        BreakConnections();
        _certificate?.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true) _ = TalkAsync(await _listener.AcceptTcpClientAsync(), Interlocked.Increment(ref _connections));
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { /* the test is over */ }
    }

    private async Task TalkAsync(TcpClient client, int number)
    {
        _clients[number] = client;
        if (Speed > 0) client.ReceiveBufferSize = 16384;
        try
        {
            Stream stream = client.GetStream();
            if (_certificate is not null)
            {
                var tls = new SslStream(stream);
                await tls.AuthenticateAsServerAsync(_certificate);
                stream = tls;
            }
            var hello = new byte[1537];
            await stream.ReadExactlyAsync(hello);
            Check.Equal((byte)3, hello[0], "RTMP version");
            var mine = new byte[1537];
            mine[0] = 3;
            RandomNumberGenerator.Fill(mine.AsSpan(9));
            await stream.WriteAsync(mine);
            await stream.WriteAsync(hello.AsMemory(1));
            var back = new byte[1536];
            await stream.ReadExactlyAsync(back);
            Check.That(back.AsSpan().SequenceEqual(mine.AsSpan(1)), "the handshake is not answered with the same bytes");
            await ReadAsync(stream, number);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { /* the connection ended */ }
        catch (Exception e) { Problems.Enqueue(e.Message); }
        finally
        {
            _clients.TryRemove(number, out _);
            client.Dispose();
        }
    }

    private async Task ReadAsync(Stream stream, int number)
    {
        var chunk = 128;
        var head = new byte[16];
        var times = new Dictionary<int, (uint Time, int Length, byte Type, byte[] Body, int Have, bool Long)>();
        while (true)
        {
            await stream.ReadExactlyAsync(head.AsMemory(0, 1));
            var (format, channel) = (head[0] >> 6, head[0] & 63);
            if (!times.TryGetValue(channel, out var m) && format != 0) throw new InvalidDataException("a chunk without its beginning");
            if (format == 0)
            {
                await stream.ReadExactlyAsync(head.AsMemory(0, 11));
                m = ((uint)(head[0] << 16 | head[1] << 8 | head[2]), head[3] << 16 | head[4] << 8 | head[5], head[6], [], 0, false);
                m.Long = m.Time == 0xFFFFFF;
            }
            else if (format != 3) throw new InvalidDataException("an unexpected kind of chunk");
            if (m.Long)
            {
                await stream.ReadExactlyAsync(head.AsMemory(0, 4));
                m.Time = BinaryPrimitives.ReadUInt32BigEndian(head);
            }
            if (m.Have == 0) m.Body = new byte[m.Length];
            var part = Math.Min(chunk, m.Length - m.Have);
            await stream.ReadExactlyAsync(m.Body.AsMemory(m.Have, part));
            if (Speed > 0) await SlowlyAsync(part);
            m.Have += part;
            var whole = m.Have == m.Length;
            if (whole) m.Have = 0;
            times[channel] = m;
            if (!whole) continue;
            switch (m.Type)
            {
                case 1: chunk = BinaryPrimitives.ReadInt32BigEndian(m.Body); break;
                case 4 when m.Body[1] == 7: Pongs++; break;
                case 8 or 9: Pieces.Enqueue(new Piece(number, m.Type, m.Time, m.Body)); break;
                case 18: Description = Amf.Read(m.Body).ElementAtOrDefault(2) as Dictionary<string, object?>; break;
                case 20: if (!await AnswerAsync(stream, Amf.Read(m.Body))) return; break;
            }
        }
    }

    private double _due;

    /// <summary>Waits as long as <see cref="Speed"/> asks for; a wait that took longer is made up for.</summary>
    private async Task SlowlyAsync(int bytes)
    {
        var now = _clock.Elapsed.TotalSeconds;
        _due = Math.Max(_due, now - 0.1) + (double)bytes / Speed;
        if (_due - now > 0.02) await Task.Delay(TimeSpan.FromSeconds(_due - now));
    }

    private async Task<bool> AnswerAsync(Stream stream, List<object?> command)
    {
        var name = (string)command[0]!;
        Commands.Enqueue(name);
        switch (name)
        {
            case "connect":
                await SendAsync(5, [0, 0x26, 0x25, 0xA0]);
                await SendAsync(6, [0, 0x26, 0x25, 0xA0, 2]);
                await SendAsync(4, [0, 6, 1, 2, 3, 4]); // are you there?
                await SendAsync(20, Amf.Write("_result", command[1], new Amf.Object([("fmsVer", "Test")]),
                    new Amf.Object([("level", "status"), ("code", "NetConnection.Connect.Success"), ("description", new string('x', 300))]))); // longer than a chunk
                break;
            case "createStream":
                await SendAsync(20, Amf.Write("_result", command[1], null, 7));
                break;
            case "publish":
                Key = command[3] as string;
                if (Behaves == Manner.HangsUp) return false;
                var no = Behaves == Manner.SaysNo;
                await SendAsync(20, Amf.Write("onStatus", 0, null, new Amf.Object([("level", no ? "error" : "status"),
                    ("code", no ? "NetStream.Publish.BadName" : "NetStream.Publish.Start"), ("description", $"stream {Key}")])));
                break;
        }
        return true;

        Task SendAsync(byte type, byte[] body) => stream.WriteAsync(RtmpConnection.Pack(type == 20 ? 3 : 2, type, 0, 0, body, 128)).AsTask();
    }
}
