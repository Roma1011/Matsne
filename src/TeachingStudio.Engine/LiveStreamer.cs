using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <param name="Width">Width of the video, in pixels (even). A service can get a smaller one, see <see cref="StreamTarget.Height"/>.</param>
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

    /// <summary>How many times more pixels a picture has than Full HD; 1 for smaller ones, whose bits stay as they are.</summary>
    internal static double TimesFullHd(int width, int height) => Math.Max(1, width * (double)height / (1920 * 1080));

    /// <summary>Bits per second for a picture of this size: in the middle of what YouTube asks for with 1440p and 4K.</summary>
    public static int BitrateOf(int width, int height, int fullHd = StandardVideoBitrate) =>
        TimesFullHd(width, height) is var times && times <= 1.05 ? fullHd : (int)(times * 9_000_000);
}

/// <summary>
/// Sends one window live to services such as Twitch and YouTube: ShowBright's audience view, so exactly what viewers
/// see, with the microphone and, if wanted, the computer's sound. It is encoded once for every size that is asked for,
/// whatever the number of services.
/// </summary>
public sealed class LiveStreamer : IDisposable
{
    private readonly PictureSource _source;
    private readonly StreamOptions _options;
    private readonly IReadOnlyList<StreamTarget> _targets;
    private readonly Thread _thread;
    private readonly Stopwatch _clock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<StreamDestination, Video> _videoOf = [];
    private volatile Video[] _videos = [];
    private GraphicsCard? _card;
    private SoundMixer? _mixer;
    private Task[] _sending = [];
    private volatile bool _useMicrophone, _useComputerSound;
    private volatile IReadOnlyList<string>? _soundPrograms;

    public LiveStreamer(PictureSource source, StreamOptions options, IReadOnlyList<StreamTarget> targets)
    {
        _source = source;
        _targets = targets;
        _options = options with { Width = options.Width & ~1, Height = options.Height & ~1 };
        (_useMicrophone, _useComputerSound, _soundPrograms) = (options.UseMicrophone, options.UseComputerSound, options.SoundPrograms);
        Destinations = [.. targets.Select(Destination)];
        _thread = new Thread(Run) { IsBackground = true, Name = "Live stream", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);

        StreamDestination Destination(StreamTarget target)
        {
            StreamDestination? made = null;
            return made = new StreamDestination(target, () => _videoOf[made!].Describe(), () => _videoOf[made!].Encoder.VideoHeader);
        }
    }

    public IReadOnlyList<StreamDestination> Destinations { get; }
    public TimeSpan Elapsed => _clock.Elapsed;
    /// <summary>Why the stream ended on its own, or did not start; null while all is well.</summary>
    public string? Error { get; private set; }
    public bool IsRunning => _clock.IsRunning;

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

