using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>A microphone Windows knows.</summary>
public sealed record MicrophoneInfo(string Name, string Id, bool IsDefault);

/// <summary>
/// Records one window to an MP4 file: H.264 video at a fixed size and frame rate, and the microphone as AAC.
/// Teaching Studio records the students' view, so the file holds exactly what students saw: never the desktop,
/// other windows or notifications. The window is captured with Windows Graphics Capture, also while other windows
/// cover it; a picture of another size is fitted in with black bars.
/// <para>
/// The file is complete only after <see cref="StopAsync"/>: MP4 writes its index at the end.
/// </para>
/// </summary>
public sealed unsafe class LectureRecorder : IDisposable
{
    public const int SampleRate = 48000;
    private const int Channels = 2;

    private readonly IntPtr _window;
    private readonly string? _microphone;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _writeLock = new();
    private readonly Stopwatch _clock = new();
    private volatile bool _stop;
    private IntPtr _writer;
    private uint _audioStream = uint.MaxValue;
    private long _lastAudioEnd;
    private volatile float _level;

    /// <param name="window">The window to record (the students' view).</param>
    /// <param name="path">The MP4 file; its folder is created.</param>
    /// <param name="width">Width of the video, in pixels (even).</param>
    /// <param name="height">Height of the video, in pixels (even).</param>
    /// <param name="microphone">Null: no sound. Empty: the default microphone. Otherwise its id, or a part of its name.</param>
    /// <param name="framesPerSecond">Frames per second of the video.</param>
    /// <param name="videoBitrate">Bits per second of the video.</param>
    public LectureRecorder(IntPtr window, string path, int width, int height, string? microphone,
        int framesPerSecond = 30, int videoBitrate = 5_000_000)
    {
        _window = window;
        Path = path;
        Width = width & ~1;
        Height = height & ~1;
        _microphone = microphone;
        FramesPerSecond = framesPerSecond;
        VideoBitrate = videoBitrate;
        _thread = new Thread(Run) { IsBackground = true, Name = "Recorder" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public string Path { get; }
    public int Width { get; }
    public int Height { get; }
    public int FramesPerSecond { get; }
    public int VideoBitrate { get; }

    /// <summary>The microphone being recorded; null without sound.</summary>
    public string? MicrophoneName { get; private set; }

    /// <summary>Why there is no sound (the recording goes on without it); null otherwise.</summary>
    public string? AudioError { get; private set; }

    /// <summary>Why recording stopped on its own, or failed to start; null while all is well.</summary>
    public string? Error { get; private set; }

    /// <summary>The file is being written.</summary>
    public bool IsRecording { get; private set; }

    /// <summary>Time recorded so far.</summary>
    public TimeSpan Elapsed => _clock.Elapsed;

    public long FramesWritten { get; private set; }
    /// <summary>Frames left out because the computer could not keep up; the picture before stays meanwhile.</summary>
    public long FramesDropped { get; private set; }

    /// <summary>Loudness of the microphone just now, 0 to 1.</summary>
    public float AudioLevel => _level;

    /// <summary>Completes when the file is closed (or recording failed).</summary>
    public Task Finished => _finished.Task;

    /// <summary>Starts recording; waits until the file is open or opening it failed (see <see cref="Error"/>).</summary>
    public Task StartAsync()
    {
        _thread.Start();
        return Task.WhenAny(_started.Task, _finished.Task);
    }

    /// <summary>Stops recording and closes the file.</summary>
    public Task StopAsync()
    {
        _stop = true;
        return _finished.Task;
    }

    public void Dispose()
    {
        _stop = true;
        if (_thread.IsAlive) _thread.Join(10000);
    }

    // ------------------------------------------------------------------ microphones

    /// <summary>The microphones that are connected now, the default one first.</summary>
    public static IReadOnlyList<MicrophoneInfo> ListMicrophones()
    {
        var list = new List<MicrophoneInfo>();
        Com.Check(MF.MFStartup(MF.Version, 0), "Starting Media Foundation");
        try
        {
            var defaultId = DefaultMicrophoneId();
            ForEachMicrophone((_, name, id) =>
            {
                list.Add(new MicrophoneInfo(name, id, id == defaultId));
                return false;
            });
        }
        finally
        {
            MF.MFShutdown();
        }
        return [.. list.OrderByDescending(m => m.IsDefault)];
    }

    private static void ForEachMicrophone(Func<IntPtr, string, string, bool> visit)
    {
        var attributes = MF.CreateAttributes(1);
        IntPtr devices = 0;
        uint count = 0;
        try
        {
            MF.SetGuid(attributes, MF.SourceType, MF.SourceTypeAudioCapture);
            Com.Check(MF.MFEnumDeviceSources(attributes, out devices, out count), "Listing microphones");
            var stop = false;
            for (var i = 0; i < count; i++)
            {
                var activate = Marshal.ReadIntPtr(devices, i * IntPtr.Size);
                if (!stop) stop = visit(activate, MF.GetString(activate, MF.FriendlyName) ?? "Microphone", MF.GetString(activate, MF.AudioEndpointId) ?? $"#{i}");
                Marshal.Release(activate);
            }
        }
        finally
        {
            if (devices != 0) Marshal.FreeCoTaskMem(devices);
            Marshal.Release(attributes);
        }
    }

    /// <summary>The id of Windows' default recording device (Settings → Sound → Input), or null.</summary>
    private static string? DefaultMicrophoneId()
    {
        var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        var iid = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
        if (CoCreateInstance(ref clsid, 0, 0x17, ref iid, out var enumerator) < 0) return null;
        IntPtr device = 0;
        try
        {
            // eCapture, eConsole: the device Windows calls "the default device".
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Com.Vtbl(enumerator)[4])(enumerator, 1, 0, &device) < 0) return null;
            char* id;
            if (((delegate* unmanaged[Stdcall]<IntPtr, char**, int>)Com.Vtbl(device)[5])(device, &id) < 0) return null;
            try
            {
                return new string(id);
            }
            finally
            {
                Marshal.FreeCoTaskMem((IntPtr)id);
            }
        }
        finally
        {
            Com.Release(ref device);
            Com.Release(ref enumerator);
        }
    }

