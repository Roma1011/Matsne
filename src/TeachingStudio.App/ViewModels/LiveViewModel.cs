using System.Windows.Input;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Studio;
using TeachingStudio.Engine;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// Going live on Twitch and YouTube, from ShowBright itself: choose where, paste the stream key once, press Go live.
/// Everything technical (server, bitrate, reconnecting) is decided here. What is sent is the audience view window and
/// nothing else.
/// </summary>
public sealed class LiveViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly Func<int, Task<PictureSource>> _picture;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private LiveStreamer? _streamer;
    private bool _busy, _wasLive;
    private string? _problem, _toldSound;
    private long _framesDropped;
    private DateTime _framesLookedAt, _computerBusyUntil;

    /// <summary>A stream started or ended.</summary>
    public event Action? StateChanged;

    /// <param name="main">The control panel.</param>
    /// <param name="picture">Returns the window that shows the picture for a video of this height: the audience view, opened if needed, or a larger one.</param>
    public LiveViewModel(MainViewModel main, Func<int, Task<PictureSource>> picture)
    {
        _main = main;
        _studio = main.Studio;
        _picture = picture;
        var settings = _studio.Config.Live;
        Services =
        [
            new LiveServiceViewModel(this, "Twitch", "rtmps://ingest.global-contribute.live-video.net/app",
                "https://dashboard.twitch.tv/settings/stream", "https://dashboard.twitch.tv/stream-manager",
                "The button opens Twitch. Copy the Primary Stream key there and paste it here. You do this only once.",
                () => settings.Twitch, on => settings.Twitch = on),
            new LiveServiceViewModel(this, "YouTube", "rtmps://a.rtmps.youtube.com:443/live2",
                "https://www.youtube.com/live_dashboard", "https://www.youtube.com/live_dashboard",
                "The button opens YouTube Studio. Copy the stream key there and paste it here. You do this only once. If this channel was never live before, YouTube may need up to 24 hours to allow it.",
                () => settings.YouTube, on => settings.YouTube = on)
            {
                Heights = (() => settings.YouTubeHeight, height => settings.YouTubeHeight = height),
            },
        ];
        Sound = new LiveSoundViewModel(_studio, () =>
        {
            if (_streamer is { } s) s.SoundPrograms = Sound!.Wanted;
        });
        Alerts = new AlertsViewModel(main, () => _main.Compositor);
        OpenCommand = new RelayCommand(() => OpenRequested?.Invoke(), () => !_studio.UsesObs);
        StartCommand = new AsyncCommand(StartAsync, _main.OnError, () => !_busy && !IsRunning && !_studio.UsesObs && _main.IsStudioReady && Services.Any(s => s.IsOn));
        StopCommand = new AsyncCommand(StopAsync, _main.OnError, () => !_busy && IsRunning);
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>The Go live window is wanted.</summary>
    public event Action? OpenRequested;

    public ICommand OpenCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }

    public IReadOnlyList<LiveServiceViewModel> Services { get; }

    internal StudioController Studio => _studio;

    /// <summary>A stream is being sent, or is about to be.</summary>
    public bool IsRunning => _streamer is not null;

    /// <summary>Viewers can see it.</summary>
    public bool IsLive => IsRunning && _wasLive;

    /// <summary>Height of the largest picture that is sent; 0 while nothing is.</summary>
    internal int PictureHeight { get; private set; }

    /// <summary>The stream is made from the audience view and ends with it. A larger picture has a window of its own.</summary>
    public bool UsesAudienceView => IsRunning && PictureHeight <= _studio.Config.Canvas.Height;

    /// <summary>On the button of the panel: "Go live", or how long the stream runs.</summary>
    public string ButtonText => _streamer is not { } s ? "Go live" : _wasLive ? $"{s.Elapsed:hh\\:mm\\:ss}" : "Connecting…";

    /// <summary>What the button leads to, for tooltips and screen readers.</summary>
    public string ActionText => IsRunning ? "You are live. Open the stream" : "Go live on Twitch or YouTube";

    public string Title => !IsRunning ? "Go live" : !_wasLive ? "Connecting…" : IsOnAir ? "You are live" : "Reconnecting…";

    /// <summary>At least one service has the stream at this moment.</summary>
    public bool IsOnAir => _streamer?.Destinations.Any(d => d.State == StreamState.Live) == true;
    public string Elapsed => _wasLive && _streamer is { } s ? $"{s.Elapsed:hh\\:mm\\:ss}" : "";

    /// <summary>The line under the title.</summary>
    public string Hint => IsRunning
        ? "Viewers see your audience view and nothing else, a few seconds later than you."
        : "Choose Twitch, YouTube or both. Viewers see your audience view and nothing else, never your desktop or other windows.";

    /// <summary>How well it goes, while live.</summary>
    public string Health { get; private set; } = "";
    public string HealthState { get; private set; } = "Info";

    /// <summary>Why the stream did not start, or ended; null otherwise.</summary>
    public string? Problem { get => _problem; private set => Set(ref _problem, value); }

    /// <summary>How loud the stream is, 0 to 1.</summary>
    public double Level => _streamer?.Level ?? 0;

    /// <summary>Viewers hear the microphone. Can be changed while live.</summary>
    public bool UseMicrophone
    {
        get => _studio.Config.Live.Microphone;
        set
        {
            _studio.Config.Live.Microphone = value;
            if (_streamer is { } s) s.UseMicrophone = value;
            _studio.SaveConfig();
            OnPropertyChanged();
        }
    }

    /// <summary>Viewers hear what the computer plays. Can be changed while live.</summary>
    public bool UseComputerSound
    {
        get => _studio.Config.Live.ComputerSound;
        set
        {
            _studio.Config.Live.ComputerSound = value;
            if (_streamer is { } s) s.UseComputerSound = value;
            _studio.SaveConfig();
            OnPropertyChanged();
        }
    }

    /// <summary>Who follows, subscribes and so on, in the picture.</summary>
    public AlertsViewModel Alerts { get; }

    /// <summary>Which programs of the computer viewers hear.</summary>
    public LiveSoundViewModel Sound { get; }

    /// <summary>Which microphone it is.</summary>
    public string MicrophoneText => _streamer?.MicrophoneName
        ?? (_studio.Config.Recording.Microphone.Length > 0 ? _studio.Config.Recording.MicrophoneName ?? "The one chosen in Settings, Recording" : "Windows' default microphone");

    public async Task StartAsync()
    {
        if (IsRunning || _busy) return;
        Problem = null;
        var chosen = Services.Where(s => s.IsOn).ToList();
        if (chosen.Count == 0)
        {
            Problem = "Choose Twitch, YouTube or both.";
            return;
        }
        if (chosen.Count(s => !s.TakeKey()) > 0) return; // each one says what is missing

        _busy = true;
        Changed();
        try
        {
            var (width, height) = PictureSize.Of(_studio.Config.Canvas, chosen.Max(s => s.Height));
            PictureHeight = height;
            var window = await _picture(height);
            var streamer = new LiveStreamer(window, new StreamOptions(width, height, _studio.Config.Recording.Microphone, UseMicrophone, UseComputerSound, SoundPrograms: Sound.Wanted),
                [.. chosen.Select(s => new StreamTarget(s.Name, s.Address, s.Key!, PictureSize.Of(_studio.Config.Canvas, s.Height).Height))]);
            _streamer = streamer;
            (_wasLive, _toldSound, _framesDropped, _framesLookedAt, _computerBusyUntil) = (false, null, 0, DateTime.Now, default);
            foreach (var (service, destination) in chosen.Zip(streamer.Destinations)) service.Follow(destination);
            _ = streamer.StartAsync();
            _timer.Start();
        }
        finally
        {
            if (_streamer is null) PictureHeight = 0;
            _busy = false;
            Changed();
        }
    }

    public async Task StopAsync()
    {
        if (_streamer is not { } streamer || _busy) return;
        _busy = true;
        Changed();
        try
        {
            await streamer.StopAsync();
            Finish(streamer, byUser: true);
        }
        finally
        {
            _busy = false;
            Changed();
        }
    }

    private void Tick()
    {
        if (_streamer is not { } streamer || _busy) return;
        if (streamer.Finished.IsCompleted)
        {
            Finish(streamer, byUser: false);
            return;
        }
        foreach (var service in Services)
        {
            if (service.Look() is not var (message, level)) continue;
            _main.Log(message, level);
        }
        if (!_wasLive && streamer.Destinations.Any(d => d.State == StreamState.Live))
        {
            _wasLive = true;
            Changed();
        }
        LookAtHealth(streamer);
        foreach (var name in new[] { nameof(ButtonText), nameof(Title), nameof(IsOnAir), nameof(Elapsed), nameof(Level), nameof(MicrophoneText) }) OnPropertyChanged(name);
    }

    private void LookAtHealth(LiveStreamer streamer)
    {
        var now = DateTime.Now;
        if (now - _framesLookedAt > TimeSpan.FromSeconds(5))
        {
            if (streamer.FramesDropped - _framesDropped > streamer.BestPicturesPerSecond / 2) _computerBusyUntil = now.AddSeconds(15);
            (_framesDropped, _framesLookedAt) = (streamer.FramesDropped, now);
        }

        var sound = UseMicrophone && streamer.MicrophoneError is { } mic ? "Viewers don't hear your microphone: " + mic
            : UseComputerSound && streamer.ComputerSoundError is { } computer ? "Viewers don't hear the computer: " + computer
            : null;
        if (sound is not null && sound != _toldSound) _main.Log(sound, LogLevel.Warning);
        _toldSound = sound;

        var (text, state) =
            sound is not null ? (sound, "Warning")
            : !IsOnAir ? ("", "Info")
            : streamer.VideoBitrate < streamer.BestVideoBitrate * 7 / 10 ? ("The internet is slow just now, so the picture has less detail. It gets better by itself.", "Warning")
            : now < _computerBusyUntil ? ("This computer is very busy, so the picture may stutter. Closing other programs helps.", "Warning")
            : streamer.PicturesPerSecond < streamer.BestPicturesPerSecond
                ? ($"This computer is busy, so viewers get {streamer.PicturesPerSecond} pictures a second just now instead of {streamer.BestPicturesPerSecond}. It goes back by itself.", "Info")
            : streamer.VideoHeight < PictureHeight && PictureHeight > 1080
                ? ($"This computer's graphics card can't send a picture this large, so viewers get {streamer.VideoHeight}p.", "Warning")
            : !UseMicrophone && !UseComputerSound ? ("The stream has no sound: the microphone and the computer are both off.", "Warning")
            : ("The connection is good.", "Good");
        if (text == Health && state == HealthState) return;
        (Health, HealthState) = (text, state);
        OnPropertyChanged(nameof(Health));
        OnPropertyChanged(nameof(HealthState));
    }

    private void Finish(LiveStreamer streamer, bool byUser)
    {
        _timer.Stop();
        foreach (var service in Services) service.Look();
        var lasted = _wasLive ? $" It was {streamer.Elapsed:hh\\:mm\\:ss} long." : "";
        _streamer = null;
        PictureHeight = 0;
        streamer.Dispose();
        foreach (var service in Services) service.Leave();
        if (!byUser && streamer.Error is { } error)
        {
            // A refused key is said at the service itself, where it is pasted again.
            Problem = Services.Any(s => s.Problem is not null) ? null : error;
            _main.Log(error, LogLevel.Error);
        }
        if (_wasLive) _main.Log("The live stream ended." + lasted, byUser ? LogLevel.Success : LogLevel.Warning);
        _wasLive = false;
        (Health, HealthState) = ("", "Info");
        Changed();
    }

    /// <summary>A key that was pasted is kept even when the window is closed without going live.</summary>
    internal void KeepTypedKeys()
    {
        foreach (var service in Services.Where(s => s.HasTyped)) service.TakeKey();
    }

    internal void OnServiceChanged()
    {
        Problem = null;
        CommandManager.InvalidateRequerySuggested();
    }

    private void Changed()
    {
        foreach (var name in new[]
                 {
                     nameof(IsRunning), nameof(IsLive), nameof(IsOnAir), nameof(ButtonText), nameof(ActionText), nameof(Title), nameof(Elapsed), nameof(Hint), nameof(Health),
                     nameof(HealthState), nameof(Level), nameof(MicrophoneText),
                 })
            OnPropertyChanged(name);
        foreach (var service in Services) service.Refresh();
        Alerts.Follow(IsRunning);
        StateChanged?.Invoke();
        CommandManager.InvalidateRequerySuggested();
    }
}

