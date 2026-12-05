using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <param name="Width">Width of the video, in pixels (even).</param>
/// <param name="Height">Height of the video, in pixels (even).</param>
/// <param name="Microphone">Empty: Windows' default microphone. Otherwise its id, or a part of its name.</param>
/// <param name="UseMicrophone">Viewers hear the microphone from the start.</param>
/// <param name="UseComputerSound">Viewers hear what the computer plays from the start.</param>
/// <param name="FramesPerSecond">Pictures per second at best. A busy computer sends half as many new ones for a while, and one whose graphics card can't encode never more than 30.</param>
/// <param name="VideoBitrate">Bits per second of the picture at best, up to Full HD. A slow internet connection gets fewer, a larger picture more.</param>
/// <param name="SoundPrograms">The programs viewers hear of the computer's sound, by their file names; null: everything it plays.</param>
public sealed record StreamOptions(int Width, int Height, string Microphone, bool UseMicrophone, bool UseComputerSound, int FramesPerSecond = 60, int VideoBitrate = StreamOptions.StandardVideoBitrate,
    IReadOnlyList<string>? SoundPrograms = null)
{
    public const int AudioBitrate = 160_000;
    /// <summary>The most Twitch takes, and what it asks for with Full HD at 60 pictures a second.</summary>
    public const int StandardVideoBitrate = 6_000_000;
    /// <summary>The picture is still readable; with less, it is better to leave pictures out.</summary>
    public const int LeastVideoBitrate = 1_200_000;
    /// <summary>With less, 30 pictures a second look better than 60: each one gets twice the bits.</summary>
    public const int LeastBitrateFor60 = 3_500_000;
}

/// <summary>
/// Sends one window live to services such as Twitch and YouTube: ShowBright's audience view, so exactly what viewers
/// see, with the microphone and, if wanted, the computer's sound. It is encoded once, whatever the number of services.
/// </summary>
public sealed class LiveStreamer : IDisposable
{
    private readonly IntPtr _window;
    private StreamOptions _options;
    private readonly Thread _thread;
    private readonly Stopwatch _clock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<StreamPacket> _pictures = [], _sounds = [];
    private readonly object _order = new();
    private StreamEncoder? _encoder;
    private SoundMixer? _mixer;
    private Task[] _sending = [];
    private readonly Queue<long[]> _sentBefore = [];
    private long _changedAt = -60 * 10_000_000L;
    private Pace? _pace;
    private volatile bool _useMicrophone, _useComputerSound;
    private volatile IReadOnlyList<string>? _soundPrograms;

