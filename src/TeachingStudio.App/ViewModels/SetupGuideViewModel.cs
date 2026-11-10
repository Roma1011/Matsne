using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The setup guide: connects to OBS, picks the screen for the audience window, builds the studio in OBS and
/// picks the camera, so ShowBright fits any computer. It opens by itself on the very first start, and any time
/// from Setup guide in the toolbar. Every step can be skipped; nothing is deleted.
/// </summary>
public sealed class SetupGuideViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private GuideStepViewModel _current;
    private string? _errorText;
    private bool _ticking;
    private bool _closed;

    public SetupGuideViewModel(MainViewModel main)
    {
        Main = main;
        // The built-in engine needs no OBS: no OBS step and no studio to build in OBS.
        Steps = main.UsesObs
            ?
            [
                new WelcomeStepViewModel(this), new ObsStepViewModel(this), new ScreensStepViewModel(this),
                new StudioStepViewModel(this), new CameraStepViewModel(this), new ReadyStepViewModel(this),
            ]
            : [new WelcomeStepViewModel(this), new ScreensStepViewModel(this), new CameraStepViewModel(this), new ReadyStepViewModel(this)];
        for (var i = 0; i < Steps.Count; i++) Steps[i].Number = i + 1;
        _current = Steps[0];
        _current.IsCurrent = true;

        BackCommand = new AsyncCommand(() => GoToAsync(Index - 1), OnError, () => Index > 0);
        NextCommand = new AsyncCommand(NextAsync, OnError);
        GoToCommand = new AsyncCommand(p => GoToAsync(((GuideStepViewModel)p!).Number - 1), OnError);
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public MainViewModel Main { get; }
    public StudioController Studio => Main.Studio;
    public IReadOnlyList<GuideStepViewModel> Steps { get; }

    public GuideStepViewModel Current
    {
        get => _current;
        private set
        {
            if (!Set(ref _current, value)) return;
            OnPropertyChanged(nameof(StepText));
            OnPropertyChanged(nameof(NextText));
        }
    }

    private int Index => Current.Number - 1;
    private bool IsLast => Index == Steps.Count - 1;
    public string StepText => $"Step {Current.Number} of {Steps.Count}";
    public string NextText => IsLast ? "Finish" : "Next";
    public string? ErrorText { get => _errorText; set { if (Set(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => ErrorText is not null;

    public ICommand BackCommand { get; }
    public ICommand NextCommand { get; }
    /// <summary>Jumps to a step from the list on the left (parameter: the step).</summary>
    public ICommand GoToCommand { get; }

    /// <summary>Finish was pressed.</summary>
    public event Action? CloseRequested;

    public async Task StartAsync()
    {
        foreach (var step in Steps) step.IsComplete = step.CheckComplete();
        await Current.EnterAsync();
        _timer.Start();
    }

    private async Task NextAsync()
    {
        if (IsLast)
        {
            CloseRequested?.Invoke();
            return;
        }
        await GoToAsync(Index + 1);
    }

    private async Task GoToAsync(int index)
    {
        if (index < 0 || index >= Steps.Count || index == Index) return;
        ErrorText = null;
        try
        {
            await Current.LeaveAsync();
        }
        finally
        {
            Current.IsCurrent = false;
            Current.IsVisited = true;
            Current = Steps[index];
            Current.IsCurrent = true;
        }
        await Current.EnterAsync();
    }

    private async Task TickAsync()
    {
        if (_ticking || _closed) return;
        _ticking = true;
        try
        {
            foreach (var step in Steps) step.IsComplete = step.CheckComplete();
            await Current.TickAsync();
        }
        catch (Exception ex) when (ex is ObsRequestException or ObsConnectionException or InvalidOperationException or IOException)
        {
            // OBS busy or just disconnected; the next tick tries again.
        }
        finally
        {
            _ticking = false;
        }
    }

    /// <summary>
    /// The window closed (Finish, or closed early): puts back what a step changed only for the moment (the camera
    /// scene) and remembers that the guide ran, so it no longer opens by itself.
    /// </summary>
    public async Task CloseAsync()
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        try
        {
            await Current.LeaveAsync();
        }
        catch (Exception ex)
        {
            Main.Log("Setup guide: " + ex.Message, LogLevel.Warning);
        }
        if (!Studio.Config.SetupCompleted)
        {
            Studio.Config.SetupCompleted = true;
            Studio.SaveConfig();
        }
        Main.Log("Setup guide closed. The ? button at the top opens it again.");
    }

    public void OnError(Exception ex) =>
        ErrorText = ex is ObsRequestException r ? $"OBS refused {r.RequestType}: {r.Comment ?? "code " + r.Code}" : ex.Message;

    internal static BitmapSource? ToBitmap(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        var image = new BitmapImage();
        using (var stream = new MemoryStream(bytes))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
        }
        image.Freeze();
        return image;
    }

    internal static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}

/// <summary>One page of the setup guide.</summary>
public abstract class GuideStepViewModel(SetupGuideViewModel guide, string title, string heading, string intro) : ObservableObject
{
    private bool _isCurrent;
    private bool _isVisited;
    private bool _isComplete;

    protected SetupGuideViewModel Guide { get; } = guide;
    protected MainViewModel Main => Guide.Main;
    protected StudioController Studio => Guide.Studio;

    public int Number { get; set; }
    /// <summary>Short name in the step list.</summary>
    public string Title { get; } = title;
    public string Heading { get; } = heading;
    public string Intro { get; } = intro;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    public bool IsVisited { get => _isVisited; set { if (Set(ref _isVisited, value)) IsComplete = CheckComplete(); } }
    /// <summary>What the step is for is in place (a tick in the step list); a skipped step keeps its number.</summary>
    public bool IsComplete { get => _isComplete; set => Set(ref _isComplete, value); }

    /// <summary>Whether the step's goal is reached now (OBS connected, a screen chosen…). Default: the step was seen.</summary>
    public virtual bool CheckComplete() => IsVisited;

    public virtual Task EnterAsync() => Task.CompletedTask;
    public virtual Task LeaveAsync() => Task.CompletedTask;
    /// <summary>Twice a second while the step is shown.</summary>
    public virtual Task TickAsync() => Task.CompletedTask;

    /// <summary>Runs an action started from a setting (a checkbox), showing a failure in the guide's footer.</summary>
    protected async void Run(Func<Task> action)
    {
        try
        {
            Guide.ErrorText = null;
            await action();
        }
        catch (Exception ex)
        {
            Guide.OnError(ex);
        }
    }
}

/// <summary>A line with a ✓, ! or ✕ in front. State: Ready, Warning, Error or Pending (colours of StateToBrush).</summary>
public sealed class CheckItemViewModel(string title) : ObservableObject
{
    private string _state = "Pending";
    private string _detail = "";

    public string Title { get; } = title;
    public string State { get => _state; set { if (Set(ref _state, value)) OnPropertyChanged(nameof(Glyph)); } }
    public string Detail { get => _detail; set => Set(ref _detail, value); }

    public string Glyph => State switch
    {
        "Ready" => "\uE73E",
        "Warning" => "\uE7BA",
        "Error" => "\uE711",
        _ => "\uE712",
    };

    public void Update(string state, string detail)
    {
        State = state;
        Detail = detail;
    }
}

/// <summary>A line of the welcome page: what one step does.</summary>
public sealed record GuideLine(string Icon, string Title, string Text);

/// <summary>A hotkey and what it does.</summary>
public sealed record HotkeyLine(string Keys, string What);

// ---------------------------------------------------------------------------------------------- 1 welcome

public sealed class WelcomeStepViewModel(SetupGuideViewModel guide) : GuideStepViewModel(guide, "Welcome",
    "Set up ShowBright on this computer",
    "Viewers see one clean picture: your slides, code or demo, your camera and your ink. Never your desktop, " +
    "notifications, OBS or other tabs. This guide fits ShowBright to this computer in about five minutes.")
{
    public IReadOnlyList<GuideLine> Plan { get; } = guide.Main.UsesObs
        ?
        [
            new("\uE7F4", "OBS", "ShowBright drives OBS Studio, which builds the picture viewers see."),
            new("\uE7F8", "Screens", "Choose the screen for the audience view, the window you share in Google Meet."),
            new("\uE90F", "Studio", "Builds the scenes in OBS, in their own profile and scene collection."),
            new("\uE714", "Camera", "Pick your camera, look at yourself, mirror it if you like."),
            new("\uE930", "Ready", "How to share the audience view, and the hotkeys."),
        ]
        :
        [
            new("\uE7F8", "Screens", "Choose the screen for the audience view, the window you share in Google Meet."),
            new("\uE714", "Camera", "Pick your camera, look at yourself, mirror it if you like."),
            new("\uE930", "Ready", "How to share the audience view, and the hotkeys."),
        ];

    public string SafetyText { get; } = guide.Main.UsesObs
        ? "Safe to run any time: nothing is deleted. OBS's settings are backed up before ShowBright changes them, your own OBS profiles and scene collections stay as they are, and every step can be skipped with Next."
        : "Safe to run any time: nothing is deleted, and every step can be skipped with Next. ShowBright builds the viewers' picture itself, so OBS is not needed (Settings can switch to OBS).";
}

// ---------------------------------------------------------------------------------------------- 2 OBS

public sealed class ObsStepViewModel : GuideStepViewModel
{
    private bool _showDownload;
    private bool _showStart;
    private bool _showWebSocketHelp;
    private bool _showConnect;

    public ObsStepViewModel(SetupGuideViewModel guide) : base(guide, "OBS", "Connect to OBS Studio",
        "OBS builds the picture viewers see. ShowBright controls it through OBS's WebSocket server: only on this " +
        "computer, and only with OBS's password, which ShowBright reads from OBS's own settings for your Windows account.")
    {
        DownloadObsCommand = new RelayCommand(() => SetupGuideViewModel.OpenUrl("https://obsproject.com/download"));
    }

    public CheckItemViewModel Installed { get; } = new("OBS Studio installed");
    public CheckItemViewModel Running { get; } = new("OBS running");
    public CheckItemViewModel WebSocket { get; } = new("WebSocket server on, with a password");
    public CheckItemViewModel Connection { get; } = new("ShowBright connected");

    public bool ShowDownload { get => _showDownload; private set => Set(ref _showDownload, value); }
    public bool ShowStart { get => _showStart; private set => Set(ref _showStart, value); }
    public bool ShowWebSocketHelp { get => _showWebSocketHelp; private set => Set(ref _showWebSocketHelp, value); }
    public bool ShowConnect { get => _showConnect; private set => Set(ref _showConnect, value); }

    public ICommand DownloadObsCommand { get; }
    public ICommand StartObsCommand => Main.StartObsCommand;
    public ICommand ConnectCommand => Main.ConnectCommand;

    public override bool CheckComplete() => Main.IsConnected;

    public override Task EnterAsync()
    {
        Refresh();
        return Task.CompletedTask;
    }

    public override Task TickAsync()
    {
        Refresh();
        return Task.CompletedTask;
    }

    private void Refresh()
    {
        var exe = ObsConfigFiles.FindObsExecutable();
        var running = ObsConfigFiles.IsObsRunning();
        var connected = Main.IsConnected;

        Installed.Update(exe is not null || running ? "Ready" : "Error",
            exe ?? (running ? "OBS is running." : "Not found. Download OBS Studio (free), install it, then come back here."));
        Running.Update(running ? "Ready" : exe is null ? "Pending" : "Error",
            running
                ? "OBS is open. Keep it open while you present; it can stay minimized."
                : "Start OBS. If OBS offers its Auto-Configuration Wizard the first time, you can cancel it: this guide sets up what is needed.");

        ObsWebSocketServerConfig? ws = null;
        try
        {
            ws = ObsConfigFiles.ReadWebSocketConfig();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // OBS is writing the file right now; read it again on the next tick.
        }
        var port = Studio.Config.Connection.Port;
        var (state, detail) = ws switch
        {
            null => connected
                ? ("Ready", "On, with a password.")
                : ("Pending", running ? "Turn it on in OBS (instructions below)." : "Checked once OBS has run."),
            { ServerEnabled: false } => ("Error", "Off. Turn it on in OBS (instructions below)."),
            { AuthRequired: false } => ("Warning",
                "On, but without a password: other programs on your network could control OBS. Tick “Enable Authentication” in OBS."),
            { Port: var p } when p != port => ("Warning",
                $"OBS listens on port {p}, ShowBright uses {port}. Set the same port in OBS or in ShowBright's Settings."),
            { } enabled => ("Ready", $"On, port {enabled.Port}, password protected."),
        };
        WebSocket.Update(state, detail);

        Connection.Update(connected ? "Ready" : running ? "Error" : "Pending",
            connected ? $"Connected: {Main.ConnectionText}." : running ? $"{Main.ConnectionText}. Retrying every few seconds." : "Connects by itself once OBS runs.");

        ShowDownload = exe is null && !running;
        ShowStart = exe is not null && !running;
        ShowWebSocketHelp = running && !connected && ws is not { ServerEnabled: true, AuthRequired: true };
        ShowConnect = running && !connected;
    }
}

// ---------------------------------------------------------------------------------------------- 3 screens

public sealed class MonitorOptionViewModel(int number, MonitorInfo monitor, bool fits, bool recommended) : ObservableObject
{
    private bool _isSelected;

    public MonitorInfo Monitor { get; } = monitor;
    public int Number { get; } = number;
    public string Name { get; } = monitor.Name;
    public string Size { get; } = $"{monitor.Bounds.Width} × {monitor.Bounds.Height}";
    public string Details { get; } =
        $"{monitor.Bounds.Width} × {monitor.Bounds.Height}, scaled to {monitor.ScalePercent}%{(monitor.IsPrimary ? ", main screen" : "")}";
    public bool Fits { get; } = fits;
    public bool IsRecommended { get; } = recommended;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    // Position and size in the little map of the screens.
    public double MapLeft { get; init; }
    public double MapTop { get; init; }
    public double MapWidth { get; init; }
    public double MapHeight { get; init; }
}

public sealed class ScreensStepViewModel : GuideStepViewModel
{
    private const double MapMaxWidth = 560, MapMaxHeight = 150, MapGap = 4;
    private MonitorOptionViewModel? _selected;
    private double _mapWidth;
    private double _mapHeight;
    private string _fitText = "";

    public ScreensStepViewModel(SetupGuideViewModel guide) : base(guide, "Screens", "Where should the audience view go?",
        "Viewers see one window, the audience view. You share it in Google Meet: Present now, A window. It has to be " +
        "1920 × 1080 on screen, so text reaches viewers 1:1. It may lie behind your slides and editor: Meet still sends it. " +
        "Your slides, editor and the pen can be on any screen.")
    {
        SelectCommand = new RelayCommand(p => Select(p as MonitorOptionViewModel));
        IdentifyCommand = new RelayCommand(() => ScreenIdentifier.Show(Monitors.Select(m => (m.Number, m.Monitor)).ToList()));
    }

    public ObservableCollection<MonitorOptionViewModel> Monitors { get; } = [];
    public double MapWidth { get => _mapWidth; private set => Set(ref _mapWidth, value); }
    public double MapHeight { get => _mapHeight; private set => Set(ref _mapHeight, value); }
    /// <summary>What happens with the chosen screen.</summary>
    public string FitText { get => _fitText; private set => Set(ref _fitText, value); }
    public bool HasSeveral => Monitors.Count > 1;

    public ICommand SelectCommand { get; }
    public ICommand IdentifyCommand { get; }

    public override bool CheckComplete() => Studio.OutputMonitor is not null;

    public override Task EnterAsync()
    {
        Load();
        return Task.CompletedTask;
    }

    private void Load()
    {
        var canvas = Studio.Config.Canvas;
        var all = DisplayMonitors.GetAll();
        Monitors.Clear();
        if (all.Count > 0)
        {
            int left = all.Min(m => m.Bounds.X), top = all.Min(m => m.Bounds.Y);
            int right = all.Max(m => m.Bounds.Right), bottom = all.Max(m => m.Bounds.Bottom);
            var scale = Math.Min(MapMaxWidth / (right - left), MapMaxHeight / (bottom - top));
            var recommended = DisplayMonitors.RecommendForOutput(all, canvas.Width, canvas.Height);
            for (var i = 0; i < all.Count; i++)
            {
                var m = all[i];
                Monitors.Add(new MonitorOptionViewModel(i + 1, m, m.Fits(canvas.Width, canvas.Height), all.Count > 1 && m == recommended)
                {
                    MapLeft = (m.Bounds.X - left) * scale,
                    MapTop = (m.Bounds.Y - top) * scale,
                    MapWidth = Math.Max(8, m.Bounds.Width * scale - MapGap),
                    MapHeight = Math.Max(8, m.Bounds.Height * scale - MapGap),
                });
            }
            MapWidth = (right - left) * scale;
            MapHeight = (bottom - top) * scale;

            var chosen = Studio.OutputMonitor?.Id ?? recommended?.Id;
            Select(Monitors.FirstOrDefault(o => o.Monitor.Id == chosen) ?? Monitors[0]);
        }
        OnPropertyChanged(nameof(HasSeveral));
    }

    private void Select(MonitorOptionViewModel? option)
    {
        if (option is null) return;
        foreach (var o in Monitors) o.IsSelected = ReferenceEquals(o, option);
        _selected = option;
        var canvas = Studio.Config.Canvas;
        FitText = option.Fits
            ? $"The audience view opens in the top-right corner of {option.Name} (screen {option.Number}), at {canvas.Width} × {canvas.Height}."
            : $"{option.Name} has less room than the {canvas.Width} × {canvas.Height} audience view needs, so the window " +
              "cannot be shown whole on it." + (HasSeveral ? " Choose a larger screen if you can." : " A larger or second screen is better.");
    }

    public override async Task LeaveAsync()
    {
        if (_selected is null) return;
        var monitor = _selected.Monitor;
        if (Studio.Config.OutputMonitor == monitor.Id) return;
        Studio.Config.OutputMonitor = monitor.Id;
        Studio.SaveConfig();
        Main.Log($"Audience view: {monitor.Name} (screen {_selected.Number}).");
        // A audience window that is open already moves now.
        await Main.PlaceOpenOutputAsync();
    }
}

// ---------------------------------------------------------------------------------------------- 4 studio

public sealed class StudioStepViewModel : GuideStepViewModel
{
    private bool _running;
    private bool _isReady;
    private string _stateText = "";

    public StudioStepViewModel(SetupGuideViewModel guide) : base(guide, "Studio", "Build the studio in OBS",
        "ShowBright creates its own OBS profile (1920 × 1080, 30 FPS) and scene collection with its scenes. " +
        "Your own OBS profiles and scenes are not changed, and OBS's settings are backed up first.")
    {
        SetupCommand = new AsyncCommand(SetupAsync, Guide.OnError, () => Main.IsConnected && !_running);
    }

    public ObservableCollection<string> Log { get; } = [];
    public bool IsReady { get => _isReady; private set => Set(ref _isReady, value); }
    public string StateText { get => _stateText; private set => Set(ref _stateText, value); }
    public string ButtonText => IsReady ? "Repair studio" : "Set up studio";
    public bool HasLog => Log.Count > 0;
    public ICommand SetupCommand { get; }

    public override bool CheckComplete() => Main.IsConnected && Studio.IsStudioCollectionActive;

    public override Task EnterAsync()
    {
        Refresh();
        return Task.CompletedTask;
    }

    public override Task TickAsync()
    {
        if (!_running) Refresh();
        return Task.CompletedTask;
    }

    private void Refresh()
    {
        var config = Studio.Config;
        IsReady = Main.IsConnected && Studio.IsStudioCollectionActive;
        OnPropertyChanged(nameof(ButtonText));
        StateText = !Main.IsConnected
            ? "Connect to OBS first (step 2). OBS has to be open to build the studio."
            : IsReady
                ? $"Your studio is ready: OBS uses the profile “{config.ProfileName}” and the scene collection “{config.SceneCollectionName}” " +
                  $"with {config.Scenes.Count} scenes. Run it again only to repair missing scenes or sources: nothing is duplicated."
                : $"OBS now uses the scene collection “{Studio.CurrentSceneCollection}”. Set up studio switches OBS to “{config.SceneCollectionName}”; " +
                  "you can switch back any time in OBS (Scene Collection menu). OBS must not be streaming or recording.";
    }

    private async Task SetupAsync()
    {
        _running = true;
        Log.Clear();
        OnPropertyChanged(nameof(HasLog));
        try
        {
            await Main.RunSetupAsync(new Progress<string>(line =>
            {
                Log.Add(line);
                OnPropertyChanged(nameof(HasLog));
            }));
            Log.Add("Done. Next: your camera.");
        }
        finally
        {
            _running = false;
            Refresh();
            CommandManager.InvalidateRequerySuggested();
        }
    }
}

// ---------------------------------------------------------------------------------------------- 5 camera

public sealed class CameraOptionViewModel(string name, string detail, bool isEnabled, bool isNone = false) : ObservableObject
{
    private bool _isSelected;
    public string Name { get; } = name;
    public string Detail { get; } = detail;
    public bool IsEnabled { get; } = isEnabled;
    public bool IsNone { get; } = isNone;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

public sealed class CameraStepViewModel : GuideStepViewModel
{
    private SourceDefinition? _camera;
    private string? _restoreScene;
    private string? _shownScene;
    private string? _cameraSwitchedOn;
    private ImageSource? _preview;
    private string _previewCaption = "";
    private string _statusText = "";
    private string _messageText = "";
    private bool _isAvailable;
    private bool _mirror;
    private bool _blur;
    private bool _blurAvailable;

    public CameraStepViewModel(SetupGuideViewModel guide) : base(guide, "Camera", "Choose your camera",
        "Pick the camera viewers should see. ShowBright chooses a sharp 16:9 picture mode for it and shows it in every " +
        "scene that has a camera. No camera? Choose “No camera”: everything else works without one.")
    {
        SelectCommand = new AsyncCommand(p => SelectAsync((CameraOptionViewModel)p!), Guide.OnError, p => p is CameraOptionViewModel { IsEnabled: true });
        SearchCommand = new AsyncCommand(LoadDevicesAsync, Guide.OnError, () => IsAvailable);
    }

    public ObservableCollection<CameraOptionViewModel> Options { get; } = [];
    public ImageSource? Preview { get => _preview; private set { if (Set(ref _preview, value)) OnPropertyChanged(nameof(HasPreview)); } }
    public bool HasPreview => Preview is not null;
    public string PreviewCaption { get => _previewCaption; private set => Set(ref _previewCaption, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    /// <summary>Why the step cannot be used yet (OBS not connected, studio not built).</summary>
    public string ListTitle => Main.UsesObs ? "CAMERAS OBS CAN USE" : "CAMERAS ON THIS COMPUTER";
    public string MessageText { get => _messageText; private set => Set(ref _messageText, value); }
    public bool IsAvailable { get => _isAvailable; private set => Set(ref _isAvailable, value); }
    public bool BlurAvailable { get => _blurAvailable; private set => Set(ref _blurAvailable, value); }

    public bool Mirror
    {
        get => _mirror;
        set
        {
            if (!Set(ref _mirror, value) || _camera is null) return;
            var id = _camera.Id;
            Run(() => Studio.SetSourceMirrorAsync(id, value));
        }
    }

    public bool Blur
    {
        get => _blur;
        set
        {
            if (!Set(ref _blur, value) || _camera is null) return;
            var id = _camera.Id;
            Run(async () => Main.Log(await Studio.SetBackgroundBlurAsync(id, value), LogLevel.Success));
        }
    }

    public ICommand SelectCommand { get; }
    public ICommand SearchCommand { get; }

    /// <summary>A camera was chosen (here or in Sources), or "No camera".</summary>
    public override bool CheckComplete() =>
        Studio.MainCamera is { } camera && (!camera.Enabled || !string.IsNullOrEmpty(camera.CameraDeviceHint));

    public override async Task EnterAsync()
    {
        Options.Clear();
        Preview = null;
        StatusText = "";
        _camera = Studio.MainCamera;
        IsAvailable = Main.IsStudioReady && _camera is not null;
        OnPropertyChanged(nameof(ListTitle));
        MessageText = IsAvailable ? ""
            : Main.UsesObs && !Main.IsConnected ? "Connect to OBS first (step 2)."
            : Main.UsesObs && !Studio.IsStudioCollectionActive ? "Build the studio first (step 4)."
            : _camera is null ? "This studio has no camera source. Add one in Sources."
            : "ShowBright is busy. Come back to this step in a moment.";
        if (!IsAvailable || _camera is null) return;

        _mirror = _camera.Mirror;
        _blur = _camera.BackgroundBlur;
        OnPropertyChanged(nameof(Mirror));
        OnPropertyChanged(nameof(Blur));
        BlurAvailable = await Studio.IsBackgroundBlurAvailableAsync();
        await LoadDevicesAsync();
        await ShowCameraSceneAsync();
    }

    private async Task LoadDevicesAsync()
    {
        if (_camera is null) return;
        var devices = await Studio.GetCameraDevicesAsync(_camera.Id);
        Options.Clear();
        foreach (var d in devices.OrderByDescending(d => d.Connected))
        {
            Options.Add(new CameraOptionViewModel(d.Name, d.Connected ? (d.Selected ? "Chosen" : "Connected") : "Not connected", d.Connected)
            {
                IsSelected = _camera.Enabled && d.Selected,
            });
        }
        Options.Add(new CameraOptionViewModel("No camera", "Scenes show no camera", isEnabled: true, isNone: true)
        {
            IsSelected = !_camera.Enabled,
        });
        if (!devices.Any(d => d.Connected))
            StatusText = "No camera found. Connect one (a USB camera shows up within a few seconds), then press Search again.";
    }

    /// <summary>
    /// A camera gives a picture only while a live scene shows it, so this step switches the live scene's camera corner
    /// on (or puts the scene that always shows the camera on air), and puts it all back when the step is left.
    /// </summary>
    private async Task ShowCameraSceneAsync()
    {
        if (_camera is not { Enabled: true }) return;
        var scene = Studio.SceneShowingLargest(_camera.Id);
        var corner = scene is null;
        scene ??= Studio.SceneWithCorner(_camera.Id);
        if (scene is null)
        {
            PreviewCaption = "No scene shows the camera, so there is no picture to look at here.";
            return;
        }
        if (Studio.CurrentProgramScene != scene.ObsName)
        {
            // Empty when nothing was live: then nothing is live again afterwards.
            _restoreScene ??= Studio.CurrentProgramScene ?? "";
            await Studio.PutOnAirAsync(scene);
        }
        _shownScene = scene.ObsName;
        if (corner && !scene.CameraOn)
        {
            await Studio.SetSceneCameraAsync(scene.Key, true);
            _cameraSwitchedOn = scene.Key;
            Main.RefreshSceneCameras();
        }
        // The built-in engine's picture is shown live; OBS's comes as a screenshot every half second.
        if (!Main.UsesObs) Preview = Main.Compositor.Preview;
        var shows = Main.UsesObs ? "OBS shows" : "Viewers see";
        PreviewCaption = _restoreScene is "" ? "This is your camera. It goes off again when you leave this step."
            : _restoreScene is null || _restoreScene == scene.ObsName
            ? _cameraSwitchedOn is null
                ? $"Live: {scene.DisplayName}."
                : $"{shows} the camera at the top right of {scene.DisplayName} while this step is open. It goes off again when you leave this step."
            : $"{shows} {scene.DisplayName} while this step is open, so the camera is on. {Studio.Config.FindScene(_restoreScene)?.DisplayName ?? _restoreScene} comes back when you leave this step.";
    }

    private async Task RestoreSceneAsync()
    {
        var restore = _restoreScene;
        var shown = _shownScene;
        _restoreScene = _shownScene = null;
        if (_cameraSwitchedOn is { } key)
        {
            _cameraSwitchedOn = null;
            if (Studio.IsReady && Studio.Config.FindScene(key) is { CameraOn: true }) await Studio.SetSceneCameraAsync(key, false);
            Main.RefreshSceneCameras();
        }
        if (restore is null || shown is null || restore == shown || !Studio.IsReady) return;
        // Only if the camera scene is still on air: a scene the user switched to meanwhile stays.
        if (Studio.CurrentProgramScene != shown) return;
        if (Studio.Config.FindScene(restore) is { } scene) await Studio.PutOnAirAsync(scene);
        else Studio.TakeOffAir();
    }

    private async Task SelectAsync(CameraOptionViewModel option)
    {
        if (_camera is null) return;
        if (option.IsNone)
        {
            if (_camera.Enabled) await Studio.SetSourceEnabledAsync(_camera.Id, false);
            await RestoreSceneAsync();
            Preview = null;
            PreviewCaption = "";
            StatusText = "No camera: scenes show no camera. Choose a camera here or in Sources any time.";
            Main.Log($"{_camera.ObsName}: off (no camera).");
        }
        else
        {
            if (!_camera.Enabled) await Studio.SetSourceEnabledAsync(_camera.Id, true);
            var report = await Studio.SetCameraDeviceAsync(_camera.Id, option.Name);
            Main.Log(report, LogLevel.Success);
            StatusText = report;
            await ShowCameraSceneAsync();
        }
        foreach (var o in Options) o.IsSelected = ReferenceEquals(o, option);
        _ = Main.SyncAsync(force: true);
    }

    public override async Task TickAsync()
    {
        if (!IsAvailable || _camera is not { Enabled: true }) return;
        if (Main.UsesObs) Preview = SetupGuideViewModel.ToBitmap(await Studio.GetSourcePreviewAsync(_camera.Id, 640)) ?? Preview;
        var status = Studio.LastStatuses.FirstOrDefault(s => s.SourceId == _camera.Id);
        if (status is not null) StatusText = status.Detail;
    }

    public override async Task LeaveAsync()
    {
        Preview = null;
        await RestoreSceneAsync();
    }
}

// ---------------------------------------------------------------------------------------------- 6 ready

public sealed class ReadyStepViewModel(SetupGuideViewModel guide) : GuideStepViewModel(guide, "Ready", "You are ready",
    guide.Main.UsesObs
        ? "Before you go live: start OBS and ShowBright, open the audience view, and share that window in Google Meet."
        : $"Before you go live: start ShowBright, click Open audience view, and in Google Meet share the window “{Views.StudentOutputWindow.WindowTitle}”.")
{
    /// <summary>The window to pick in Google Meet, by the title Meet lists it with.</summary>
    public string ShareInMeet { get; } =
        "Present now, A window, " + (guide.Main.UsesObs ? "Windowed Projector (Program)" : StudentOutputWindow.WindowTitle);

    public CheckItemViewModel ObsRow { get; } = new(guide.Main.UsesObs ? "OBS" : "Engine");
    public CheckItemViewModel StudioRow { get; } = new("Studio");
    public CheckItemViewModel ScreenRow { get; } = new("Audience view");
    public CheckItemViewModel CameraRow { get; } = new("Camera");
    public ObservableCollection<HotkeyLine> Hotkeys { get; } = [];
    public ICommand OpenProjectorCommand => Main.OpenProjectorCommand;

    public override Task EnterAsync()
    {
        var config = Studio.Config;
        Hotkeys.Clear();
        foreach (var scene in config.PanelScenes().Where(s => !string.IsNullOrWhiteSpace(s.Hotkey)))
            Hotkeys.Add(new HotkeyLine(scene.Hotkey, scene.DisplayName));
        if (!string.IsNullOrWhiteSpace(config.CameraHotkey)) Hotkeys.Add(new HotkeyLine(config.CameraHotkey, "Camera corner on or off"));
        if (!string.IsNullOrWhiteSpace(config.DrawHotkey)) Hotkeys.Add(new HotkeyLine(config.DrawHotkey, "Pen on or off (Esc: off)"));
        if (!string.IsNullOrWhiteSpace(config.ClearInkHotkey)) Hotkeys.Add(new HotkeyLine(config.ClearInkHotkey, "Clear the ink"));
        Refresh();
        return Task.CompletedTask;
    }

    public override Task TickAsync()
    {
        Refresh();
        return Task.CompletedTask;
    }

    private void Refresh()
    {
        var config = Studio.Config;
        if (!Main.UsesObs)
        {
            ObsRow.Update("Ready", "Built-in: ShowBright builds the audience view itself. OBS is not needed.");
            StudioRow.Update("Ready", config.PanelKeys().Count == 0
                ? "The panel is empty. Click Add a scene there and choose what you want to show."
                : "Your scenes are on the panel. A click there, or a hotkey below, shows one.");
        }
        else
        {
            ObsRow.Update(Main.IsConnected ? "Ready" : "Error", Main.IsConnected ? $"Connected: {Main.ConnectionText}." : "Not connected. See step 2.");
            StudioRow.Update(Main.IsConnected && Studio.IsStudioCollectionActive ? "Ready" : "Error",
                Main.IsConnected && Studio.IsStudioCollectionActive ? $"{config.Scenes.Count} scenes in “{config.SceneCollectionName}”." : "Not set up. See step 4.");
        }

        var monitor = Studio.OutputMonitor;
        ScreenRow.Update(monitor is null ? "Pending" : monitor.Fits(config.Canvas.Width, config.Canvas.Height) ? "Ready" : "Warning",
            monitor is null ? "Opens where the window was last; choose a screen in the Screens step." : $"{monitor.Name}, top-right corner.");

        var camera = Studio.MainCamera;
        var status = camera is null ? null : Studio.LastStatuses.FirstOrDefault(s => s.SourceId == camera.Id);
        CameraRow.Update(
            camera is null || !camera.Enabled ? "Pending" : status?.State is SourceState.Live ? "Ready" : "Warning",
            camera is null ? "None." : !camera.Enabled ? "No camera." : status?.Detail ?? camera.CameraDeviceHint ?? "Chosen in the camera step.");
    }
}
