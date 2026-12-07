using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// Records one window to an MP4 file: H.264 video at a fixed size and frame rate, and the microphone as AAC.
/// ShowBright records the audience view, so the file holds exactly what viewers saw: never the desktop,
/// other windows or notifications. The window is captured with Windows Graphics Capture, also while other windows
/// cover it; a picture of another size is fitted in with black bars.
/// <para>
/// The file is complete only after <see cref="StopAsync"/>: MP4 writes its index at the end.
/// </para>
/// </summary>
public sealed unsafe class LectureRecorder : IDisposable
{
    private const int SampleRate = Microphone.Rate, Channels = Microphone.Channels;

    private readonly PictureSource _source;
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
    private GraphicsCard? _card;
    private CardConverter? _converter;

    /// <param name="source">The window to record (the audience view).</param>
    /// <param name="path">The MP4 file; its folder is created.</param>
    /// <param name="width">Width of the video, in pixels (even).</param>
    /// <param name="height">Height of the video, in pixels (even).</param>
    /// <param name="microphone">Null: no sound. Empty: the default microphone. Otherwise its id, or a part of its name.</param>
    /// <param name="framesPerSecond">Frames per second of the video; never more than 30 when the graphics card can't encode.</param>
    /// <param name="videoBitrate">Bits per second of the video; 0: what suits its size.</param>
    public LectureRecorder(PictureSource source, string path, int width, int height, string? microphone,
        int framesPerSecond = 60, int videoBitrate = 0)
    {
        _source = source;
        Path = path;
        Width = width & ~1;
        Height = height & ~1;
        _microphone = microphone;
        FramesPerSecond = framesPerSecond;
        VideoBitrate = videoBitrate > 0 ? videoBitrate : StreamOptions.BitrateOf(Width, Height);
        _thread = new Thread(Run) { IsBackground = true, Name = "Recorder", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public string Path { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int FramesPerSecond { get; private set; }
    public int VideoBitrate { get; private set; }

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

    // ------------------------------------------------------------------ recording

    private void Run()
    {
        Microphone? microphone = null;
        PictureCapture? capture = null;
        Thread? audio = null;
        FineTimer.Begin();
        try
        {
            WinRT.InitializeThread();
            Com.Check(MF.MFStartup(MF.Version, 0), "Starting Media Foundation");
            try
            {
                if (_microphone is not null)
                {
                    try
                    {
                        microphone = new Microphone(_microphone);
                        MicrophoneName = microphone.Name;
                    }
                    catch (Exception e)
                    {
                        AudioError = Microphone.Explain(e);
                    }
                }

                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                OpenBestWriter(withAudio: microphone is not null);
                capture = new PictureCapture(_source, _card);
                capture.Start();

                _clock.Start();
                IsRecording = true;
                _started.TrySetResult();
                if (microphone is { } open)
                {
                    audio = new Thread(() => RecordAudio(open)) { IsBackground = true, Name = "Recorder sound" };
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
                _converter?.Dispose();
                _card?.Dispose();
                _clock.Stop();
                microphone?.Dispose();
                MF.MFShutdown();
            }
        }
        catch (Exception e)
        {
            Error ??= e is CaptureException ? "Recording: " + e.Message : e.Message;
        }
        finally
        {
            FineTimer.End();
            IsRecording = false;
            _finished.TrySetResult();
        }
    }

    /// <summary>
    /// The pictures stay on the graphics card when it can do all of it. Otherwise the processor converts them, up to Full HD;
    /// and when it has to encode them as well, half as often, so that it has time for the rest.
    /// </summary>
    private void OpenBestWriter(bool withAudio)
    {
        if (LiveStreamer.UseGraphicsCard)
        {
            try
            {
                _card = new GraphicsCard();
                _converter = new CardConverter(_card, Width, Height, FramesPerSecond);
                OpenWriter(withAudio);
                if (StreamEncoder.IsHardware(_writer)) return;
            }
            catch (CaptureException) { /* its driver can't do this */ }
            Com.Release(ref _writer);
            _converter?.Dispose();
            _card?.Dispose();
            (_converter, _card) = (null, null);
        }
        if (Height > 1080)
        {
            var bitrate = VideoBitrate / StreamOptions.TimesFullHd(Width, Height);
            (Width, Height, VideoBitrate) = ((int)(Width * 1080.0 / Height) & ~1, 1080, (int)Math.Min(bitrate, StreamOptions.StandardVideoBitrate));
        }
        OpenWriter(withAudio);
        if (FramesPerSecond <= 30 || (LiveStreamer.UseGraphicsCard && StreamEncoder.IsHardware(_writer))) return;
        Com.Release(ref _writer);
        FramesPerSecond = 30;
        OpenWriter(withAudio);
    }

    private void OpenWriter(bool withAudio)
    {
        var attributes = MF.CreateAttributes(3);
        try
        {
            MF.SetUInt32(attributes, MF.EnableHardwareTransforms, 1);
            MF.SetGuid(attributes, MF.ContainerType, MF.ContainerMpeg4);
            if (_card is not null) MF.SetUnknown(attributes, MF.WriterDevice, _card.Manager);
            var hr = MF.MFCreateSinkWriterFromURL(Path, 0, attributes, out _writer);
            if (hr is unchecked((int)0x80070002) or unchecked((int)0x80070003) or unchecked((int)0x80070005))
                throw new InvalidOperationException($"Windows did not let ShowBright create {Path} (0x{hr:X8}). " +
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
            MF.SetH264(output, (uint)Width, (uint)Height, (uint)FramesPerSecond, (uint)VideoBitrate);
            uint video;
            Com.Check(addStream(_writer, output, &video), "Adding the video to the recording");

            MF.SetNv12(input, (uint)Width, (uint)Height, (uint)FramesPerSecond);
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
                MF.SetAac(output, SampleRate, Channels, 192_000);
                uint stream;
                Com.Check(addStream(_writer, output, &stream), "Adding the sound to the recording");
                MF.SetPcm(input, SampleRate, Channels);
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

    private void Write(uint stream, IntPtr sample)
    {
        lock (_writeLock)
        {
            if (_writer == 0) return;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Com.Vtbl(_writer)[6])(_writer, stream, sample), "Writing the recording");
        }
    }

    // ------------------------------------------------------------------ video

    private void RecordVideo(PictureCapture capture)
    {
        var period = 10_000_000L / FramesPerSecond;
        var onCard = capture.IsOnCard;
        var frame = new byte[onCard ? 0 : Width * Height * 4];
        var converted = new byte[onCard ? 0 : Nv12.Size(Width, Height)];
        if (!onCard) Nv12.FromRgb(frame, Width, Height, converted); // black
        var pace = new Pace(FramesPerSecond);
        var late = Math.Max(2, FramesPerSecond / 15);
        long index = 0, second = 0;
        var gotPicture = false;
        while (!_stop)
        {
            var due = index * period;
            while (!_stop && _clock.Elapsed.Ticks < due) Thread.Sleep(1);
            if (_stop) break;
            // Behind by more than 1/15 second (a busy computer): skip to now. The picture before stays meanwhile.
            var now = _clock.Elapsed.Ticks / period;
            if (now > index + late)
            {
                FramesDropped += now - index;
                pace.Miss(now - index);
                index = now;
            }

            if (capture.Error is { } error)
            {
                Error = error.Contains("closed", StringComparison.OrdinalIgnoreCase)
                    ? "The audience view was closed, so recording stopped. The file is saved."
                    : error + " Recording stopped; the file is saved.";
                break;
            }
            capture.IsHalved = pace.IsHalved;
            if (pace.IsNew(index) && (onCard ? capture.TryTake() : capture.TryRead((pixels, w, h) => PictureFit.Fit(pixels, w, h, frame, Width, Height))))
            {
                gotPicture = true;
                if (!onCard) Nv12.FromRgb(frame, Width, Height, converted);
            }

            // Until the first picture arrives, the video starts black.
            var sample = !onCard ? MF.CreateSample(converted, index * period, period) : _converter!.Convert(capture.Current, index * period, period);
            if (sample == 0) // the encoder still works on all the pictures it has
            {
                FramesDropped++;
                pace.Miss(1);
            }
            else
            {
                try
                {
                    Write(0, sample);
                }
                finally
                {
                    Marshal.Release(sample);
                }
                FramesWritten++;
            }
            index++;
            if (index / FramesPerSecond == second) continue;
            second = index / FramesPerSecond;
            pace.EndSecond();
            // The sound may pause (an unplugged microphone): tell the file so it does not wait for it.
            if (_audioStream != uint.MaxValue && gotPicture)
            {
                var silentSince = Interlocked.Read(ref _lastAudioEnd);
                if (index * period - silentSince > 20_000_000)
                    lock (_writeLock)
                        if (_writer != 0) ((delegate* unmanaged[Stdcall]<IntPtr, uint, long, int>)Com.Vtbl(_writer)[7])(_writer, _audioStream, index * period);
            }
        }
    }

    // ------------------------------------------------------------------ sound

    private void RecordAudio(Microphone microphone)
    {
        try
        {
            WinRT.InitializeThread();
            long firstTime = -1, offset = 0;
            var pcm = Array.Empty<byte>();
            while (!_stop)
            {
                var output = microphone.Read(out var time);
                if (output is null) continue;
                if (firstTime < 0)
                {
                    // The microphone's clock starts with the first sound; place it where it arrived in the video.
                    firstTime = time;
                    offset = _clock.Elapsed.Ticks;
                }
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
        }
        catch (Exception e)
        {
            AudioError = Microphone.Explain(e) + " The video goes on without sound.";
            _level = 0;
        }
    }

}