/// <summary>One service in the Go live window: whether it is used, its key, and how it goes.</summary>
public sealed class LiveServiceViewModel : ObservableObject
{
    private readonly LiveViewModel _live;
    private readonly Func<bool> _isOn;
    private readonly Action<bool> _setOn;
    private StreamDestination? _destination;
    private StreamState? _seen;
    private bool _changing;
    private string _typed = "";
    private string? _problem;

    internal LiveServiceViewModel(LiveViewModel live, string name, string address, string keyPage, string dashboard, string keyHint, Func<bool> isOn, Action<bool> setOn)
    {
        (_live, Name, Address, KeyHint, _isOn, _setOn) = (live, name, address, keyHint, isOn, setOn);
        Key = live.Studio.Secrets.LoadStreamKey(name);
        GetKeyCommand = new RelayCommand(() => SetupGuideViewModel.OpenUrl(keyPage));
        OpenCommand = new RelayCommand(() => SetupGuideViewModel.OpenUrl(dashboard));
        ChangeKeyCommand = new RelayCommand(() =>
        {
            _changing = true;
            Refresh();
        });
    }

    public string Name { get; }
    public string KeyHint { get; }
    public string OpenText => "Open " + Name;
    public ICommand GetKeyCommand { get; }
    public ICommand ChangeKeyCommand { get; }
    /// <summary>The service's own page with the title, the chat and who may watch.</summary>
    public ICommand OpenCommand { get; }