    public LiveStreamer(IntPtr window, StreamOptions options, IReadOnlyList<StreamTarget> targets)
    {
        _window = window;
        _options = options with { Width = options.Width & ~1, Height = options.Height & ~1 };
        VideoBitrate = options.VideoBitrate;
        (_useMicrophone, _useComputerSound, _soundPrograms) = (options.UseMicrophone, options.UseComputerSound, options.SoundPrograms);
        Destinations = [.. targets.Select(t => new StreamDestination(t, Describe, () => _encoder?.VideoHeader))];
        _thread = new Thread(Run) { IsBackground = true, Name = "Live stream", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public IReadOnlyList<StreamDestination> Destinations { get; }
    public TimeSpan Elapsed => _clock.Elapsed;
    /// <summary>Why the stream ended on its own, or did not start; null while all is well.</summary>
    public string? Error { get; private set; }
    public bool IsRunning => _clock.IsRunning;
    /// <summary>Bits per second of the picture just now: fewer while the internet is slow.</summary>
    public int VideoBitrate { get; private set; }

    /// <summary>Viewers hear the microphone. Can be changed while live.</summary>
    public bool UseMicrophone
    {
        get => _useMicrophone;
        set
        {
            _useMicrophone = value;
            if (_mixer is { } mixer) mixer.UseMicrophone = value;
        }
    }

    /// <summary>Viewers hear what the computer plays. Can be changed while live.</summary>
    public bool UseComputerSound
    {
        get => _useComputerSound;
        set
        {
            _useComputerSound = value;
            if (_mixer is { } mixer) mixer.UseComputer = value;
        }
    }

    /// <summary>The programs viewers hear, by their file names; null: everything the computer plays. Can be changed while live.</summary>
    public IReadOnlyList<string>? SoundPrograms
    {
        get => _soundPrograms;
        set
        {
            _soundPrograms = value;
            if (_mixer is { } mixer) mixer.Programs = value;
        }
    }

    public string? MicrophoneName => _mixer?.MicrophoneName;
    public string? MicrophoneError => _mixer?.MicrophoneError;
    public string? ComputerSoundError => _mixer?.ComputerError;
    /// <summary>How loud the stream is just now, 0 to 1.</summary>
    public float Level => _mixer?.Level ?? 0;
    /// <summary>Pictures left out because the computer could not keep up.</summary>
    public long FramesDropped { get; private set; }
    /// <summary>Pictures that were sent and differ from the one before: what a viewer sees move.</summary>
    public long PicturesChanged { get; private set; }
    /// <summary>Pictures of the window that were read, for tests.</summary>
    internal long PicturesRead { get; private set; }

    /// <summary>The best this stream has: what <see cref="VideoBitrate"/> is on a good connection.</summary>
    public int BestVideoBitrate => _options.VideoBitrate;
    /// <summary>Pictures per second at best: 30 when the graphics card can't encode.</summary>
    public int BestPicturesPerSecond => _options.FramesPerSecond;
    /// <summary>Pictures per second just now: fewer while the computer is too busy.</summary>
    public int PicturesPerSecond => _pace?.PicturesPerSecond ?? _options.FramesPerSecond;
    /// <summary>Height of the video: smaller when the graphics card can't encode.</summary>
    public int VideoHeight => _options.Height;

    /// <summary>Completes when the stream has ended.</summary>
    public Task Finished => _finished.Task;

    /// <summary>Starts; waits until every service has taken or refused the stream, or could not be reached.</summary>
    public async Task StartAsync()
    {
        _thread.Start();
        await Task.WhenAny(_started.Task, _finished.Task);
        await Task.WhenAny(Task.WhenAll(Destinations.Select(d => d.Answered)), _finished.Task);
    }

    public Task StopAsync()
    {
        _stop.Cancel();
        return _finished.Task;
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_thread.IsAlive) _thread.Join(10_000);
    }

    private void Run()
    {
        WindowCapture? capture = null;
        Thread? sound = null;
        FineTimer.Begin();
        try
        {
            WinRT.InitializeThread();
            Com.Check(MF.MFStartup(MF.Version, 0), "Starting Media Foundation");
            try
            {
                capture = new WindowCapture(_window, showCursor: false, forVideo: true) { Active = true };
                capture.Start();
                OpenEncoder();
                _clock.Start();
                _mixer = new SoundMixer(_options.Microphone, _useMicrophone, _useComputerSound, _soundPrograms, _clock);
                sound = new Thread(SendSound) { IsBackground = true, Name = "Live stream sound", Priority = ThreadPriority.AboveNormal };
                sound.SetApartmentState(ApartmentState.MTA);
                sound.Start();
                _sending = [.. Destinations.Select(d => Task.Run(() => d.RunAsync(_stop.Token)))];
                _started.TrySetResult();
                SendPictures(capture);
            }
            finally
            {
                _stop.Cancel();
                sound?.Join(3000);
                _mixer?.Dispose();
                Task.WaitAll(_sending, 5000);
                _encoder?.Dispose();
                capture?.Dispose();
                _clock.Stop();
                MF.MFShutdown();
            }
        }
        catch (Exception e)
        {
            Error ??= e.Message;
        }
        finally
        {
            FineTimer.End();
            _finished.TrySetResult();
        }
    }

    /// <summary>
    /// The graphics card's encoder costs next to nothing. Without one the processor does it, and gets a smaller picture,
    /// half as often: Full HD would take most of a usual processor.
    /// </summary>
    private void OpenEncoder()
    {
        if (UseGraphicsCard)
        {
            try
            {
                _encoder = Open(hardware: true);
                if (_encoder.IsOnGraphicsCard) return;
                _encoder.Dispose();
            }
            catch (Exception) { /* its encoders are all in use, or its driver fails: the processor does it */ }
        }
        var scale = Math.Min(1.0, 720.0 / _options.Height);
        _options = _options with
        {
            Width = (int)(_options.Width * scale) & ~1, Height = (int)(_options.Height * scale) & ~1, VideoBitrate = Math.Min(_options.VideoBitrate, 3_500_000),
            FramesPerSecond = Math.Min(_options.FramesPerSecond, 30),
        };
        VideoBitrate = _options.VideoBitrate;
        _encoder = Open(hardware: false);

        StreamEncoder Open(bool hardware) =>
            new(_options.Width, _options.Height, _options.FramesPerSecond, _options.VideoBitrate, StreamOptions.AudioBitrate, InOrder, hardware);
    }

    /// <summary>False: as on a computer whose graphics card can't encode. For tests.</summary>
    internal static bool UseGraphicsCard { get; set; } = true;

    private (string, object)[] Describe() =>
    [
        ("duration", 0), ("width", _options.Width), ("height", _options.Height), ("videocodecid", 7), ("videodatarate", _options.VideoBitrate / 1000),
        ("framerate", _options.FramesPerSecond), ("audiocodecid", 10), ("audiodatarate", StreamOptions.AudioBitrate / 1000),
        ("audiosamplerate", Engine.Microphone.Rate), ("audiosamplesize", 16), ("stereo", true), ("encoder", "ShowBright"),
    ];

    // ------------------------------------------------------------------ picture

    /// <summary>Runs before each picture; a test makes the computer busy with it.</summary>
    internal Action? BeforePicture { get; set; }

    private void SendPictures(WindowCapture capture)
    {
        var period = 10_000_000L / _options.FramesPerSecond;
        var frame = new byte[_options.Width * _options.Height * 4];
        var converted = new byte[Nv12.Size(_options.Width, _options.Height)];
        Nv12.FromRgb(frame, _options.Width, _options.Height, converted); // black until the first picture
        var pace = _pace = new Pace(_options.FramesPerSecond);
        var late = Math.Max(2, _options.FramesPerSecond / 15);
        long seen = 0, index = 0, second = 0;
        while (!_stop.IsCancellationRequested)
        {
            var due = index * period;
            while (!_stop.IsCancellationRequested && _clock.Elapsed.Ticks < due) Thread.Sleep(1);
            BeforePicture?.Invoke();
            // Behind by more than 1/15 second (a busy computer): skip to now. The picture before stays meanwhile.
            var now = _clock.Elapsed.Ticks / period;
            if (now > index + late)
            {
                LeaveOut(now - index);
                index = now;
            }
            if (capture.Error is { } error)
            {
                Error = error.Contains("closed", StringComparison.OrdinalIgnoreCase) ? "The audience view was closed, so the stream ended." : error + " The stream ended.";
                return;
            }
            if (_encoder!.Error is { } broken)
            {
                Error = broken + " The stream ended.";
                return;
            }
            capture.IsHalved = pace.IsHalved;
            var isNew = pace.IsNew(index);
            if (isNew && capture.Frames.TryRead(ref seen, (pixels, w, h) => PictureFit.Fit(pixels, w, h, frame, _options.Width, _options.Height)))
            {
                Nv12.FromRgb(frame, _options.Width, _options.Height, converted);
                PicturesChanged++;
            }
            // An encoder that can't keep up would collect pictures without an end. The first to go are those that repeat the one before.
            var behind = _encoder.Behind(index * period).TotalSeconds;
            if (behind > 0.5) LeaveOut(1);
            else if (isNew || behind < 0.1) _encoder.WriteVideo(converted, index * period);
            PicturesRead = capture.Frames.Sequence;
            index++;
            if (index / _options.FramesPerSecond is var passed && passed != second)
            {
                second = passed;
                pace.EndSecond();
                Adapt();
                if (Destinations.All(d => d.State == StreamState.Failed))
                {
                    Error = string.Join(" ", Destinations.Select(d => d.Problem));
                    return;
                }
            }
        }
    }

    private void LeaveOut(long pictures)
    {
        FramesDropped += pictures;
        _pace!.Miss(pictures);
    }

    /// <summary>Fewer bits while the internet can't take them, and slowly back up when it can.</summary>
    private void Adapt()
    {
        // What each connection took per second, over the last two seconds.
        var sent = Destinations.Select(d => d.SentBytes).ToArray();
        var before = _sentBefore.Count > 0 ? _sentBefore.Peek() : sent;
        var seconds = Math.Max(1, _sentBefore.Count);
        _sentBefore.Enqueue(sent);
        if (_sentBefore.Count > 2) _sentBefore.Dequeue();

        var slowest = Destinations.Index().Where(d => d.Item.State == StreamState.Live).OrderByDescending(d => d.Item.Waiting).FirstOrDefault();
        if (slowest.Item is null) return;
        var waiting = slowest.Item.Waiting.TotalSeconds;
        var since = (_clock.Elapsed.Ticks - _changedAt) / 1e7;
        var wanted = VideoBitrate;
        if (waiting > 0.7 && since > 2.5)
        {
            // Below what the connection takes, so that what waits is sent as well.
            var takes = (sent[slowest.Index] - before[slowest.Index]) * 8 / seconds - StreamOptions.AudioBitrate;
            wanted = Math.Max(StreamOptions.LeastVideoBitrate, (int)Math.Clamp(takes * 7 / 10, VideoBitrate / 4, VideoBitrate * 4 / 5));
        }
        else if (waiting < 0.4 && since > 20)
        {
            wanted = Math.Min(_options.VideoBitrate, VideoBitrate * 5 / 4);
        }
        if (wanted == VideoBitrate || !_encoder!.SetVideoBitrate(wanted)) return;
        VideoBitrate = wanted;
        _pace!.HasFewBits = wanted < StreamOptions.LeastBitrateFor60;
        _changedAt = _clock.Elapsed.Ticks;
    }

    // ------------------------------------------------------------------ sound

    private void SendSound()
    {
        WinRT.InitializeThread();
        const int piece = 1024;
        var samples = new short[piece * Engine.Microphone.Channels];
        long at = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var ready = _clock.ElapsedTicks * Engine.Microphone.Rate / Stopwatch.Frequency - SoundMixer.DelayFrames;
                if (at + piece > ready)
                {
                    Thread.Sleep(5);
                    continue;
                }
                _mixer!.Mix(at, samples);
                _encoder!.WriteAudio(MemoryMarshal.AsBytes(samples.AsSpan()), at * 10_000_000 / Engine.Microphone.Rate, piece * 10_000_000L / Engine.Microphone.Rate);
                at += piece;
            }
        }
        catch (Exception e)
        {
            Error ??= "Sound: " + e.Message;
            _stop.Cancel();
        }
    }

    // ------------------------------------------------------------------ order

    /// <summary>
    /// The encoders deliver pictures and sound each at their own pace; services want one line of time. The sound is the
    /// later one, and never stops.
    /// </summary>
    private void InOrder(StreamPacket packet)
    {
        lock (_order)
        {
            (packet.IsVideo ? _pictures : _sounds).Enqueue(packet);
            while (_pictures.Count > 0 && _sounds.Count > 0 || _pictures.Count > _options.FramesPerSecond * 2)
            {
                var next = _sounds.Count > 0 && _sounds.Peek().Time < _pictures.Peek().Time ? _sounds.Dequeue() : _pictures.Dequeue();
                foreach (var destination in Destinations) destination.Offer(next);
            }
        }
    }

}