    /// <summary>Bits per second of the picture just now, where the internet is slowest.</summary>
    public int VideoBitrate => Slowest?.Bitrate ?? _options.VideoBitrate;
    /// <summary>The best that one has: what <see cref="VideoBitrate"/> is on a good connection.</summary>
    public int BestVideoBitrate => Slowest?.BestBitrate ?? _options.VideoBitrate;
    private Video? Slowest => _videos.MinBy(v => (double)v.Bitrate / v.BestBitrate);
    /// <summary>Pictures per second at best: 30 when the graphics card can't encode.</summary>
    public int BestPicturesPerSecond => _videos is [var first, ..] ? first.FramesPerSecond : _options.FramesPerSecond;
    /// <summary>Pictures per second just now: fewer while the computer is too busy.</summary>
    public int PicturesPerSecond => _videos is { Length: > 0 } videos ? videos.Min(v => v.Pace.PicturesPerSecond) : _options.FramesPerSecond;
    /// <summary>Height of the largest video: smaller when the graphics card can't encode.</summary>
    public int VideoHeight => _videos is { Length: > 0 } videos ? videos.Max(v => v.Height) : _options.Height;
    /// <summary>The pictures stay on the graphics card from the window to the encoder.</summary>
    internal bool IsAllOnGraphicsCard => _card is not null;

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
        PictureCapture? capture = null;
        Thread? sound = null;
        FineTimer.Begin();
        try
        {
            WinRT.InitializeThread();
            Com.Check(MF.MFStartup(MF.Version, 0), "Starting Media Foundation");
            try
            {
                OpenEncoders();
                capture = new PictureCapture(_source, _card);
                capture.Start();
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
                foreach (var video in _videos) video.Dispose();
                capture?.Dispose();
                _card?.Dispose();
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
    /// The graphics card's encoder costs next to nothing, and with it every service gets the size it is to have. Without
    /// one the processor does it, and all get one smaller picture, half as often: Full HD would take most of a usual processor.
    /// </summary>
    private void OpenEncoders()
    {
        if (UseGraphicsCard)
        {
            try
            {
                _card = new GraphicsCard();
                if (Open(_options.Height, _options.FramesPerSecond, hardware: true)) return;
            }
            catch (Exception) { /* its encoders are all in use, or its driver can't do this */ }
            Close();
            _card?.Dispose();
            _card = null;
            try
            {
                if (Open(1080, _options.FramesPerSecond, hardware: true)) return;
            }
            catch (Exception) { /* the processor does it */ }
            Close();
        }
        Open(720, Math.Min(_options.FramesPerSecond, 30), hardware: false);

        bool Open(int highest, int framesPerSecond, bool hardware)
        {
            var videos = new List<Video>();
            foreach (var same in Destinations.Zip(_targets).GroupBy(d => Math.Min(highest, d.Second.Height is > 0 and var h && h < _options.Height ? h : _options.Height) & ~1))
            {
                var width = (int)Math.Round(_options.Width * (double)same.Key / _options.Height) & ~1;
                var bitrate = StreamOptions.BitrateOf(width, same.Key, _options.VideoBitrate);
                var video = new Video(width, same.Key, framesPerSecond, hardware ? bitrate : Math.Min(bitrate, 3_500_000), [.. same.Select(d => d.First)], hardware, _card);
                videos.Add(video);
                _videos = [.. videos];
                foreach (var destination in video.Destinations) _videoOf[destination] = video;
                if (hardware && !video.Encoder.IsOnGraphicsCard) return false;
            }
            return true;
        }

        void Close()
        {
            foreach (var video in _videos) video.Dispose();
            _videos = [];
        }
    }

    /// <summary>False: as on a computer whose graphics card can't encode. For tests.</summary>
    internal static bool UseGraphicsCard { get; set; } = true;

    // ------------------------------------------------------------------ picture

    /// <summary>Runs before each picture; a test makes the computer busy with it.</summary>
    internal Action? BeforePicture { get; set; }

    private void SendPictures(PictureCapture capture)
    {
        var videos = _videos;
        var framesPerSecond = videos[0].FramesPerSecond;
        var period = 10_000_000L / framesPerSecond;
        var late = Math.Max(2, framesPerSecond / 15);
        long index = 0, second = 0;
        while (!_stop.IsCancellationRequested)
        {
            var due = index * period;
            while (!_stop.IsCancellationRequested && _clock.Elapsed.Ticks < due) Thread.Sleep(1);
            BeforePicture?.Invoke();
            // Behind by more than 1/15 second (a busy computer): skip to now. The picture before stays meanwhile.
            var now = _clock.Elapsed.Ticks / period;
            if (now > index + late)
            {
                FramesDropped += now - index;
                foreach (var video in videos) video.Pace.Miss(now - index);
                index = now;
            }
            if (capture.Error is { } error)
            {
                Error = error.Contains("closed", StringComparison.OrdinalIgnoreCase) ? "The audience view was closed, so the stream ended." : error + " The stream ended.";
                return;
            }
            if (videos.Select(v => v.Encoder.Error).FirstOrDefault(e => e is not null) is { } broken)
            {
                Error = broken + " The stream ended.";
                return;
            }
            capture.IsHalved = videos.All(v => v.Pace.IsHalved);
            if (videos.Any(v => v.Pace.IsNew(index)))
            {
                var changed = capture.IsOnCard
                    ? capture.TryTake()
                    : capture.TryRead((pixels, w, h) => { foreach (var video in videos) video.Take(pixels, w, h); });
                if (changed) PicturesChanged++;
            }
            foreach (var video in videos)
                if (!video.Send(capture, index, index * period)) FramesDropped++;
            PicturesRead = capture.Sequence;
            index++;
            if (index / framesPerSecond is var passed && passed != second)
            {
                second = passed;
                foreach (var video in videos)
                {
                    video.Pace.EndSecond();
                    video.Adapt(_clock.Elapsed.Ticks);
                }
                if (Destinations.All(d => d.State == StreamState.Failed))
                {
                    Error = string.Join(" ", Destinations.Select(d => d.Problem));
                    return;
                }
            }
        }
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
                foreach (var video in _videos)
                    video.Encoder.WriteAudio(MemoryMarshal.AsBytes(samples.AsSpan()), at * 10_000_000 / Engine.Microphone.Rate, piece * 10_000_000L / Engine.Microphone.Rate);
                at += piece;
            }
        }
        catch (Exception e)
        {
            Error ??= "Sound: " + e.Message;
            _stop.Cancel();
        }
    }

    // ------------------------------------------------------------------ one size of the video

    /// <summary>The video in one size, for the services that get this one, with as many bits as their connections take.</summary>
    private sealed class Video : IDisposable
    {
        private readonly int _width;
        private readonly CardConverter? _converter;
        private readonly byte[] _frame = [], _converted = [];
        private readonly Queue<StreamPacket> _pictures = [], _sounds = [];
        private readonly object _order = new();
        private readonly Queue<long[]> _sentBefore = [];
        private long _changedAt = -60 * 10_000_000L;

