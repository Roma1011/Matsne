using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>A piece of encoded picture or sound, as live services take it (the body of an FLV tag).</summary>
/// <param name="IsVideo">Picture; otherwise sound.</param>
/// <param name="IsKey">A viewer can begin here.</param>
/// <param name="Time">Its place in the stream, in 100 ns units.</param>
public sealed record StreamPacket(bool IsVideo, bool IsKey, long Time, byte[] Body);

/// <summary>
/// Encodes pictures to H.264 and sound to AAC with Windows' own encoders (the graphics card's when it has one), and
/// hands every piece out at once instead of writing a file.
/// </summary>
internal sealed unsafe class StreamEncoder : IDisposable
{
    private readonly Action<StreamPacket> _output;
    private readonly int _framesPerSecond;
    private readonly Grabber _video, _audio;
    private readonly object _headerLock = new();
    private byte[]? _sequence, _picture;
    private byte[]? _videoHeader;
    private long _delivered, _keyAt;
    private volatile bool _askedForKey;

    /// <summary>The graphics card encodes; otherwise Windows does it with the processor.</summary>
    public bool IsOnGraphicsCard { get; }

    /// <summary>Tells the receiver how the sound is encoded: AAC-LC, 48 kHz, stereo.</summary>
    public static readonly byte[] AudioHeader = [0xAF, 0x00, 0x11, 0x90];

    /// <param name="width">Width of the pictures, even.</param>
    /// <param name="height">Height of the pictures, even.</param>
    /// <param name="framesPerSecond">Pictures per second.</param>
    /// <param name="videoBitrate">Bits per second of the picture.</param>
    /// <param name="audioBitrate">Bits per second of the sound.</param>
    /// <param name="output">Gets every piece as soon as it is encoded, on a thread of Windows.</param>
    /// <param name="hardware">The graphics card's encoder, when it has one.</param>
    /// <param name="card">The pictures come from here and are never read back.</param>
    public StreamEncoder(int width, int height, int framesPerSecond, int videoBitrate, int audioBitrate, Action<StreamPacket> output, bool hardware = true, GraphicsCard? card = null)
    {
        _output = output;
        _framesPerSecond = framesPerSecond;
        var encoded = MF.CreateMediaType();
        var raw = MF.CreateMediaType();
        var options = MF.CreateAttributes(6);
        try
        {
            MF.SetH264(encoded, (uint)width, (uint)height, (uint)framesPerSecond, (uint)videoBitrate);
            MF.SetUInt32(encoded, MF.MaxKeyframeSpacing, (uint)framesPerSecond * 2);
            MF.SetNv12(raw, (uint)width, (uint)height, (uint)framesPerSecond);
            // What the services ask for: a steady bitrate, a key picture every two seconds, none that needs a later one.
            MF.SetUInt32(options, MF.RateControlMode, 0);
            MF.SetUInt32(options, MF.MeanBitrate, (uint)videoBitrate);
            MF.SetUInt32(options, MF.GopSize, (uint)framesPerSecond * 2);
            MF.SetUInt32(options, MF.BPictureCount, 0);
            MF.SetUInt32(options, MF.LowLatency, 1);
            _video = new Grabber(encoded, raw, options, OnVideo, hardware, card);
            IsOnGraphicsCard = hardware && _video.IsHardware;
        }
        finally
        {
            Marshal.Release(encoded);
            Marshal.Release(raw);
            Marshal.Release(options);
        }

        encoded = MF.CreateMediaType();
        raw = MF.CreateMediaType();
        try
        {
            MF.SetAac(encoded, Microphone.Rate, Microphone.Channels, (uint)audioBitrate);
            MF.SetPcm(raw, Microphone.Rate, Microphone.Channels);
            _audio = new Grabber(encoded, raw, 0, OnAudio, hardware: false);
        }
        catch
        {
            _video.Dispose();
            throw;
        }
        finally
        {
            Marshal.Release(encoded);
            Marshal.Release(raw);
        }
    }

    /// <summary>Tells the receiver how the picture is encoded; null until the first key picture.</summary>
    public byte[]? VideoHeader { get { lock (_headerLock) return _videoHeader; } }

    /// <summary>The last failure of an encoder; null while all is well.</summary>
    public string? Error => _video.Error ?? _audio.Error;

    /// <summary>How long the encoder has been working on the pictures it still has, seen from the picture that comes next.</summary>
    public TimeSpan Behind(long time) => TimeSpan.FromTicks(Math.Max(0, time - Interlocked.Read(ref _delivered)));

    /// <param name="picture">As <see cref="Nv12"/> makes it.</param>
    /// <param name="time">Its place in the stream, in 100 ns units.</param>
    public void WriteVideo(byte[] picture, long time)
    {
        AskForKey(time);
        _video.Write(picture, time, 10_000_000L / _framesPerSecond);
    }

    /// <param name="sample">As <see cref="CardConverter"/> makes it. It stays the caller's.</param>
    /// <param name="time">Its place in the stream, in 100 ns units.</param>
    public void WriteVideo(IntPtr sample, long time)
    {
        AskForKey(time);
        _video.Write(sample);
    }

