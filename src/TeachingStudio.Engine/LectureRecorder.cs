using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// Records one window to an MP4 file: H.264 video at a fixed size and frame rate, and the microphone as AAC.
/// Matsne records the audience view, so the file holds exactly what viewers saw: never the desktop,
/// other windows or notifications. The window is captured with Windows Graphics Capture, also while other windows
/// cover it; a picture of another size is fitted in with black bars.
/// <para>
/// The file is written in pieces of a second or less, so what is in it can be played even when the computer goes off in the
/// middle. After <see cref="StopAsync"/> it is an ordinary MP4 file (<see cref="RecordingFile"/>).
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
    private IntPtr _waiting;
    private long _waitingSince;
    private long _soundWritten; // in samples of the sound; guarded by _writeLock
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

    /// <summary>What is not as usual with a file that was saved; null otherwise.</summary>
    public string? FormNote { get; private set; }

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
        ISoundSource? microphone = null;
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
                        microphone = OpenMicrophone(_microphone);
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
                WriteWaiting(until: _waitingSince + 10_000_000L / FramesPerSecond);
            }
            finally
            {
                _stop = true;
                Com.Release(ref _waiting);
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
                    if (IsRecording) MakeOrdinary();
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

    private void MakeOrdinary()
    {
        try
        {
            RecordingFile.Complete(Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            FormNote = $"The recording can be played, but some programs for cutting videos may not open it: {e.Message}";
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
            MF.SetGuid(attributes, MF.ContainerType, MF.ContainerPieces);
            if (_card is not null) MF.SetUnknown(attributes, MF.WriterDevice, _card.Manager);
            var hr = MF.MFCreateSinkWriterFromURL(Path, 0, attributes, out _writer);
            if (hr is unchecked((int)0x80070002) or unchecked((int)0x80070003) or unchecked((int)0x80070005))
                throw new InvalidOperationException($"Windows did not let Matsne create {Path} (0x{hr:X8}). " +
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

    /// <summary>
    /// Writes the picture before, now that it is known how long it stays: longer when the computer was busy. The file keeps
    /// only that, not when a picture came, so with a wrong length the picture would run ahead of the sound.
    /// </summary>
    private void WriteWaiting(long until)
    {
        if (_waiting == 0) return;
        try
        {
            MF.SetTime(_waiting, _waitingSince, until - _waitingSince);
            Write(0, _waiting);
            FramesWritten++;
        }
        finally
        {
            Com.Release(ref _waiting);
        }
    }

    /// <summary>Runs before each picture; a test makes the computer busy with it.</summary>
    internal Action? BeforePicture { get; set; }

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
        while (!_stop)
        {
            var due = index * period;
            while (!_stop && _clock.Elapsed.Ticks < due) Thread.Sleep(1);
            if (_stop) break;
            BeforePicture?.Invoke();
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
                WriteWaiting(until: index * period);
                (_waiting, _waitingSince) = (sample, index * period);
            }
            index++;
            if (index / FramesPerSecond == second) continue;
            second = index / FramesPerSecond;
            pace.EndSecond();
            // The sound may pause (an unplugged microphone): silence stands in for it, so that the file does not wait.
            if (_audioStream != uint.MaxValue && second > 2) WriteSilence(until: (second - 2) * SampleRate);
        }
    }

    // ------------------------------------------------------------------ sound

    /// <summary>A test gives a microphone of its own, so that it never listens to a real one.</summary>
    internal Func<string, ISoundSource> OpenMicrophone { get; set; } = name => new Microphone(name);

    private void RecordAudio(ISoundSource microphone)
    {
        try
        {
            WinRT.InitializeThread();
            long firstTime = -1, offset = 0;
            var pcm = Array.Empty<byte>();
            const int near = SampleRate / 100, far = SampleRate / 20;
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

                lock (_writeLock)
                {
                    // The sound has no gaps: before the first of it, and where some is missing, there is silence.
                    var start = (time - firstTime + offset) * SampleRate / 10_000_000;
                    if (start - _soundWritten > far) WriteSilence(until: start);
                    // The clock of a microphone is never quite the computer's. One sample more or less at a time is not heard.
                    if (_soundWritten - start > near && frames > 1) frames--;
                    WriteSound(pcm.AsSpan(0, frames * Channels * 2));
                    if (start + frames - _soundWritten > near) WriteSound(pcm.AsSpan((frames - 1) * Channels * 2, Channels * 2));
                }
            }
        }
        catch (Exception e)
        {
            AudioError = Microphone.Explain(e) + " The video goes on without sound.";
            _level = 0;
        }
    }

    private void WriteSilence(long until)
    {
        lock (_writeLock)
            while (_soundWritten < until)
                WriteSound(new byte[Math.Min(until - _soundWritten, SampleRate / 10) * Channels * 2]);
    }

    /// <summary>Writes sound right after what there is.</summary>
    private void WriteSound(ReadOnlySpan<byte> pcm)
    {
        lock (_writeLock)
        {
            var frames = pcm.Length / (Channels * 2);
            var from = _soundWritten * 10_000_000 / SampleRate;
            _soundWritten += frames;
            var sample = MF.CreateSample(pcm, from, _soundWritten * 10_000_000 / SampleRate - from);
            try
            {
                Write(_audioStream, sample);
            }
            finally
            {
                Marshal.Release(sample);
            }
        }
    }

}