        public Video(int width, int height, int framesPerSecond, int bitrate, IReadOnlyList<StreamDestination> destinations, bool hardware, GraphicsCard? card)
        {
            (_width, Height, FramesPerSecond, BestBitrate, Bitrate, Destinations) = (width, height, framesPerSecond, bitrate, bitrate, destinations);
            Pace = new Pace(framesPerSecond);
            Encoder = new StreamEncoder(width, height, framesPerSecond, bitrate, StreamOptions.AudioBitrate, InOrder, hardware, card);
            if (card is not null)
            {
                try { _converter = new CardConverter(card, width, height, framesPerSecond); }
                catch
                {
                    Encoder.Dispose();
                    throw;
                }
                return;
            }
            _frame = new byte[width * height * 4];
            _converted = new byte[Nv12.Size(width, height)];
            Nv12.FromRgb(_frame, width, height, _converted); // black until the first picture
        }

        public int Height { get; }
        public int FramesPerSecond { get; }
        public int BestBitrate { get; }
        public int Bitrate { get; private set; }
        public Pace Pace { get; }
        public StreamEncoder Encoder { get; }
        public IReadOnlyList<StreamDestination> Destinations { get; }

        public (string, object)[] Describe() =>
        [
            ("duration", 0), ("width", _width), ("height", Height), ("videocodecid", 7), ("videodatarate", BestBitrate / 1000),
            ("framerate", FramesPerSecond), ("audiocodecid", 10), ("audiodatarate", StreamOptions.AudioBitrate / 1000),
            ("audiosamplerate", Engine.Microphone.Rate), ("audiosamplesize", 16), ("stereo", true), ("encoder", "ShowBright"),
        ];

        /// <summary>A new picture of the window, when the processor does the work.</summary>
        public void Take(byte[] pixels, int width, int height)
        {
            PictureFit.Fit(pixels, width, height, _frame, _width, Height);
            Nv12.FromRgb(_frame, _width, Height, _converted);
        }

        /// <summary>Hands the encoder its next picture. False when that one was left out, because the encoder can't keep up.</summary>
        public bool Send(PictureCapture capture, long index, long time)
        {
            // An encoder that can't keep up would collect pictures without an end. The first to go are those that repeat the one before.
            var behind = Encoder.Behind(time).TotalSeconds;
            if (behind <= 0.5 && !Pace.IsNew(index) && behind >= 0.1) return true;
            var sent = behind <= 0.5 && Write();
            if (!sent) Pace.Miss(1);
            return sent;

            bool Write()
            {
                if (!capture.IsOnCard)
                {
                    Encoder.WriteVideo(_converted, time);
                    return true;
                }
                var sample = _converter!.Convert(capture.Current, time, 10_000_000L / FramesPerSecond);
                if (sample == 0) return false;
                try { Encoder.WriteVideo(sample, time); }
                finally { Marshal.Release(sample); }
                return true;
            }
        }

        /// <summary>Fewer bits while the internet can't take them, and slowly back up when it can.</summary>
        public void Adapt(long now)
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
            var since = (now - _changedAt) / 1e7;
            var times = StreamOptions.TimesFullHd(_width, Height);
            var wanted = Bitrate;
            if (waiting > 0.7 && since > 2.5)
            {
                // Below what the connection takes, so that what waits is sent as well.
                var takes = (sent[slowest.Index] - before[slowest.Index]) * 8 / seconds - StreamOptions.AudioBitrate;
                wanted = Math.Max((int)(StreamOptions.LeastVideoBitrate * times), (int)Math.Clamp(takes * 7 / 10, Bitrate / 4, Bitrate * 4L / 5));
            }
            else if (waiting < 0.4 && since > 20)
            {
                wanted = (int)Math.Min(BestBitrate, Bitrate * 5L / 4);
            }
            if (wanted == Bitrate || !Encoder.SetVideoBitrate(wanted)) return;
            Bitrate = wanted;
            Pace.HasFewBits = wanted < StreamOptions.LeastBitrateFor60 * times;
            _changedAt = now;
        }

        /// <summary>
        /// The encoders deliver pictures and sound each at their own pace; services want one line of time. The sound is the
        /// later one, and never stops.
        /// </summary>
        private void InOrder(StreamPacket packet)
        {
            lock (_order)
            {
                (packet.IsVideo ? _pictures : _sounds).Enqueue(packet);
                while (_pictures.Count > 0 && _sounds.Count > 0 || _pictures.Count > FramesPerSecond * 2)
                {
                    var next = _sounds.Count > 0 && _sounds.Peek().Time < _pictures.Peek().Time ? _sounds.Dequeue() : _pictures.Dequeue();
                    foreach (var destination in Destinations) destination.Offer(next);
                }
            }
        }

        public void Dispose()
        {
            Encoder.Dispose();
            _converter?.Dispose();
        }
    }
}