    private void AskForKey(long time)
    {
        // Not every encoder keeps to the two seconds it was asked for: then each key picture is asked for.
        var period = 10_000_000L / _framesPerSecond;
        if (_askedForKey || time - Interlocked.Read(ref _keyAt) < 20_000_000 + 5 * period) return;
        _askedForKey = true;
        _video.SetOption(MF.ForceKeyFrame, 1);
    }

    public void WriteAudio(ReadOnlySpan<byte> pcm, long time, long duration) => _audio.Write(pcm, time, duration);

    /// <summary>Another bitrate from now on, without a break; false when this encoder can't do that.</summary>
    public bool SetVideoBitrate(int bitrate) => _video.SetOption(MF.MeanBitrate, (uint)bitrate);

    public void Dispose()
    {
        _video.Dispose();
        _audio.Dispose();
    }

    private void OnAudio(byte[] data, long time)
    {
        var body = new byte[data.Length + 2];
        (body[0], body[1]) = (0xAF, 0x01);
        data.CopyTo(body, 2);
        _output(new StreamPacket(false, true, time, body));
    }

    private void OnVideo(byte[] data, long time)
    {
        var pieces = H264.Split(data);
        var key = false;
        var length = 5;
        var changed = false;
        foreach (var piece in pieces)
        {
            switch (data[piece.Start] & 0x1F)
            {
                case H264.SequenceSet: changed |= Keep(ref _sequence, data[piece]); break;
                case H264.PictureSet: changed |= Keep(ref _picture, data[piece]); break;
                case H264.KeyPicture: key = true; goto default;
                case H264.Delimiter: break;
                default: length += 4 + piece.Length; break;
            }
        }
        if (changed && _sequence is not null && _picture is not null)
            lock (_headerLock) _videoHeader = H264.Header(_sequence, _picture);
        if (length == 5) return; // only the description, no picture
        Interlocked.Exchange(ref _delivered, time);
        if (key)
        {
            Interlocked.Exchange(ref _keyAt, time);
            _askedForKey = false;
        }

        var body = new byte[length];
        (body[0], body[1]) = ((byte)(key ? 0x17 : 0x27), 0x01); // the three bytes after them stay 0: shown when decoded
        var at = 5;
        foreach (var piece in pieces)
        {
            if ((data[piece.Start] & 0x1F) is H264.SequenceSet or H264.PictureSet or H264.Delimiter) continue;
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(at), piece.Length);
            data.AsSpan(piece.Start, piece.Length).CopyTo(body.AsSpan(at + 4));
            at += 4 + piece.Length;
        }
        _output(new StreamPacket(true, key, time, body));
    }

    private static bool Keep(ref byte[]? now, byte[] seen)
    {
        if (now is not null && now.AsSpan().SequenceEqual(seen)) return false;
        now = seen;
        return true;
    }

    /// <summary>The graphics card encodes the first stream of this writer (IMFSinkWriter).</summary>
    public static bool IsHardware(IntPtr writer)
    {
        IntPtr transform, attributes;
        Guid service = Guid.Empty, iid = MF.IID_IMFTransform;
        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, Guid*, IntPtr*, int>)Com.Vtbl(writer)[12])(writer, 0, &service, &iid, &transform) < 0) return false;
        try
        {
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(transform)[8])(transform, &attributes) < 0) return false;
            try { return MF.GetString(attributes, MF.HardwareUrl) is not null; }
            finally { Marshal.Release(attributes); }
        }
        finally
        {
            Marshal.Release(transform);
        }
    }

    /// <summary>One encoder of Windows, with a sink that hands out what it makes.</summary>
    private sealed class Grabber : IDisposable
    {
        private readonly object _lock = new();
        private readonly Callback _callback; // Windows holds only a pointer to it
        private IntPtr _writer, _sink, _activate;

        public Grabber(IntPtr encoded, IntPtr raw, IntPtr options, Action<byte[], long> output, bool hardware, GraphicsCard? card = null)
        {
            _callback = new Callback(output, e => Error ??= e.Message);
            var callback = Marshal.GetComInterfaceForObject<Callback, IMFSampleGrabberSinkCallback>(_callback);
            var attributes = MF.CreateAttributes(4);
            try
            {
                Com.Check(MF.MFCreateSampleGrabberSinkActivate(encoded, callback, out _activate), "Preparing the live stream");
                MF.SetUInt32(_activate, MF.GrabberIgnoresClock, 1);
                var iid = MF.IID_IMFMediaSink;
                fixed (IntPtr* sink = &_sink)
                    Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(_activate)[33])(_activate, &iid, sink), "Preparing the live stream");
                MF.SetUInt32(attributes, MF.EnableHardwareTransforms, hardware ? 1u : 0u);
                MF.SetUInt32(attributes, MF.DisableThrottling, 1);
                MF.SetUInt32(attributes, MF.LowLatency, 1);
                if (card is not null) MF.SetUnknown(attributes, MF.WriterDevice, card.Manager);
                Com.Check(MF.MFCreateSinkWriterFromMediaSink(_sink, attributes, out _writer), "Preparing the live stream");
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Com.Vtbl(_writer)[4])(_writer, 0, raw, options), "Preparing the encoder");
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(_writer)[5])(_writer), "Starting the encoder");
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                Marshal.Release(callback);
                Marshal.Release(attributes);
            }
        }

        public string? Error { get; private set; }

        public bool IsHardware => StreamEncoder.IsHardware(_writer);

        public void Write(ReadOnlySpan<byte> data, long time, long duration)
        {
            var sample = MF.CreateSample(data, time, duration);
            try { Write(sample); }
            finally { Marshal.Release(sample); }
        }

        public void Write(IntPtr sample)
        {
            lock (_lock)
                if (_writer != 0)
                    Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Com.Vtbl(_writer)[6])(_writer, 0, sample), "Encoding the live stream");
        }

        public bool SetOption(Guid option, uint value)
        {
            lock (_lock)
            {
                if (_writer == 0) return false;
                IntPtr codec;
                Guid service = Guid.Empty, iid = MF.IID_ICodecAPI;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, Guid*, IntPtr*, int>)Com.Vtbl(_writer)[12])(_writer, 0, &service, &iid, &codec) < 0) return false;
                try
                {
                    var variant = stackalloc byte[24];
                    new Span<byte>(variant, 24).Clear();
                    *(ushort*)variant = 19; // VT_UI4
                    *(uint*)(variant + 8) = value;
                    return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, byte*, int>)Com.Vtbl(codec)[9])(codec, &option, variant) >= 0;
                }
                finally
                {
                    Marshal.Release(codec);
                }
            }
        }

        public void Dispose()
        {
            _callback.Close();
            lock (_lock)
            {
                Com.Release(ref _writer);
                if (_sink != 0) ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(_sink)[11])(_sink); // Shutdown
                Com.Release(ref _sink);
                Com.Release(ref _activate);
            }
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Callback(Action<byte[], long> output, Action<Exception> failed) : IMFSampleGrabberSinkCallback
    {
        private volatile bool _closed;
        public void Close() => _closed = true;

        public int OnProcessSample(in Guid majorType, uint flags, long time, long duration, IntPtr buffer, uint size)
        {
            if (_closed || size == 0) return 0;
            try { output(new ReadOnlySpan<byte>((void*)buffer, (int)size).ToArray(), time); }
            catch (Exception e) { failed(e); }
            return 0;
        }

        public int OnClockStart(long systemTime, long offset) => 0;
        public int OnClockStop(long systemTime) => 0;
        public int OnClockPause(long systemTime) => 0;
        public int OnClockRestart(long systemTime) => 0;
        public int OnClockSetRate(long systemTime, float rate) => 0;
        public int OnSetPresentationClock(IntPtr clock) => 0;
        public int OnShutdown() => 0;
    }
}