    /// <summary>Where the stream goes; tests put a server of their own here.</summary>
    internal string Address { get; set; }
    /// <summary>The saved stream key. Never shown and never logged.</summary>
    internal string? Key { get; private set; }

    public bool IsOn
    {
        get => _isOn();
        set
        {
            _setOn(value);
            _live.Studio.SaveConfig();
            Problem = null;
            Refresh();
            _live.OnServiceChanged();
        }
    }

    /// <summary>Where the size of this service's picture is kept; null when it takes no more than Full HD.</summary>
    internal (Func<int> Get, Action<int> Set)? Heights { private get; init; }

    internal int Height => Heights?.Get() ?? 1080;

    /// <summary>The picture's size can be chosen.</summary>
    public bool HasSizes => Heights is not null && IsOn && !_live.IsRunning;
    public IReadOnlyList<PictureSize> Sizes => PictureSize.All;

    public PictureSize Size
    {
        get => PictureSize.Named(Height);
        set
        {
            if (value is null || value == Size) return;
            Heights?.Set(value.Height);
            _live.Studio.SaveConfig();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeHint));
        }
    }

    /// <summary>What a larger picture needs.</summary>
    public string SizeHint => Size.Height switch
    {
        <= 1080 => "Right for nearly everyone.",
        <= 1440 => "Needs a good graphics card and about 20 Mbit/s of upload. Games and windows larger than Full HD keep their detail.",
        _ => "Needs a strong graphics card and about 45 Mbit/s of upload. Games and windows larger than Full HD keep their detail.",
    };

    public bool CanChoose => !_live.IsRunning;
    public bool AsksForKey => IsOn && !_live.IsRunning && (Key is null || _changing);
    public bool HasSavedKey => IsOn && !_live.IsRunning && !AsksForKey;
    public bool IsUsed => _destination is not null;
    /// <summary>While live, only the services in use are in the window.</summary>
    public bool IsShown => CanChoose || IsUsed;

    /// <summary>What is in the key field.</summary>
    public string TypedKey
    {
        set
        {
            _typed = value;
            Problem = null;
        }
    }

    internal bool HasTyped => _typed.Length > 0;

    /// <summary>What is wrong with the key; null while nothing is.</summary>
    public string? Problem { get => _problem; private set => Set(ref _problem, value); }

    /// <summary>How it goes, while a stream runs.</summary>
    public string StateText => _destination is not { } d ? "" : d.State switch
    {
        StreamState.Live => "Live",
        StreamState.Connecting => "Connecting…",
        StreamState.Reconnecting => $"{d.Problem} Trying again…",
        StreamState.Failed => $"{d.Problem} End the stream to paste the key again.",
        _ => "",
    };

    public string State => _destination?.State switch
    {
        StreamState.Live => "Good",
        StreamState.Failed => "Error",
        null or StreamState.Ended => "Info",
        _ => "Warning",
    };

    /// <summary>Saves a key that was typed. False when there is none to use, with <see cref="Problem"/> saying why.</summary>
    internal bool TakeKey()
    {
        var typed = StreamKeys.Clean(_typed);
        if (typed.Length == 0)
        {
            if (Key is not null)
            {
                _changing = false;
                Refresh();
                return true;
            }
            Problem = "Paste the stream key first.";
            return false;
        }
        if (StreamKeys.ProblemOf(Name, typed) is { } problem)
        {
            Problem = problem;
            return false;
        }
        _live.Studio.Secrets.SaveStreamKey(Name, typed);
        Key = typed;
        _typed = "";
        _changing = false;
        Problem = null;
        Refresh();
        return true;
    }

    internal void Follow(StreamDestination destination)
    {
        (_destination, _seen) = (destination, StreamState.Connecting);
        Problem = null;
        Refresh();
    }

    /// <summary>What changed since the last look, for the log.</summary>
    internal (string Message, LogLevel Level)? Look()
    {
        if (_destination is not { } d) return null;
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(State));
        if (d.State == _seen) return null;
        var before = _seen;
        _seen = d.State;
        return d.State switch
        {
            StreamState.Live => ($"{(before == StreamState.Reconnecting ? "Live again" : "Live")} on {Name}.", LogLevel.Success),
            StreamState.Reconnecting => ($"{d.Problem} Trying again…", LogLevel.Warning),
            StreamState.Failed => ($"{d.Problem}{(d.Answer is { } answer ? $" ({answer})" : "")}", LogLevel.Error),
            _ => null,
        };
    }

    internal void Leave()
    {
        if (_destination is { State: StreamState.Failed, Problem: { } problem })
        {
            // The key was wrong: the field for it is open again.
            Problem = problem + " Copy it again and paste it here.";
            _changing = true;
        }
        _destination = null;
        Refresh();
    }

    internal void Refresh()
    {
        foreach (var name in new[] { nameof(IsOn), nameof(CanChoose), nameof(AsksForKey), nameof(HasSavedKey), nameof(IsUsed), nameof(IsShown), nameof(HasSizes), nameof(StateText), nameof(State) })
            OnPropertyChanged(name);
    }
}

/// <summary>What people paste as a stream key.</summary>
internal static class StreamKeys
{
    /// <summary>Without spaces and line ends around it, and without the server address some pages show before it.</summary>
    public static string Clean(string typed)
    {
        var key = typed.Trim().Trim('"', '\'');
        return key.Contains("://") ? key[(key.LastIndexOf('/') + 1)..] : key;
    }

    /// <summary>What is wrong with a key, as far as it can be seen; null when it may be right.</summary>
    public static string? ProblemOf(string service, string key)
    {
        var groups = key.Split('-');
        var youTube = groups.Length is 4 or 5 && groups.All(g => g.Length == 4);
        if (service == "Twitch" && youTube) return "This looks like a key from YouTube. Twitch's begins with live_.";
        if (service == "YouTube" && key.StartsWith("live_", StringComparison.Ordinal)) return "This looks like a key from Twitch. YouTube's has groups of four letters, with lines between them.";
        if (key.Length < 12 || key.Any(c => char.IsWhiteSpace(c) || c is '<' or '>' or '•' or '*'))
            return "This is not a stream key. Use the Copy button beside the key on the page, then paste it here.";
        return null;
    }
}