    // ------------------------------------------------------------------ recording

    private void Run()
    {
        IntPtr reader = 0, microphone = 0;
        WindowCapture? capture = null;
        Thread? audio = null;
        timeBeginPeriod(1);
        try
        {
            WinRT.InitializeThread();
            Com.Check(MF.MFStartup(MF.Version, 0), "Starting Media Foundation");
            try
            {
                AudioFormat? format = null;
                if (_microphone is not null)
                {
                    try
                    {
                        (reader, microphone, format, var name) = OpenMicrophone(_microphone);
                        MicrophoneName = name;
                    }
                    catch (Exception e)
                    {
                        AudioError = ExplainMicrophone(e);
                    }
                }

                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                OpenWriter(withAudio: format is not null);

                capture = new WindowCapture(_window, showCursor: false) { Active = true };
                capture.Start();

                _clock.Start();
                IsRecording = true;
                _started.TrySetResult();
                if (format is { } f)
                {
                    var r = reader;
                    audio = new Thread(() => RecordAudio(r, f)) { IsBackground = true, Name = "Recorder sound" };
                    audio.SetApartmentState(ApartmentState.MTA);
                    audio.Start();
                }
                RecordVideo(capture);
            }
            finally
            {
                _stop = true;
                audio?.Join(5000);
                capture?.Dispose();
                if (_writer != 0)
                {
                    try
                    {
                        if (IsRecording) Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(_writer)[11])(_writer), "Closing the recording");
                    }
                    finally
                    {
                        Com.Release(ref _writer);
                    }
                }
                _clock.Stop();
                Com.Release(ref reader);
                if (microphone != 0) ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(microphone)[34])(microphone); // ShutdownObject
                Com.Release(ref microphone);
                MF.MFShutdown();
            }
        }
        catch (Exception e)
        {
            Error ??= e is CaptureException ? "Recording: " + e.Message : e.Message;
        }
        finally
        {
            timeEndPeriod(1);
            IsRecording = false;
            _finished.TrySetResult();
        }
    }

    private void OpenWriter(bool withAudio)
    {
        var attributes = MF.CreateAttributes(2);
        try
        {
            MF.SetUInt32(attributes, MF.EnableHardwareTransforms, 1);
            MF.SetGuid(attributes, MF.ContainerType, MF.ContainerMpeg4);
            var hr = MF.MFCreateSinkWriterFromURL(Path, 0, attributes, out _writer);
            if (hr is unchecked((int)0x80070002) or unchecked((int)0x80070003) or unchecked((int)0x80070005))
                throw new InvalidOperationException($"Windows did not let Teaching Studio create {Path} (0x{hr:X8}). " +
                    "Controlled folder access in Windows Security may protect that folder; choose another one in Settings → Recording.");
            Com.Check(hr, "Creating the recording file");
        }
        finally
        {
            Marshal.Release(attributes);
        }

        var addStream = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Com.Vtbl(_writer)[3];
        var setInput = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Com.Vtbl(_writer)[4];

        var output = MF.CreateMediaType();
        var input = MF.CreateMediaType();
        try
        {
            MF.SetGuid(output, MF.MajorType, MF.Video);
            MF.SetGuid(output, MF.Subtype, MF.H264);
            MF.SetUInt32(output, MF.AvgBitrate, (uint)VideoBitrate);
            MF.SetUInt32(output, MF.InterlaceMode, 2); // progressive
            MF.SetPair(output, MF.FrameSize, (uint)Width, (uint)Height);
            MF.SetPair(output, MF.FrameRate, (uint)FramesPerSecond, 1);
            MF.SetPair(output, MF.PixelAspectRatio, 1, 1);
            MF.SetUInt32(output, MF.Mpeg2Profile, 100); // High
            uint video;
            Com.Check(addStream(_writer, output, &video), "Adding the video to the recording");

            MF.SetGuid(input, MF.MajorType, MF.Video);
            MF.SetGuid(input, MF.Subtype, MF.Rgb32);
            MF.SetUInt32(input, MF.InterlaceMode, 2);
            MF.SetPair(input, MF.FrameSize, (uint)Width, (uint)Height);
            MF.SetPair(input, MF.FrameRate, (uint)FramesPerSecond, 1);
            MF.SetPair(input, MF.PixelAspectRatio, 1, 1);
            MF.SetUInt32(input, MF.DefaultStride, (uint)(Width * 4)); // rows top-down
            MF.SetUInt32(input, MF.AllSamplesIndependent, 1);
            Com.Check(setInput(_writer, video, input, 0), "Preparing the H.264 encoder");
            if (video != 0) throw new InvalidOperationException("The recording's video stream is not the first.");
        }
        finally
        {
            Marshal.Release(output);
            Marshal.Release(input);
        }

        if (withAudio)
        {
            output = MF.CreateMediaType();
            input = MF.CreateMediaType();
            try
            {
                MF.SetGuid(output, MF.MajorType, MF.Audio);
                MF.SetGuid(output, MF.Subtype, MF.Aac);
                MF.SetUInt32(output, MF.AudioBitsPerSample, 16);
                MF.SetUInt32(output, MF.AudioSamplesPerSecond, SampleRate);
                MF.SetUInt32(output, MF.AudioChannels, Channels);
                MF.SetUInt32(output, MF.AudioAvgBytesPerSecond, 24000); // 192 kbit/s
                uint stream;
                Com.Check(addStream(_writer, output, &stream), "Adding the sound to the recording");
                SetPcm(input);
                Com.Check(setInput(_writer, stream, input, 0), "Preparing the AAC encoder");
                _audioStream = stream;
            }
            finally
            {
                Marshal.Release(output);
                Marshal.Release(input);
            }
        }

        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(_writer)[5])(_writer), "Starting the recording");
    }

    private static void SetPcm(IntPtr type)
    {
        MF.SetGuid(type, MF.MajorType, MF.Audio);
        MF.SetGuid(type, MF.Subtype, MF.Pcm);
        MF.SetUInt32(type, MF.AudioBitsPerSample, 16);
        MF.SetUInt32(type, MF.AudioSamplesPerSecond, SampleRate);
        MF.SetUInt32(type, MF.AudioChannels, Channels);
        MF.SetUInt32(type, MF.AudioBlockAlignment, Channels * 2);
        MF.SetUInt32(type, MF.AudioAvgBytesPerSecond, SampleRate * Channels * 2);
    }

    private void Write(uint stream, IntPtr sample)
    {
        lock (_writeLock)
        {
            if (_writer == 0) return;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Com.Vtbl(_writer)[6])(_writer, stream, sample), "Writing the recording");
        }
    }

    // ------------------------------------------------------------------ video

    private void RecordVideo(WindowCapture capture)
    {
        var period = 10_000_000L / FramesPerSecond;
        var frame = new byte[Width * Height * 4];
        long seen = 0, index = 0;
        var gotPicture = false;
        while (!_stop)
        {
            var due = index * period;
            while (!_stop && _clock.Elapsed.Ticks < due) Thread.Sleep(1);
            if (_stop) break;
            // Behind by more than two frames (a busy computer): skip to now. The picture before stays meanwhile.
            var now = _clock.Elapsed.Ticks / period;
            if (now > index + 2)
            {
                FramesDropped += now - index;
                index = now;
            }

            if (capture.Error is { } error)
            {
                Error = error.Contains("closed", StringComparison.OrdinalIgnoreCase)
                    ? "The students' view was closed, so recording stopped. The file is saved."
                    : error + " Recording stopped; the file is saved.";
                break;
            }
            if (capture.Frames.TryRead(ref seen, (pixels, w, h) => Fit(pixels, w, h, frame))) gotPicture = true;

            // Until the first picture arrives, the video starts black.
            var sample = MF.CreateSample(frame, index * period, period);
            try
            {
                Write(0, sample);
            }
            finally
            {
                Marshal.Release(sample);
            }
            FramesWritten++;
            index++;
            // The sound may pause (an unplugged microphone): tell the file so it does not wait for it.
            if (_audioStream != uint.MaxValue && gotPicture && index % FramesPerSecond == 0)
            {
                var silentSince = Interlocked.Read(ref _lastAudioEnd);
                if (index * period - silentSince > 20_000_000)
                    lock (_writeLock)
                        if (_writer != 0) ((delegate* unmanaged[Stdcall]<IntPtr, uint, long, int>)Com.Vtbl(_writer)[7])(_writer, _audioStream, index * period);
            }
        }
    }

    /// <summary>Puts a picture into the video frame: 1:1 when the sizes match, otherwise fitted in with black bars.</summary>
    private void Fit(byte[] pixels, int width, int height, byte[] frame)
    {
        if (width == Width && height == Height)
        {
            Buffer.BlockCopy(pixels, 0, frame, 0, Math.Min(pixels.Length, frame.Length));
            return;
        }
        Array.Clear(frame);
        if (width <= 0 || height <= 0) return;
        var scale = Math.Min((double)Width / width, (double)Height / height);
        var w = Math.Max(1, (int)Math.Round(width * scale));
        var h = Math.Max(1, (int)Math.Round(height * scale));
        var left = (Width - w) / 2;
        var top = (Height - h) / 2;
        fixed (byte* sourceBytes = pixels, targetBytes = frame)
        {
            var source = (uint*)sourceBytes;
            var target = (uint*)targetBytes;
            var columns = new int[w];
            for (var x = 0; x < w; x++) columns[x] = Math.Min(width - 1, (int)(x / scale));
            for (var y = 0; y < h; y++)
            {
                var sourceRow = source + (long)Math.Min(height - 1, (int)(y / scale)) * width;
                var targetRow = target + (long)(top + y) * Width + left;
                for (var x = 0; x < w; x++) targetRow[x] = sourceRow[columns[x]];
            }
        }
    }

    // ------------------------------------------------------------------ sound

    private sealed record AudioFormat(bool IsFloat, int Bits, int Channels, int Rate);

    private static (IntPtr Reader, IntPtr Activate, AudioFormat Format, string Name) OpenMicrophone(string wanted)
    {
        IntPtr activate = 0, source = 0, reader = 0, attributes = 0;
        var defaultId = wanted.Length == 0 ? DefaultMicrophoneId() : null;
        string? name = null;
        ForEachMicrophone((a, n, id) =>
        {
            var match = wanted.Length == 0
                ? defaultId is null || id == defaultId
                : id == wanted || n.Contains(wanted, StringComparison.OrdinalIgnoreCase);
            if (!match) return false;
            activate = a;
            Marshal.AddRef(a);
            name = n;
            return true;
        });
        if (activate == 0)
            throw new InvalidOperationException(wanted.Length == 0 ? "No microphone is connected." : $"The microphone “{wanted}” is not connected.");
        try
        {
            var iid = MF.IID_IMFMediaSource;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(activate)[33])(activate, &iid, &source), "Opening the microphone");
            attributes = MF.CreateAttributes(1);
            Com.Check(MF.MFCreateSourceReaderFromMediaSource(source, attributes, out reader), "Opening the microphone");
            var vtbl = Com.Vtbl(reader);
            var setSelection = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)vtbl[4];
            setSelection(reader, MF.AllStreams, 0);
            setSelection(reader, MF.FirstAudioStream, 1);

            // 16-bit stereo at 48 kHz if Windows converts it for us; otherwise the microphone's own format, converted here.
            var pcm = MF.CreateMediaType();
            try
            {
                SetPcm(pcm);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)vtbl[7])(reader, MF.FirstAudioStream, 0, pcm);
            }
            finally
            {
                Marshal.Release(pcm);
            }
            IntPtr type;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[6])(reader, MF.FirstAudioStream, &type), "Reading the microphone's format");
            AudioFormat format;
            try
            {
                var subtype = MF.GetGuid(type, MF.Subtype);
                format = new AudioFormat(subtype == MF.Float, (int)MF.GetUInt32(type, MF.AudioBitsPerSample, 16),
                    (int)MF.GetUInt32(type, MF.AudioChannels, 1), (int)MF.GetUInt32(type, MF.AudioSamplesPerSecond, SampleRate));
                if (subtype != MF.Float && subtype != MF.Pcm || format.Bits is not (16 or 24 or 32) || format.Channels < 1 || format.Rate < 8000)
                    throw new InvalidOperationException("The microphone's sound format is not supported.");
            }
            finally
            {
                Marshal.Release(type);
            }
            Marshal.Release(source);
            Marshal.Release(attributes);
            return (reader, activate, format, name ?? "Microphone");
        }
        catch
        {
            Com.Release(ref reader);
            Com.Release(ref attributes);
            Com.Release(ref source);
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(activate)[34])(activate);
            Marshal.Release(activate);
            throw;
        }
    }

    private void RecordAudio(IntPtr reader, AudioFormat format)
    {
        try
        {
            WinRT.InitializeThread();
            var readSample = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Com.Vtbl(reader)[9];
            var resampler = new Resampler(format.Rate, SampleRate);
            long firstTime = -1, offset = 0;
            var stereo = new List<float>();
            var pcm = Array.Empty<byte>();
            while (!_stop)
            {
                uint actual, flags;
                long time;
                IntPtr sample;
                Com.Check(readSample(reader, MF.FirstAudioStream, 0, &actual, &flags, &time, &sample), "Reading the microphone");
                if ((flags & 0x1) != 0) throw new InvalidOperationException("The microphone reported an error.");
                if ((flags & 0x2) != 0) throw new InvalidOperationException("The microphone stopped.");
                if (sample == 0) continue;
                try
                {
                    if (firstTime < 0)
                    {
                        // The microphone's clock starts with the first sound; place it where it arrived in the video.
                        firstTime = time;
                        offset = _clock.Elapsed.Ticks;
                    }
                    stereo.Clear();
                    ReadStereo(sample, format, stereo);
                    var output = resampler.Process(stereo);
                    if (output.Count == 0) continue;

                    var frames = output.Count / 2;
                    if (pcm.Length < output.Count * 2) pcm = new byte[output.Count * 2];
                    var peak = 0f;
                    fixed (byte* bytes = pcm)
                    {
                        var shorts = (short*)bytes;
                        for (var i = 0; i < output.Count; i++)
                        {
                            var v = Math.Clamp(output[i], -1f, 1f);
                            peak = Math.Max(peak, Math.Abs(v));
                            shorts[i] = (short)(v * 32767);
                        }
                    }
                    _level = peak;

                    var start = Math.Max(time - firstTime + offset, Interlocked.Read(ref _lastAudioEnd));
                    var duration = frames * 10_000_000L / SampleRate;
                    var written = MF.CreateSample(pcm.AsSpan(0, output.Count * 2), start, duration);
                    try
                    {
                        Write(_audioStream, written);
                    }
                    finally
                    {
                        Marshal.Release(written);
                    }
                    Interlocked.Exchange(ref _lastAudioEnd, start + duration);
                }
                finally
                {
                    Marshal.Release(sample);
                }
            }
        }
        catch (Exception e)
        {
            AudioError = ExplainMicrophone(e) + " The video goes on without sound.";
            _level = 0;
        }
    }

    /// <summary>Appends the sample's sound as interleaved stereo floats.</summary>
    private static void ReadStereo(IntPtr sample, AudioFormat format, List<float> stereo)
    {
        IntPtr buffer;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(sample)[41])(sample, &buffer), "Reading the microphone");
        try
        {
            byte* data;
            uint max, length;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Vtbl(buffer)[3])(buffer, &data, &max, &length), "Reading the microphone");
            try
            {
                var bytesPerSample = format.Bits / 8;
                var frameBytes = bytesPerSample * format.Channels;
                var frames = (int)(length / frameBytes);
                for (var i = 0; i < frames; i++)
                {
                    var at = data + (long)i * frameBytes;
                    var left = Value(at, format);
                    var right = format.Channels > 1 ? Value(at + bytesPerSample, format) : left;
                    stereo.Add(left);
                    stereo.Add(right);
                }
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(buffer)[4])(buffer);
            }
        }
        finally
        {
            Marshal.Release(buffer);
        }
    }

    private static float Value(byte* at, AudioFormat format) => format switch
    {
        { IsFloat: true } => *(float*)at,
        { Bits: 16 } => *(short*)at / 32768f,
        { Bits: 24 } => ((at[0] << 8) | (at[1] << 16) | (at[2] << 24)) / 2147483648f,
        _ => *(int*)at / 2147483648f,
    };

    private static string ExplainMicrophone(Exception e) => (uint)e.HResult switch
    {
        0x80070005 => "Windows doesn't let desktop apps use the microphone: Settings → Privacy & security → Microphone → Let desktop apps access your microphone.",
        _ => e is InvalidOperationException ? e.Message : "Microphone: " + e.Message,
    };

    /// <summary>Linear resampling of interleaved stereo, continuous from one piece to the next.</summary>
    private sealed class Resampler(int from, int to)
    {
        private readonly double _step = (double)from / to;
        private readonly List<float> _output = [];
        private float _lastLeft, _lastRight;
        private double _position; // in input frames, 0 = the last frame of the piece before

        public List<float> Process(List<float> input)
        {
            _output.Clear();
            if (from == to)
            {
                _output.AddRange(input);
                return _output;
            }
            var frames = input.Count / 2;
            float Left(int i) => i == 0 ? _lastLeft : input[(i - 1) * 2];
            float Right(int i) => i == 0 ? _lastRight : input[(i - 1) * 2 + 1];
            while (_position < frames)
            {
                var i = (int)_position;
                var t = (float)(_position - i);
                _output.Add(Left(i) + (Left(i + 1) - Left(i)) * t);
                _output.Add(Right(i) + (Right(i + 1) - Right(i)) * t);
                _position += _step;
            }
            _position -= frames;
            if (frames > 0)
            {
                _lastLeft = input[(frames - 1) * 2];
                _lastRight = input[(frames - 1) * 2 + 1];
            }
            return _output;
        }
    }

    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr result);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