[ComImport, Guid("8C7B80BF-EE42-4B59-B1DF-55668E1BDCA8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSampleGrabberSinkCallback
{
    [PreserveSig] int OnClockStart(long systemTime, long offset);
    [PreserveSig] int OnClockStop(long systemTime);
    [PreserveSig] int OnClockPause(long systemTime);
    [PreserveSig] int OnClockRestart(long systemTime);
    [PreserveSig] int OnClockSetRate(long systemTime, float rate);
    [PreserveSig] int OnSetPresentationClock(IntPtr clock);
    [PreserveSig] int OnProcessSample(in Guid majorType, uint flags, long time, long duration, IntPtr buffer, uint size);
    [PreserveSig] int OnShutdown();
}

/// <summary>The parts of an H.264 stream.</summary>
internal static class H264
{
    public const int KeyPicture = 5, SequenceSet = 7, PictureSet = 8, Delimiter = 9;

    /// <summary>The units between the start codes (00 00 01).</summary>
    public static List<(int Start, int Length)> Ranges(ReadOnlySpan<byte> data)
    {
        var list = new List<(int, int)>();
        var start = -1;
        for (var i = 0; i + 2 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1) continue;
            Close(data, i);
            start = i + 3;
            i += 2;
        }
        Close(data, data.Length);
        return list;

        void Close(ReadOnlySpan<byte> bytes, int end)
        {
            if (start < 0) return;
            while (end > start && bytes[end - 1] == 0) end--; // a longer start code, or padding
            if (end > start) list.Add((start, end - start));
        }
    }

    public static List<Piece> Split(ReadOnlySpan<byte> data) => [.. Ranges(data).Select(r => new Piece(r.Start, r.Length))];

    public readonly record struct Piece(int Start, int Length)
    {
        public static implicit operator Range(Piece piece) => piece.Start..(piece.Start + piece.Length);
    }

    /// <summary>The description of the picture (AVCDecoderConfigurationRecord) in the body of an FLV tag.</summary>
    public static byte[] Header(byte[] sequence, byte[] picture) =>
    [
        0x17, 0, 0, 0, 0,
        1, sequence[1], sequence[2], sequence[3], 0xFF,
        0xE1, (byte)(sequence.Length >> 8), (byte)sequence.Length, .. sequence,
        1, (byte)(picture.Length >> 8), (byte)picture.Length, .. picture,
    ];
}
