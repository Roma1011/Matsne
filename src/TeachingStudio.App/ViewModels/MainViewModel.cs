using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// State and commands of the main control panel. Owns the engine (built-in, or the connection loop to OBS), the
/// source sync loop, the audience view, the program preview and the global hotkeys.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private const int MaxLogEntries = 250;

    private readonly StudioController _studio;
    private readonly StudioLog? _file;
    private readonly HotkeyService _hotkeys = new();
    /// <summary>Esc, Ctrl+Z and Ctrl+Y: taken only while the pen is on, so they never reach the app under the pen.</summary>
    private readonly HotkeyService _penHotkeys = new();
    private readonly InkOverlayWindow _inkLayer;
    /// <summary>The built-in engine's picture.</summary>
    private readonly StageCompositor _compositor;
    /// <summary>The built-in engine's audience view, while it is open.</summary>
    private StudentOutputWindow? _output;
    private bool _warnedMinimized;
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;
    private readonly DispatcherTimer _connectTimer;
    private readonly DispatcherTimer _syncTimer;
    private readonly DispatcherTimer _previewTimer;
    private readonly DispatcherTimer _thumbnailTimer;
    private readonly SceneThumbnails _thumbnails;
    private readonly List<string> _hotkeyProblems = [];
    /// <summary>Those that are in the log already: hotkeys are registered again with every change of the panel.</summary>
    private readonly HashSet<string> _toldProblems = [];

    private bool _connecting;
    private bool _syncing;
    private bool _previewing;
    private bool _busy;
    private string? _lastConnectError;
    private bool _hotkeysSuspended;

    private string _connectionState = "Disconnected";
    private string _connectionText = "Not connected";
    private string? _bannerTitle;
    private string? _bannerText;
    private string? _bannerAction;
    private ICommand? _bannerCommand;
    private ImageSource? _preview;
    private string _previewCaption = "Preview appears when OBS is connected";
    private string? _errorText;
    private string _busyText = "";
    private string _liveName = "";
    private string? _liveProblem;
    private LogEntry? _lastLog;
    private bool _panelVisible = true;

    /// <param name="studio">The studio.</param>
    /// <param name="file">The log on disk; none in tests.</param>
    public MainViewModel(StudioController studio, StudioLog? file = null)
    {
        _studio = studio;
        _file = file;
        StartBrowser = _studio.LaunchDemoBrowser;

        SwitchSceneCommand = new AsyncCommand(p => ShowOrAskAsync((string)p!), OnError, _ => CanControlScenes);
        ChooseSplitCommand = new RelayCommand(() => SplitChooseRequested?.Invoke(), () => CanControlScenes);
        SetupStudioCommand = new AsyncCommand(SetupStudioAsync, OnError, () => UsesObs && IsConnected && !_busy);
        OpenProjectorCommand = new AsyncCommand(OpenProjectorAsync, OnError, () => IsStudioReady);
        FitSourceCommand = new AsyncCommand(p => FitSourceAsync((string)p!), OnError, _ => IsStudioReady);
        BlurSourceCommand = new AsyncCommand(p => ToggleBlurAsync((string)p!), OnError, _ => IsStudioReady);
        ToggleSceneCameraCommand = new AsyncCommand(p => ToggleSceneCameraAsync((string)p!), OnError, _ => CanControlScenes);
        ToggleLiveCameraCommand = new AsyncCommand(ToggleLiveCameraAsync, OnError, () => CanControlScenes);
        ConnectCommand = new AsyncCommand(() => TryConnectAsync(userInitiated: true), OnError, () => UsesObs && !IsConnected);
        LaunchBrowserCommand = new RelayCommand(() => Run(() => Log(_studio.LaunchDemoBrowser(), LogLevel.Success)));
        StartObsCommand = new RelayCommand(StartObs);
        AddSceneCommand = new RelayCommand(() => AddSceneRequested?.Invoke(null), () => !_busy);
        BringBackCommand = new AsyncCommand(BringBackEarlierAsync, OnError);
        UndoRemoveCommand = new AsyncCommand(UndoRemoveAsync, OnError, () => _removed.Count > 0);
        _undoTimer.Tick += (_, _) => ForgetRemoved();
        OpenSourcesCommand = new RelayCommand(() => OpenSourcesRequested?.Invoke());
        OpenSettingsCommand = new RelayCommand(page => OpenSettingsRequested?.Invoke(page as string));
        ReadyCheckCommand = new RelayCommand(() => ReadyCheckRequested?.Invoke());
        CompactCommand = new RelayCommand(() => CompactRequested?.Invoke());
        SnapshotCommand = new AsyncCommand(TakeSnapshotAsync, OnError, () => !UsesObs && _compositor!.IsRunning);
        OpenSearchCommand = new RelayCommand(() => Search!.Open());
        ShowTabCommand = new RelayCommand(tab => ShowTabRequested?.Invoke((string)tab!));
        OpenSetupGuideCommand = new RelayCommand(() => OpenSetupGuideRequested?.Invoke());
        DismissErrorCommand = new RelayCommand(() => ErrorText = null);
        OpenBackupsCommand = new RelayCommand(() => OpenFolder(ObsConfigFiles.BackupRoot));

        _inkLayer = new InkOverlayWindow(_studio.Windows);
        _compositor = new StageCompositor(_studio, _inkLayer);
        Ink = new InkToolbarViewModel(_studio, _inkLayer, RegisterPenHotkeys);
        Ink.ShapeSelectionChanged += () => RegisterPenHotkeys(Ink.IsDrawing);
        Ink.TypingChanged += () => RegisterPenHotkeys(Ink.IsDrawing);
        Tools = new TeachingToolsViewModel(_studio, _compositor, _inkLayer, Ink, Log)
        {
            IsOwnHotkey = gesture => _hotkeys.IsRegistered(gesture) || _penHotkeys.IsRegistered(gesture),
        };
        Tools.CoverChanged += () =>
        {
            if (Tools.CoverName is not null) ForgetOpening();
            UpdateLiveScene();
        };
        Recording = new RecordingViewModel(this, PictureForVideoAsync);
        Recording.StateChanged += OnVideoChanged;
        Live = new LiveViewModel(this, PictureForVideoAsync);
        Live.StateChanged += OnVideoChanged;
        Lesson = new LessonViewModel(this, Journal);
        Cards = new CardsViewModel(this, _compositor, Journal);
        Corner = new CameraCornerViewModel(this);
        Search = new PaletteViewModel(new PaletteItems(this).All);
        _thumbnails = new SceneThumbnails(_studio);

        Share = new FreeShareViewModel(this, ShareTile());
        BuildSceneTiles();

        _connectTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _connectTimer.Tick += async (_, _) => await TryConnectAsync(userInitiated: false);
        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _syncTimer.Tick += async (_, _) => await SyncAsync();
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(250, _studio.Config.PreviewIntervalMs)) };
        _previewTimer.Tick += async (_, _) => await RefreshPreviewAsync();

        _thumbnailTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _thumbnailTimer.Tick += (_, _) => UpdateThumbnails();

        _studio.ConnectionChanged += (connected, text) => _dispatcher.BeginInvoke(() => OnConnectionChanged(connected, text));
        _studio.ProgramSceneChanged += _ => _dispatcher.BeginInvoke(UpdateLiveScene);
        _studio.StudioStateChanged += () => _dispatcher.BeginInvoke(UpdateStudioState);
        _studio.Notice += message => Log(message, LogLevel.Success);
    }

    // ------------------------------------------------------------------ bindable state

    public StudioController Studio => _studio;
    /// <summary>The scenes on the panel, in its order. Free share is a scene too, but not among them (<see cref="Share"/>).</summary>
    public ObservableCollection<SceneTileViewModel> Scenes { get; } = [];
    /// <summary>
    /// Everything the user put on the panel, in their order: <see cref="PanelTileViewModel"/>s, and an <see cref="AddTile"/>
    /// at the end. Empty in a new studio.
    /// </summary>
    public ObservableCollection<object> Tiles { get; } = [];
    public bool HasNoTiles => Tiles.Count == 0;
    public bool HasEarlierScenes => _studio.Config.Earlier is not null;
    private IEnumerable<SceneTileViewModel> AllTiles => Scenes.Append(Share.Tile);
    /// <summary>The Free share button: one window, picked from all that are open.</summary>
    public FreeShareViewModel Share { get; }
    public ObservableCollection<SourceStatusViewModel> Sources { get; } = [];
    public ObservableCollection<LogEntry> LogEntries { get; } = [];
    /// <summary>The Drawing card: ShowBright's own pen.</summary>
    public InkToolbarViewModel Ink { get; }
    /// <summary>The Teaching tools card: zoom, spotlight, whiteboard, break and the rest (built-in engine).</summary>
    public TeachingToolsViewModel Tools { get; }

    /// <summary>The Record button: the audience view to an MP4 file.</summary>
    public RecordingViewModel Recording { get; }
    public LiveViewModel Live { get; }

    /// <summary>What happened in the lesson: for the chapters of a recording and the summary page.</summary>
    public LessonJournal Journal { get; } = new();
    /// <summary>The Lesson tab.</summary>
    public LessonViewModel Lesson { get; }
    /// <summary>The On screen tab: timer, message, link and names over the picture.</summary>
    public CardsViewModel Cards { get; }
    /// <summary>Place, size and shape of the camera corner.</summary>
    public CameraCornerViewModel Corner { get; }
    /// <summary>The search over everything (Ctrl+K).</summary>
    public PaletteViewModel Search { get; }

    public bool IsConnected => _studio.IsConnected;
    /// <summary>OBS builds the viewers' picture (otherwise ShowBright's own engine does).</summary>
    public bool UsesObs => _studio.UsesObs;
    public bool IsStudioReady => _studio.IsReady && !_busy;
    /// <summary>The built-in engine's audience view is open.</summary>
    public bool IsStudentViewOpen => _output is { IsLoaded: true };
    /// <summary>The built-in engine's live picture, for tests.</summary>
    public StageCompositor Compositor => _compositor;

    /// <summary>What viewers see now, by its name: a scene, "Whiteboard", "Break".</summary>
    public string LiveName { get => _liveName; private set => Set(ref _liveName, value); }
    /// <summary>Why viewers do not see what they should, or null when all is well.</summary>
    public string? LiveProblem { get => _liveProblem; private set { if (Set(ref _liveProblem, value)) OnPropertyChanged(nameof(LiveHint)); } }
    /// <summary>One line under the large picture: the problem, or what is left to do before viewers see it.</summary>
    public string LiveHint => LiveProblem ?? (IsNothingLive
        ? HasNoTiles ? "Add what you want to show, on the right." : "Click a scene on the right to show it."
        : UsesObs || IsStudentViewOpen
        ? "Viewers see this picture and nothing else."
        : "Not shared yet. Open the audience view and share that window in Meet, or go live.");
    /// <summary>Viewers see an empty picture, because no scene was chosen yet.</summary>
    public bool IsNothingLive => !UsesObs && Tools.CoverName is null && _studio.LiveScene is null;
    /// <summary>The whiteboard is on, without a tile that would close it.</summary>
    public bool NeedsWhiteboardRow => Tools.IsWhiteboard && !IsOnPanel(LessonPlan.Whiteboard);
    /// <summary>The same for the break.</summary>
    public bool NeedsBreakButton => Tools.IsBreak && !IsOnPanel(LessonPlan.Break);
    private bool IsOnPanel(string key) => _studio.Config.PanelKeys().Contains(key);

    /// <summary>The live scene has a camera corner, and it is on.</summary>
    public bool LiveCameraOn => _studio.LiveScene is { HasCameraSwitch: true, CameraOn: true } && !Tools.IsBreak;
    public bool LiveHasCamera => _studio.LiveScene is { HasCameraSwitch: true };
    public string LiveCameraText => LiveCameraOn ? "Camera on" : "Camera off";

    /// <summary>The newest line of the log, for the line at the bottom of the window.</summary>
    public LogEntry? LastLog { get => _lastLog; private set => Set(ref _lastLog, value); }

    /// <summary>The log on disk; null in tests.</summary>
    public StudioLog? LogFile => _file;

    /// <summary>Hotkeys that do not work, and why.</summary>
    public IReadOnlyList<string> HotkeyProblems => _hotkeyProblems;

    /// <summary>The picture inside the audience view, in screen pixels.</summary>
    public (int Width, int Height) StudentViewSize =>
        _output is { IsLoaded: true } open && WindowGeometry.GetClientScreenRect(open.Handle) is { } r ? (r.Width, r.Height) : (0, 0);

    /// <summary>The panel is on the screen: its small pictures are kept up to date.</summary>
    public bool PanelVisible
    {
        get => _panelVisible;
        set
        {
            _panelVisible = value;
            RunThumbnails();
        }
    }

    public string OutputToolTip => UsesObs
        ? "Open the OBS program output as a 1920×1080 window, or bring the open one back to that size. Share this window in Google Meet (Present now → A window), never the entire screen."
        : "Open the audience view: a 1920×1080 window with exactly what viewers see. If it is open, this brings it back to that size. Share this window in Google Meet (Present now → A window), never the entire screen.";
    private bool CanControlScenes => IsStudioReady;

    /// <summary>The connection to OBS, shown only with the OBS engine.</summary>
    public string ConnectionState { get => _connectionState; private set => Set(ref _connectionState, value); }
    public string ConnectionText { get => _connectionText; private set => Set(ref _connectionText, value); }
    public string? BannerTitle { get => _bannerTitle; private set => Set(ref _bannerTitle, value); }
    public string? BannerText { get => _bannerText; private set => Set(ref _bannerText, value); }
    public string? BannerAction { get => _bannerAction; private set => Set(ref _bannerAction, value); }
    public ICommand? BannerCommand { get => _bannerCommand; private set => Set(ref _bannerCommand, value); }
    public bool HasBanner => BannerTitle is not null;
    public ImageSource? Preview { get => _preview; private set => Set(ref _preview, value); }
    public string PreviewCaption { get => _previewCaption; private set => Set(ref _previewCaption, value); }
    public string? ErrorText { get => _errorText; private set { if (Set(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => ErrorText is not null;
    public string BusyText { get => _busyText; private set { if (Set(ref _busyText, value)) OnPropertyChanged(nameof(IsBusy)); } }
    public bool IsBusy => _busy;

    public ICommand SwitchSceneCommand { get; }
    /// <summary>Clicking Split Screen opens the choice of what each half shows; its hotkey shows it as it is.</summary>
    public ICommand ChooseSplitCommand { get; }
    /// <summary>The choice of Split Screen's two halves should open.</summary>
    public event Action? SplitChooseRequested;
    public ICommand SetupStudioCommand { get; }
    public ICommand OpenProjectorCommand { get; }
    public ICommand FitSourceCommand { get; }
    public ICommand BlurSourceCommand { get; }
    /// <summary>Camera switch of one scene tile (parameter: scene key).</summary>
    public ICommand ToggleSceneCameraCommand { get; }
    /// <summary>Camera switch of whichever scene is live (global hotkey).</summary>
    public ICommand ToggleLiveCameraCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand LaunchBrowserCommand { get; }
    public ICommand StartObsCommand { get; }
    /// <summary>Opens the choice of what to put on the panel.</summary>
    public ICommand AddSceneCommand { get; }
    /// <summary>Puts the ready-made scenes of earlier versions back on the panel.</summary>
    public ICommand BringBackCommand { get; }
    /// <summary>Puts back what was removed last.</summary>
    public ICommand UndoRemoveCommand { get; }
    public ICommand OpenSourcesCommand { get; }
    /// <summary>Opens Settings (parameter: the page, or nothing).</summary>
    public ICommand OpenSettingsCommand { get; }
    public ICommand SettingsPageCommand(string page) => new RelayCommand(() => OpenSettingsRequested?.Invoke(page));
    /// <summary>Opens the check before a lesson.</summary>
    public ICommand ReadyCheckCommand { get; }
    /// <summary>Swaps the panel for the compact bar and back.</summary>
    public ICommand CompactCommand { get; }
    /// <summary>Saves the picture viewers see, and puts it on the clipboard.</summary>
    public ICommand SnapshotCommand { get; }
    public ICommand OpenSearchCommand { get; }
    /// <summary>Shows a tab of the right column (parameter: its name).</summary>
    public ICommand ShowTabCommand { get; }
    /// <summary>Opens the setup guide (OBS, screens, studio, camera).</summary>
    public ICommand OpenSetupGuideCommand { get; }
    public ICommand DismissErrorCommand { get; }
    public ICommand OpenBackupsCommand { get; }

    /// <summary>The window that adds a scene should open, or the one that changes this scene.</summary>
    public event Action<SceneDefinition?>? AddSceneRequested;
    public event Action? OpenSourcesRequested;
    public event Action<string?>? OpenSettingsRequested;
    public event Action? ReadyCheckRequested;
    public event Action? CompactRequested;
    public event Action<string>? ShowTabRequested;
    public event Action? OpenSetupGuideRequested;

    // ------------------------------------------------------------------ lifecycle

    public async Task StartAsync()
    {
        Log(UsesObs
            ? $"ShowBright {AppInfo.Version} started. Viewers only ever see OBS's program output."
            : $"ShowBright {AppInfo.Version} started. Viewers only ever see the audience view.");
        if (_studio.Config.Panel.SeenVersion != AppInfo.Version)
        {
            // The first start of this version. A new user has the setup guide open and needs no news.
            if (_studio.Config.SetupCompleted) Log("This version is new. Settings, About lists what has changed.", LogLevel.Success);
            _studio.Config.Panel.SeenVersion = AppInfo.Version;
            try { _studio.SaveConfig(); } catch (IOException) { /* said again next time */ }
        }
        _inkLayer.Show();
        RegisterHotkeys();
        await StartEngineAsync();
        _syncTimer.Start();
        await Recording.RescueAsync();
    }

    /// <summary>Starts what builds the viewers' picture: the built-in engine, or the connection to OBS.</summary>
    private async Task StartEngineAsync()
    {
        OnEngineChanged();
        if (UsesObs)
        {
            UpdateStudioState();
            ApplyPreviewSetting();
            if (_studio.Config.Connection.AutoConnect)
            {
                await TryConnectAsync(userInitiated: false);
                _connectTimer.Start();
            }
            return;
        }
        _studio.StartBuiltIn();
        _compositor.Start();
        Tools.Start();
        RunThumbnails();
        UpdateBuiltInStatus();
        UpdateStudioState();
        ApplyPreviewSetting();
        await SyncAsync(force: true);
    }

    /// <summary>Stops the engine that was running, before the other one starts.</summary>
    private async Task StopEngineAsync(bool wasObs)
    {
        if (wasObs)
        {
            _connectTimer.Stop();
            _previewTimer.Stop();
            if (IsConnected) await _studio.DisconnectAsync();
            return;
        }
        await Live.StopAsync();
        await Recording.StopAsync();
        CloseStudentView();
        Cards.HideAll();
        _thumbnailTimer.Stop();
        _thumbnails.Clear();
        foreach (var tile in AllTiles) tile.Picture = null;
        Tools.Stop();
        _compositor.Stop();
        _studio.StopBuiltIn();
    }

    public async ValueTask DisposeAsync()
    {
        ForgetOpening();
        await Live.StopAsync();
        // The file is complete only when it is closed properly.
        await Recording.StopAsync();
        _connectTimer.Stop();
        _syncTimer.Stop();
        _previewTimer.Stop();
        _thumbnailTimer.Stop();
        _undoTimer.Stop();
        Cards.HideAll();
        Tools.Stop();
        Tools.Dispose();
        KeepAwake.Set(false);
        _compositor.Stop();
        _hotkeys.Dispose();
        _penHotkeys.Dispose();
        await _studio.DisposeAsync();
    }

    /// <summary>
    /// Called after Settings were saved: re-reads intervals, hotkeys and connection target, and switches between the
    /// built-in engine and OBS (<paramref name="engineChanged"/>: the setting already holds the new engine).
    /// </summary>
    public async Task ApplySettingsAsync(bool connectionChanged, bool engineChanged = false)
    {
        _previewTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(250, _studio.Config.PreviewIntervalMs));
        RegisterHotkeys();
        if (engineChanged)
        {
            await StopEngineAsync(wasObs: !UsesObs);
            _lastConnectError = null;
            Log(UsesObs
                ? "Engine: OBS. ShowBright connects to OBS and switches its scenes; viewers see OBS's program output."
                : "Engine: built-in. ShowBright builds the audience view itself; OBS is not needed (it is left as it is).", LogLevel.Success);
            await StartEngineAsync();
        }
        else
        {
            ApplyPreviewSetting();
            if (UsesObs && connectionChanged)
            {
                if (IsConnected) await _studio.DisconnectAsync();
                _lastConnectError = null;
                await TryConnectAsync(userInitiated: true);
            }
        }
        if (UsesObs && _studio.Config.Connection.AutoConnect) _connectTimer.Start(); else _connectTimer.Stop();
        ConfigChanged();
        Cards.ShowAgain(); // the viewers' language may be another one
    }

    /// <summary>Everything the panel shows differently for the two engines.</summary>
    private void OnEngineChanged()
    {
        OnPropertyChanged(nameof(UsesObs));
        OnPropertyChanged(nameof(LiveHint));
        OnPropertyChanged(nameof(OutputToolTip));
        OnPropertyChanged(nameof(IsStudioReady));
        OnPropertyChanged(nameof(IsConnected));
        if (UsesObs)
        {
            ConnectionState = "Disconnected";
            ConnectionText = "Not connected";
        }
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>The built-in engine started, or its audience view was opened, changed or closed.</summary>
    private void UpdateBuiltInStatus()
    {
        if (UsesObs) return;
        OnPropertyChanged(nameof(IsStudentViewOpen));
        OnPropertyChanged(nameof(LiveHint));
        KeepScreenOn();
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// The screen neither turns off nor locks while viewers watch or a recording or a stream runs: Windows would stop drawing, and
    /// they would see a frozen picture.
    /// </summary>
    private void KeepScreenOn() => KeepAwake.Set(IsStudentViewOpen || Recording.IsRecording || Live.IsRunning);

    // ------------------------------------------------------------------ small pictures of the scenes

    private void RunThumbnails()
    {
        if (_panelVisible && !UsesObs && _compositor.IsRunning)
        {
            _thumbnailTimer.Start();
            UpdateThumbnails();
        }
        else
        {
            _thumbnailTimer.Stop();
        }
    }

    private void UpdateThumbnails()
    {
        _thumbnails.Update();
        foreach (var tile in AllTiles) tile.Picture = _thumbnails.Of(tile.Key);
    }

    /// <summary>Rebuilds everything derived from studio.json (after Sources or Settings edits).</summary>
    public void ConfigChanged()
    {
        BuildSceneTiles();
        RegisterHotkeys();
        UpdateStudioState();
        _ = SyncAsync();
    }

    // ------------------------------------------------------------------ hotkeys

    /// <summary>Stops global hotkeys while the user records a new one in Settings.</summary>
    public void SuspendHotkeys(bool suspend)
    {
        _hotkeysSuspended = suspend;
        RegisterHotkeys();
        RegisterPenHotkeys(Ink.IsDrawing);
    }

    private void RegisterHotkeys()
    {
        _hotkeys.UnregisterAll();
        _hotkeyProblems.Clear();
        foreach (var tile in AllTiles)
        {
            tile.Hotkey = tile.Scene.Hotkey;
            tile.HotkeyProblem = null;
            if (_hotkeysSuspended || string.IsNullOrWhiteSpace(tile.Scene.Hotkey)) continue;
            try
            {
                var gesture = HotkeyGesture.Parse(tile.Scene.Hotkey);
                var key = tile.Key;
                // Free share's hotkey opens the list of windows: there may be nothing to show yet.
                var problem = _hotkeys.Register(gesture, () => (key == StudioDefaults.ShareScene ? Share.ChooseCommand : SwitchSceneCommand).Execute(key));
                if (problem is not null)
                {
                    tile.HotkeyProblem = problem;
                    HotkeyFails($"Hotkey for {tile.DisplayName}: {problem}");
                }
            }
            catch (FormatException ex)
            {
                tile.HotkeyProblem = ex.Message;
                HotkeyFails(ex.Message);
            }
        }

        var cameraHotkey = _studio.Config.CameraHotkey ?? "";
        foreach (var tile in AllTiles) tile.CameraHotkey = cameraHotkey;
        RegisterGlobal(cameraHotkey, "Camera hotkey", () => ToggleLiveCameraCommand.Execute(null));

        Ink.DrawHotkey = RegisterGlobal(_studio.Config.DrawHotkey, "Pen hotkey", () => Ink.IsDrawing = !Ink.IsDrawing);
        Ink.ClearHotkey = RegisterGlobal(_studio.Config.ClearInkHotkey, "Clear-ink hotkey", Ink.Clear);

        // With OBS the teaching tools are not there, so their keys stay with the other apps.
        string Tool(string hotkey, string what, Action action) => UsesObs ? "" : RegisterGlobal(hotkey, what, action);
        Tools.ZoomHotkey = Tool(_studio.Config.ZoomHotkey, "Zoom hotkey", () => Tools.IsZoomed = !Tools.IsZoomed);
        Tools.SpotlightHotkey = Tool(_studio.Config.SpotlightHotkey, "Spotlight hotkey", () => Tools.Spotlight = !Tools.Spotlight);
        Tools.WhiteboardHotkey = Tool(_studio.Config.WhiteboardHotkey, "Whiteboard hotkey", () => Tools.IsWhiteboard = !Tools.IsWhiteboard);
        Tools.BreakHotkey = Tool(_studio.Config.BreakHotkey, "Break hotkey", () => Tools.IsBreak = !Tools.IsBreak);
        Recording.Hotkey = Tool(_studio.Config.RecordHotkey, "Record hotkey", () => Recording.ToggleCommand.Execute(null));
        Recording.RefreshToolTip();
        SnapshotHotkey = Tool(_studio.Config.SnapshotHotkey, "Snapshot hotkey", () => Press(SnapshotCommand));
        Cards.Hotkey = Tool(_studio.Config.TimerHotkey, "Timer hotkey", Cards.ToggleTimer);
        NextPartHotkey = RegisterGlobal(_studio.Config.NextPartHotkey, "Next part hotkey", () => Press(Lesson.IsRunning ? Lesson.NextCommand : Lesson.StartCommand));
        CompactHotkey = RegisterGlobal(_studio.Config.CompactHotkey, "Compact bar hotkey", () => CompactRequested?.Invoke());
        foreach (var name in new[] { nameof(SnapshotHotkey), nameof(NextPartHotkey), nameof(CompactHotkey), nameof(SnapshotToolTip), nameof(CompactToolTip) }) OnPropertyChanged(name);
        if (!_hotkeysSuspended) _toldProblems.IntersectWith(_hotkeyProblems); // one that comes back is told again

        static void Press(ICommand command)
        {
            if (command.CanExecute(null)) command.Execute(null);
        }
    }

    public string SnapshotHotkey { get; private set; } = "";
    public string NextPartHotkey { get; private set; } = "";
    public string CompactHotkey { get; private set; } = "";
    public string SnapshotToolTip => "Save a picture of what viewers see now and copy it. It is also in the session's summary page." + (SnapshotHotkey.Length == 0 ? "" : $" Hotkey: {SnapshotHotkey}.");
    public string CompactToolTip => "Swap the panel for a small bar that stays in front. Viewers never see it." + (CompactHotkey.Length == 0 ? "" : $" Hotkey: {CompactHotkey}.");

    private void HotkeyFails(string problem)
    {
        _hotkeyProblems.Add(problem);
        if (_toldProblems.Add(problem)) Log(problem, LogLevel.Warning);
    }

    /// <summary>Registers one global hotkey; returns it as shown to the user, or "" when it is unset or unavailable.</summary>
    private string RegisterGlobal(string? hotkey, string what, Action action)
    {
        if (_hotkeysSuspended || string.IsNullOrWhiteSpace(hotkey)) return "";
        try
        {
            var gesture = HotkeyGesture.Parse(hotkey);
            var problem = _hotkeys.Register(gesture, action);
            if (problem is null) return gesture.ToString();
            HotkeyFails($"{what}: {problem}");
        }
        catch (FormatException ex)
        {
            HotkeyFails(ex.Message);
        }
        return "";
    }

    /// <summary>
    /// While the pen is on: Esc lets go of a selected shape or turns the pen off, Ctrl+Z and Ctrl+Y undo and redo ink,
    /// and Delete removes the selected shape (taken only while a shape is selected, so it keeps reaching your editor
    /// otherwise). The pen never takes the keyboard focus, so without these the keys would reach the app under the pen
    /// (Esc would end PowerPoint's slide show). While text is typed on the screen, only Esc is taken (it finishes the
    /// text): the rest belongs to the text.
    /// </summary>
    private void RegisterPenHotkeys(bool penOn)
    {
        _penHotkeys.UnregisterAll();
        if (!penOn || _hotkeysSuspended) return;
        var keys = new List<(string, Action)> { ("Escape", Ink.Escape) };
        if (!Ink.IsTyping) keys.AddRange([("Ctrl+Z", Ink.Undo), ("Ctrl+Y", Ink.Redo)]);
        if (Ink.HasSelectedShape) keys.Add(("Delete", Ink.DeleteSelectedShape));
        foreach (var (gesture, action) in keys)
        {
            var problem = _penHotkeys.Register(HotkeyGesture.Parse(gesture), action);
            if (problem is not null) Log($"While the pen is on, {problem}", LogLevel.Warning);
        }
    }

    // ------------------------------------------------------------------ connection

    private async Task TryConnectAsync(bool userInitiated)
    {
        if (_connecting || IsConnected || !UsesObs) return;
        _connecting = true;
        // Background retries keep showing the last reason instead of flickering to "Connecting".
        if (userInitiated || _lastConnectError is null)
        {
            ConnectionState = "Connecting";
            ConnectionText = $"Connecting to OBS on {_studio.Config.Connection.Host}:{_studio.Config.Connection.Port}…";
        }
        try
        {
            await _studio.ConnectAsync();
            _lastConnectError = null;
        }
        catch (Exception ex)
        {
            var message = DescribeConnectFailure(ex);
            ConnectionState = "Disconnected";
            ConnectionText = message.Short;
            if (userInitiated || message.Long != _lastConnectError)
                Log(message.Long, LogLevel.Warning);
            _lastConnectError = message.Long;
            UpdateStudioState();
        }
        finally
        {
            _connecting = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private (string Short, string Long) DescribeConnectFailure(Exception ex)
    {
        if (Process.GetProcessesByName("obs64").Length == 0)
            return ("OBS is not running", "OBS is not running. Start OBS with the button above; ShowBright connects by itself.");

        var ws = ObsConfigFiles.ReadWebSocketConfig();
        if (ws is { ServerEnabled: false })
            return ("OBS WebSocket server is off", "OBS WebSocket server is disabled. See the instructions at the top of the window.");
        if (ws is not null && ws.Port != _studio.Config.Connection.Port)
            return ("Port mismatch", $"OBS listens on port {ws.Port} but ShowBright uses {_studio.Config.Connection.Port}. Change the port in Settings.");

        return ("Not connected", "Could not connect to OBS: " + ex.Message);
    }

    private void OnConnectionChanged(bool connected, string text)
    {
        if (!UsesObs)
        {
            // OBS was left when switching to the built-in engine; the panel shows no connection then.
            if (!connected) Log($"OBS connection closed ({text}).");
            return;
        }
        ConnectionState = connected ? "Connected" : "Disconnected";
        ConnectionText = connected ? text : "Disconnected: " + text;
        Log(connected ? $"Connected to {text}." : $"OBS connection closed ({text}).", connected ? LogLevel.Success : LogLevel.Warning);
        if (!connected)
        {
            Preview = null;
            PreviewCaption = "Preview appears when OBS is connected";
        }
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsStudioReady));
        UpdateStudioState();
        UpdateLiveScene();
        CommandManager.InvalidateRequerySuggested();
        _ = SyncAsync();
    }

    // ------------------------------------------------------------------ studio state

    private void UpdateStudioState()
    {
        OnPropertyChanged(nameof(IsStudioReady));
        if (!UsesObs)
        {
            SetBanner(null, null, null, null);
        }
        else if (!IsConnected)
        {
            var ws = ObsConfigFiles.ReadWebSocketConfig();
            if (Process.GetProcessesByName("obs64").Length == 0)
            {
                SetBanner("OBS is not running",
                    "Start OBS Studio. ShowBright connects to it automatically and keeps reconnecting if OBS restarts.",
                    "Start OBS", StartObsCommand);
            }
            else if (ws is { ServerEnabled: false })
            {
                SetBanner("Turn on the OBS WebSocket server (one time)",
                    "In OBS open Tools, WebSocket Server Settings. Tick “Enable WebSocket server”, keep “Enable Authentication” ticked, " +
                    "leave the port at 4455 and click OK. ShowBright reads the password from OBS's own settings for your Windows account: " +
                    "nothing is typed or stored in plain text. If Windows Firewall asks, choose Cancel or private networks only: " +
                    "the connection is local (127.0.0.1) and works without a firewall rule.",
                    "Retry now", ConnectCommand);
            }
            else if (!_studio.Config.Connection.AutoConnect)
            {
                SetBanner("Not connected to OBS", "“Connect automatically” is off in Settings.", "Connect", ConnectCommand);
            }
            else
            {
                SetBanner(null, null, null, null);
            }
        }
        else if (!_studio.IsStudioCollectionActive)
        {
            SetBanner("Set up the studio in OBS",
                $"OBS is using the scene collection “{_studio.CurrentSceneCollection}”. Set up studio creates a separate “{_studio.Config.ProfileName}” " +
                "profile (1920×1080, 30 FPS, Lanczos) and scene collection with all the scenes. Your existing profile and scenes are not changed, " +
                "and OBS's configuration is backed up first.",
                "Set up studio", SetupStudioCommand);
        }
        else
        {
            SetBanner(null, null, null, null);
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private void SetBanner(string? title, string? text, string? action, ICommand? command)
    {
        BannerTitle = title;
        BannerText = text;
        BannerAction = action;
        BannerCommand = command;
        OnPropertyChanged(nameof(HasBanner));
    }

    private void UpdateLiveScene()
    {
        // While the whiteboard or the break screen covers it, no scene is live for the viewers.
        var live = Tools.CoverName is null && _studio.IsReady ? _studio.CurrentProgramScene : "";
        foreach (var tile in AllTiles) tile.IsLive = !string.IsNullOrEmpty(live) && tile.ObsName == live;
        Share.Refresh();
        if (!UsesObs && _studio.Config.PreviewEnabled) PreviewCaption = "Viewers see an empty picture";
        foreach (var name in new[] { nameof(IsNothingLive), nameof(LiveHint), nameof(NeedsWhiteboardRow), nameof(NeedsBreakButton) }) OnPropertyChanged(name);
        foreach (var tile in Tiles.OfType<PanelTileViewModel>()) tile.Refresh();
        LiveName = Tools.CoverName ?? AllTiles.FirstOrDefault(t => t.IsLive)?.DisplayName ?? "Nothing is live";
        if (Tools.CoverName is not null || AllTiles.Any(t => t.IsLive)) Journal.Add(JournalKind.Scene, LiveName, DateTime.Now);
        LiveProblem = FindLiveProblem();
        RefreshLiveCamera();
    }

    private void RefreshLiveCamera()
    {
        foreach (var name in new[] { nameof(LiveCameraOn), nameof(LiveHasCamera), nameof(LiveCameraText) }) OnPropertyChanged(name);
        Corner.Refresh();
    }

    /// <summary>Viewers see less than the scene should show: a window that is not open, or is minimized.</summary>
    private string? FindLiveProblem()
    {
        if (UsesObs && !IsConnected) return "ShowBright is not connected to OBS.";
        if (Tools.CoverName is not null || _studio.LiveScene is not { } scene) return null;
        var windows = _studio.Config.ItemsOf(scene).Where(scene.IsItemVisible)
            .Select(i => (Source: _studio.Config.FindSource(i.SourceId), Status: _studio.LastStatuses.FirstOrDefault(s => s.SourceId == i.SourceId)))
            .Where(x => x is { Source: { Enabled: true, Kind: SourceKind.Window } s, Status: not null } && s.Adapter != SourceAdapter.ScreenOverlay)
            .ToList();
        var missing = windows.Where(x => x.Status!.State is SourceState.Missing or SourceState.Unassigned).ToList();
        if (missing.Count > 0)
            return missing.Count == windows.Count
                ? $"Viewers see an empty picture. {missing[0].Status!.Detail}"
                : $"{missing[0].Source!.DisplayName} is missing in the picture. {missing[0].Status!.Detail}";
        return windows.FirstOrDefault(x => x.Status!.State == SourceState.Warning).Status is { } warning
            ? warning.Window is { IsMinimized: true } ? $"{warning.Name} is minimized: viewers see its last picture. Restore it." : warning.Detail
            : null;
    }

    private void BuildSceneTiles()
    {
        var config = _studio.Config;
        Scenes.Clear();
        foreach (var scene in config.PanelScenes()) Scenes.Add(Tile(scene));
        Share.Tile = ShareTile();
        Tiles.Clear();
        foreach (var key in config.PanelKeys())
        {
            object? content = key switch
            {
                StudioDefaults.ShareScene => Share,
                // With OBS there is no whiteboard and no break; their places are kept for the built-in engine.
                LessonPlan.Whiteboard => UsesObs ? null : new WhiteboardTile(Tools),
                LessonPlan.Break => UsesObs ? null : new BreakTile(Tools),
                _ => Scenes.FirstOrDefault(s => s.Key == key),
            };
            if (content is not null) Tiles.Add(new PanelTileViewModel(this, key, content));
        }
        foreach (var same in Tiles.OfType<PanelTileViewModel>().GroupBy(t => t.Icon).Where(g => g.Count() > 1))
            foreach (var tile in same) tile.NeedsName = true;
        if (Tiles.Count > 0) Tiles.Add(new AddTile(AddSceneCommand));
        ShowOpening();
        OnPropertyChanged(nameof(HasNoTiles));
        OnPropertyChanged(nameof(HasEarlierScenes));
        if (_panelVisible && !UsesObs) foreach (var tile in AllTiles) tile.Picture = _thumbnails.Of(tile.Key);
        UpdateLiveScene();
    }

    private SceneTileViewModel Tile(SceneDefinition scene) =>
        new(scene, scene.Key == StudioDefaults.SplitScene && !_studio.UsesObs ? ChooseSplitCommand : SwitchSceneCommand, ToggleSceneCameraCommand)
        {
            CameraHotkey = _studio.Config.CameraHotkey ?? "",
            ProgramIcon = scene.Type == SceneType.Window && _studio.PartsOf(scene) is [var only] && _studio.Config.FindSource(only)?.Program is { } program
                ? WindowPictures.IconOf(program.Path)
                : null,
        };

    private SceneTileViewModel ShareTile() =>
        Tile(_studio.Config.FindScene(StudioDefaults.ShareScene) ?? new SceneDefinition { Key = StudioDefaults.ShareScene });

    // ------------------------------------------------------------------ actions

    /// <summary>
    /// A tile was clicked, or its hotkey pressed. When the window it shows is not open, viewers keep what they see, and
    /// the user is asked for another one: an empty picture helps nobody. The clean browser, and programs given by their
    /// file, are started instead.
    /// </summary>
    private async Task ShowOrAskAsync(string key)
    {
        var scene = _studio.Config.FindScene(key);
        if (scene is not null && _studio.ProgramsToOpen(scene) is { Count: > 0 } closed)
        {
            // Not waited for: until the program is there, everything else goes on working.
            _ = OpenAndShowAsync(scene, closed, ask: true);
            return;
        }
        if (scene is not null && _studio.LacksItsWindow(scene))
        {
            Log($"{scene.DisplayName} has no window to show. Open the program or choose another window.", LogLevel.Warning);
            AddSceneRequested?.Invoke(scene);
            return;
        }
        await ShowNowAsync(key, scene);
    }

    /// <summary>The scene goes on air. A minimized window comes back, and the clean browser starts by itself.</summary>
    private async Task ShowNowAsync(string key, SceneDefinition? scene)
    {
        if (scene?.Type is not null)
            foreach (var window in _studio.PartsOf(scene).Select(_studio.WindowNow).OfType<WindowInfo>().Where(w => w.IsMinimized)) RestoreWindow(window.Handle);
        await SwitchSceneAsync(key);
        if (scene?.Type is SceneType.Browser or SceneType.Split && _studio.PartsOf(scene).Contains(StudioDefaults.Browser) &&
            _studio.LastStatuses.Any(s => s is { SourceId: StudioDefaults.Browser, State: SourceState.Missing }))
            Log(StartBrowser(), LogLevel.Success);
    }

    // ------------------------------------------------------------------ programs that are not open

    private (string Key, CancellationTokenSource Wish)? _opening;

    /// <summary>What the page for a change has to say first, while it is asked for because a program could not be shown.</summary>
    internal string? WhyAsked { get; private set; }

    /// <summary>
    /// Opens the programs of a scene and then shows it. Viewers keep what they see until the windows are there, and when
    /// the user chooses something else meanwhile, that stays.
    /// </summary>
    /// <param name="scene">The scene.</param>
    /// <param name="closed">Its sources whose programs are not open.</param>
    /// <param name="ask">The user clicked it: when no window comes, they are asked to choose one.</param>
    /// <returns>Null when viewers see it, otherwise why not.</returns>
    private async Task<string?> OpenAndShowAsync(SceneDefinition scene, IReadOnlyList<string> closed, bool ask)
    {
        const string Changed = "Something else was chosen meanwhile.";
        if (_opening?.Key == scene.Key) return $"{scene.DisplayName} is being opened already."; // an impatient second click
        if (ask)
        {
            foreach (var id in closed) _studio.TrustProgram(id);
        }
        else if (closed.Select(_studio.Config.FindSource).FirstOrDefault(s => s?.Program?.NeedsClick == true)?.Program is { } unknown)
        {
            var wait = $"{unknown.Name} is not open. An assistant gave its path ({unknown.Path}), so it is started for the first time only when the user clicks {scene.DisplayName}.";
            Log(wait, LogLevel.Warning);
            return wait;
        }
        ForgetOpening();
        var wish = new CancellationTokenSource();
        _opening = (scene.Key, wish);
        ShowOpening();
        try
        {
            foreach (var id in closed)
            {
                var name = _studio.Config.FindSource(id)?.Program?.Name ?? scene.DisplayName;
                Log($"Opening {name}. {scene.DisplayName} goes live when its window is there.");
                if (await _studio.OpenProgramAsync(id, wish.Token)) continue;
                if (wish.IsCancellationRequested) return Changed;
                Forget();
                var why = $"ShowBright found no window that surely belongs to {name}. If it is open, choose its window here.";
                Log(why, LogLevel.Warning);
                if (ask) AskAgain(why);
                return why;
            }
            // The scene can be gone from the panel by now, or changed.
            if (wish.IsCancellationRequested || _studio.Config.FindScene(scene.Key) != scene || !CanControlScenes) return Changed;
            Forget();
            await SwitchSceneAsync(scene.Key);
            return null;
        }
        catch (OperationCanceledException)
        {
            Log($"{scene.DisplayName} is not shown: something else was chosen.");
            return Changed;
        }
        catch (Exception e)
        {
            Forget();
            OnError(e);
            // Its file was moved or removed: here another one can be given.
            if (ask && closed.Any(id => _studio.Config.FindSource(id)?.Program is { } p && !File.Exists(p.Path))) AskAgain(e.Message);
            return e.Message;
        }
        finally
        {
            Forget();
            wish.Dispose();
        }

        void Forget()
        {
            if (_opening?.Wish == wish) _opening = null;
            ShowOpening();
        }

        void AskAgain(string why)
        {
            WhyAsked = why;
            AddSceneRequested?.Invoke(scene);
            WhyAsked = null;
        }
    }

    /// <summary>Something else was chosen: a program that is still opening is not shown when it is ready.</summary>
    private void ForgetOpening()
    {
        if (_opening is not { } opening) return;
        _opening = null;
        opening.Wish.Cancel();
        ShowOpening();
    }

    private void ShowOpening()
    {
        foreach (var tile in Scenes) tile.IsOpening = tile.Key == _opening?.Key;
    }

    /// <summary>Brings a minimized window back, and starts the clean browser (tests leave the screen alone).</summary>
    internal Action<IntPtr> RestoreWindow { get; set; } = handle => WindowGeometry.StartRestoring(handle);
    internal Func<string> StartBrowser { get; set; }

    // ------------------------------------------------------------------ filling the panel

    /// <summary>One, or all that an assistant took off in a row.</summary>
    private readonly List<RemovedTile> _removed = [];
    /// <summary>Long enough to notice that it was the wrong one.</summary>
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(20) };

    /// <summary>What was removed a moment ago and can be put back; null when there is nothing.</summary>
    public string? RemovedText => _removed.Count == 0 ? null
        : (_removed.Count == 1 ? $"{_removed[0].Name} is off the panel." : $"{_removed.Count} tiles are off the panel.") + (_removed.Any(r => r.WasLive) ? " Nothing is live now." : "");

    /// <summary>Puts a new scene at the end of the panel. Viewers go on seeing what they see.</summary>
    internal async Task<SceneDefinition> AddSceneAsync(SceneType type, string name, IReadOnlyList<ScenePart> parts, string? picture = null, string? hotkey = null)
    {
        if (!IsAssistant) ForgetRemoved();
        var scene = await _studio.AddSceneAsync(type, name, parts, picture, hotkey);
        ErrorText = null;
        PanelChanged();
        Log(type switch
        {
            SceneType.Slides => $"{scene.DisplayName} is on the panel. Start the slide show in PowerPoint, then click it.",
            SceneType.Browser => $"{scene.DisplayName} is on the panel. A click starts it and shows it.",
            _ when parts.Any(p => p.Program is not null) => $"{scene.DisplayName} is on the panel. A click shows it, and opens the program when it is not open.",
            _ => $"{scene.DisplayName} is on the panel. Click it to show it.",
        }, LogLevel.Success);
        return scene;
    }

    /// <summary>Puts Free share, the whiteboard or the break on the panel.</summary>
    internal void AddTile(string key, string name)
    {
        if (!IsAssistant) ForgetRemoved();
        _studio.AddTile(key);
        PanelChanged();
        Log($"{name} is on the panel. Click it to show it.", LogLevel.Success);
    }

    /// <param name="scene">The scene to change.</param>
    /// <param name="name">Its name on the panel.</param>
    /// <param name="hotkey">Its hotkey, or "".</param>
    /// <param name="parts">What it shows from now on; null when that stays.</param>
    /// <param name="picture">Another picture, for a picture scene.</param>
    internal async Task ChangeSceneAsync(SceneDefinition scene, string name, string hotkey, IReadOnlyList<ScenePart>? parts, string? picture)
    {
        if (_opening?.Key == scene.Key) ForgetOpening();
        // First what can fail, so that nothing is half changed.
        _studio.SetSceneHotkey(scene.Key, hotkey);
        if (parts is not null || picture is not null) await _studio.ChangeSceneAsync(scene.Key, parts ?? [], picture);
        _studio.RenameScene(scene.Key, name);
        ErrorText = null;
        PanelChanged();
        Log($"{scene.DisplayName} is changed.", LogLevel.Success);
    }

    /// <summary>The window to arrange a scene is wanted; with true, to show where alerts are.</summary>
    public event Action<SceneDefinition, bool>? ArrangeRequested;

    internal void ArrangeTile(string key)
    {
        if (!UsesObs && _studio.Config.FindScene(key) is { } scene) ArrangeRequested?.Invoke(scene, false);
    }

    /// <summary>Shows where alerts are in the picture, over the live scene or the first one.</summary>
    internal void ArrangeAlerts()
    {
        if ((_studio.LiveScene ?? _studio.Config.PanelScenes().FirstOrDefault()) is { } scene) ArrangeRequested?.Invoke(scene, true);
    }

    /// <summary>A stage of its own for a scene, for windows that show one before viewers see it.</summary>
    internal StageCompositor StageOf(string sceneKey) => new(_studio, _inkLayer, () => _studio.Config.FindScene(sceneKey));

    internal void EditTile(string key)
    {
        if (_studio.Config.FindScene(key) is { } scene) AddSceneRequested?.Invoke(scene);
    }

    internal bool CanMoveTile(string key, int by) => PlaceOf(key) is >= 0 and var at && at + by >= 0 && at + by < Tiles.OfType<PanelTileViewModel>().Count();

    internal void MoveTile(string key, int by)
    {
        if (!CanMoveTile(key, by)) return;
        Tiles.Move(PlaceOf(key), PlaceOf(key) + by);
        KeepOrder();
    }

    /// <summary>While a tile is dragged, the others make room; it is saved when the mouse lets go (<see cref="KeepOrder"/>).</summary>
    internal void DragTile(string key, string over)
    {
        var (from, to) = (PlaceOf(key), PlaceOf(over));
        if (from >= 0 && to >= 0 && from != to) Tiles.Move(from, to);
    }

    /// <summary>The tiles stay in the order they are in on the panel now.</summary>
    internal void KeepOrder()
    {
        _studio.SetTileOrder([.. Tiles.OfType<PanelTileViewModel>().Select(t => t.Key)]);
        PanelChanged();
    }

    /// <summary>The drag was given up: the order is the one before.</summary>
    internal void ForgetOrder() => BuildSceneTiles();

    private int PlaceOf(string key)
    {
        for (var i = 0; i < Tiles.Count; i++)
            if (Tiles[i] is PanelTileViewModel tile && tile.Key == key) return i;
        return -1;
    }

    internal async Task RemoveTileAsync(string key)
    {
        // An assistant takes off several at once; all of them can come back.
        if (!IsAssistant) ForgetRemoved();
        if (_opening?.Key == key) ForgetOpening();
        if (await _studio.RemoveTileAsync(key) is not { } removed) return;
        _removed.Add(removed);
        _undoTimer.Stop();
        _undoTimer.Start();
        PanelChanged();
        OnPropertyChanged(nameof(RemovedText));
        Log($"{removed.Name} is off the panel.{(removed.WasLive ? " Nothing is live now." : "")}");
    }

    private async Task UndoRemoveAsync()
    {
        var all = _removed.ToList();
        ForgetRemoved();
        // The last one first: each finds the panel as it was when it was taken off.
        foreach (var removed in Enumerable.Reverse(all))
        {
            await _studio.RestoreTileAsync(removed);
            PanelChanged();
            Log($"{removed.Name} is back on the panel.", LogLevel.Success);
        }
    }

    private void ForgetRemoved()
    {
        _undoTimer.Stop();
        if (_removed.Count == 0) return;
        _removed.Clear();
        OnPropertyChanged(nameof(RemovedText));
    }

    internal async Task BringBackEarlierAsync()
    {
        ForgetRemoved();
        await _studio.BringBackEarlierAsync();
        PanelChanged();
        Log("The scenes from before are back on the panel.", LogLevel.Success);
    }

    /// <summary>Another scene, name, order or hotkey: the tiles and the hotkeys follow.</summary>
    private void PanelChanged()
    {
        BuildSceneTiles();
        RegisterHotkeys();
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task SwitchSceneAsync(string key)
    {
        ForgetOpening();
        var scene = _studio.Config.FindScene(key);
        var before = _studio.LiveScene;
        await _studio.SwitchSceneAsync(key);
        // Choosing a scene shows it, also from the whiteboard or the break (after the switch: no glimpse of the old one).
        Tools.ShowScene(changed: before?.Key != _studio.LiveScene?.Key);
        if (scene is not null) Log($"Live: {scene.DisplayName}");
    }

    /// <summary>What a part of the lesson plan puts on air: a scene, the whiteboard, or a break of its length.</summary>
    internal async Task ShowPlannedAsync(string show, int minutes)
    {
        if (show is LessonPlan.Whiteboard or LessonPlan.Break && UsesObs)
        {
            Log("The whiteboard and the break need the built-in engine; the scene stays.", LogLevel.Warning);
            return;
        }
        switch (show)
        {
            case LessonPlan.Whiteboard:
                if (Tools.IsBreak) Tools.IsBreak = false;
                Tools.IsWhiteboard = true;
                break;
            case LessonPlan.Break:
                Tools.StartBreak(minutes);
                break;
            default:
                if (_studio.Config.FindScene(show) is null) Log("The scene planned for this part is no longer there; the live one stays.", LogLevel.Warning);
                else if (!CanControlScenes) break;
                else if (_studio.Config.FindScene(show) is { } scene && _studio.ProgramsToOpen(scene) is { Count: > 0 } closed) _ = OpenAndShowAsync(scene, closed, ask: false);
                else await SwitchSceneAsync(show);
                break;
        }
    }

    /// <summary>
    /// Saves the viewers' picture as a PNG file and copies it, so it can be pasted into a chat at once. It holds
    /// exactly what viewers see: nothing of the desktop.
    /// </summary>
    public async Task TakeSnapshotAsync()
    {
        var picture = _compositor.Snapshot();
        var now = DateTime.Now;
        var name = Lesson is { IsRunning: true, Run.Plan.Name: { Length: > 0 } plan } ? plan : "Snapshot";
        var path = OutputFiles.New(_studio.Config.Recording.FolderOrDefault, $"{name} {now:yyyy-MM-dd HH-mm-ss}", ".png", Log);
        await Task.Run(() =>
        {
            using var file = File.Create(path);
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(file);
        });
        Journal.Add(JournalKind.Snapshot, LiveName, now, path);
        var copied = true;
        try { CopyPicture(picture); }
        catch (System.Runtime.InteropServices.ExternalException) { copied = false; } // another program holds the clipboard
        Log($"Snapshot saved{(copied ? " and copied" : "")}: {path}", LogLevel.Success);
    }

    /// <summary>The window the pen draws on, for tests.</summary>
    internal InkOverlayWindow InkLayer => _inkLayer;

    /// <summary>Puts a snapshot on the clipboard (tests leave the teacher's clipboard alone).</summary>
    public Action<BitmapSource> CopyPicture { get; set; } = Clipboard.SetImage;

    internal Task ShowSceneAsync(string key) => SwitchSceneAsync(key);

    /// <summary>Brings the shared window to the front on the teacher's screen (tests leave the screen alone).</summary>
    public Action<IntPtr> BringToFront { get; set; } = WindowGeometry.BringToFront;

    /// <summary>
    /// Free share: viewers see this one window and nothing else. It also comes to the front on the teacher's screen,
    /// ready to be used.
    /// </summary>
    public async Task ShareWindowAsync(WindowInfo window)
    {
        ForgetOpening();
        await _studio.ShareWindowAsync(window);
        ErrorText = null; // it is on air: an earlier problem is over
        // It replaces the whiteboard or the break like a scene does, and starts without zoom and spotlight.
        Tools.ShowScene(changed: true);
        Log($"Live: Free share. Viewers see only “{FreeShareViewModel.Shorten(window.Title)}”.", LogLevel.Success);
        BringToFront(window.Handle);
        UpdateLiveScene();
        await SyncAsync();
    }

    /// <summary>Split Screen goes on air with these two halves (a studio source or one window each).</summary>
    public async Task ShowSplitAsync(StudioController.SplitChoice left, StudioController.SplitChoice right)
    {
        ForgetOpening();
        var before = _studio.LiveScene;
        await _studio.ShowSplitAsync(left, right);
        ErrorText = null; // it is on air: an earlier problem is over
        Tools.ShowScene(changed: before?.Key != _studio.LiveScene?.Key);
        Log($"Live: {_studio.LiveScene?.DisplayName}, with {NameOf(left)} on the left and {NameOf(right)} on the right.", LogLevel.Success);
        UpdateLiveScene();
        await SyncAsync();

        string NameOf(StudioController.SplitChoice c) => c.Window is { } w
            ? $"“{FreeShareViewModel.Shorten(w.Title)}”"
            : _studio.Config.FindSource(c.SourceId ?? "")?.DisplayName ?? "?";
    }

    /// <summary>Ends Free share: the window is forgotten, and viewers are back at the scene before.</summary>
    public async Task StopSharingAsync()
    {
        var back = await _studio.StopSharingAsync();
        // A whiteboard or a break that covers the scene stays.
        if (back is not null && Tools.CoverName is null) Tools.ShowScene(changed: true);
        Log(back is null ? "Free share ended." : $"Free share ended. Live: {back.DisplayName}");
        UpdateLiveScene();
        await SyncAsync();
    }

    internal async Task ToggleSceneCameraAsync(string key)
    {
        try
        {
            var message = await _studio.ToggleSceneCameraAsync(key);
            Log(message, LogLevel.Success);
        }
        finally
        {
            RefreshSceneCameras();
        }
    }

    /// <summary>Shows each scene's camera switch as it is now on the tiles.</summary>
    public void RefreshSceneCameras()
    {
        foreach (var tile in AllTiles) tile.RefreshCamera();
        RefreshLiveCamera();
    }

    private async Task ToggleLiveCameraAsync()
    {
        var live = _studio.Config.Scenes.FirstOrDefault(s => s.ObsName == _studio.CurrentProgramScene);
        if (live is null)
        {
            Log("Camera hotkey: no ShowBright scene is live.", LogLevel.Warning);
            return;
        }
        await ToggleSceneCameraAsync(live.Key);
    }

    private async Task SetupStudioAsync()
    {
        var answer = MessageBox.Show(
            $"Set up the studio in OBS?\n\n" +
            $"• Backs up OBS's configuration first (folder: {ObsConfigFiles.BackupRoot}).\n" +
            $"• Creates/uses the profile “{_studio.Config.ProfileName}”: 1920×1080 canvas and output, 30 FPS, Lanczos, Rec.709 SDR.\n" +
            $"• Creates/uses the scene collection “{_studio.Config.SceneCollectionName}” with its scenes.\n" +
            "• Your other profiles and scene collections are not modified.\n\n" +
            "OBS must not be streaming or recording.",
            "Set up studio", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;
        await RunSetupAsync();
    }

    /// <summary>
    /// Creates or repairs the studio in OBS (backs up OBS's settings first) and refreshes the panel. Progress lines go
    /// to the activity log and, if given, to <paramref name="progress"/> (the setup guide).
    /// </summary>
    public async Task RunSetupAsync(IProgress<string>? progress = null)
    {
        await RunBusyAsync("Setting up studio…", async () =>
        {
            var backup = await _studio.ProvisionAsync(new Progress<string>(m =>
            {
                Log(m);
                progress?.Report(m);
            }));
            var done = $"Studio is ready. Backup of the previous OBS configuration: {backup}";
            Log(done, LogLevel.Success);
            progress?.Report(done);
        });
        BuildSceneTiles();
        UpdateStudioState();
        await SyncAsync(force: true);
    }

    private async Task OpenProjectorAsync()
    {
        if (UsesObs)
        {
            // An open projector is brought back to its size instead of opening a second one.
            var isOpen = _studio.FindProjectorWindows().Count > 0;
            Log(isOpen ? await _studio.SnapProjectorAsync() : await _studio.OpenProjectorAsync(), LogLevel.Success);
            return;
        }
        await OpenStudentViewAsync();
    }

    /// <summary>
    /// Opens the built-in engine's audience view (or brings it back), on the chosen screen at exactly the canvas
    /// size, so Meet receives the picture 1:1.
    /// </summary>
    public async Task OpenStudentViewAsync()
    {
        if (_output is { IsLoaded: true } open)
        {
            if (open.IsMinimized) open.WindowState = WindowState.Normal;
            open.Activate();
        }
        else
        {
            var output = new StudentOutputWindow(_compositor.Stage, Corner);
            output.StateChanged += (_, _) =>
            {
                _warnedMinimized = false;
                UpdateBuiltInStatus();
            };
            output.Closing += (_, e) => e.Cancel = !_closingStudentView && Live.UsesAudienceView && !MayEndLive("Closing the audience view ends your live stream.");
            output.PutBehind += () => Log("Audience view put behind your other windows instead of minimized: Meet keeps showing it live. Its taskbar button brings it back.");
            output.Closed += (_, _) =>
            {
                if (ReferenceEquals(_output, output)) _output = null;
                UpdateBuiltInStatus();
                Log("Audience view closed, so Meet stops showing it. Open audience view brings it back.", LogLevel.Warning);
            };
            _output = output;
            output.Show();
        }
        UpdateBuiltInStatus();
        var placed = await _studio.PlaceStudentWindowAsync(_output!.Handle, StudentOutputWindow.WindowTitle);
        Log(placed, LogLevel.Success);
    }

    /// <summary>The windows that draw the picture larger than Full HD, by their height, while a stream or a recording needs them.</summary>
    private readonly Dictionary<int, LargePicture> _largePictures = [];

    /// <summary>
    /// The window to stream or record: up to Full HD the audience view, opened first when it is closed; for a larger
    /// picture one of its own, which nobody sees.
    /// </summary>
    /// <param name="height">Height of the video in pixels.</param>
    internal async Task<PictureSource> PictureForVideoAsync(int height)
    {
        if (height > _studio.Config.Canvas.Height)
        {
            if (!_largePictures.TryGetValue(height, out var large))
            {
                var width = (int)Math.Round(_studio.Config.Canvas.Width * (double)height / _studio.Config.Canvas.Height) & ~1;
                large = _largePictures[height] = new LargePicture(_compositor.Stage, width, height);
                await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); // until it is drawn
            }
            return large.Source;
        }
        if (_output is not { IsLoaded: true }) await OpenStudentViewAsync();
        return _output?.Handle is { } handle && handle != IntPtr.Zero
            ? handle
            : throw new InvalidOperationException("The audience view could not be opened, so there is nothing to show.");
    }

    private void OnVideoChanged()
    {
        KeepScreenOn();
        foreach (var (height, large) in _largePictures.ToList())
        {
            if (Live.PictureHeight == height || Recording.PictureHeight == height) continue;
            _largePictures.Remove(height);
            large.Close();
        }
    }

    private bool _closingStudentView;

    private void CloseStudentView()
    {
        _closingStudentView = true;
        try { _output?.Close(); }
        finally { _closingStudentView = false; }
    }

    /// <summary>Asks before a stream that viewers are watching would end by accident. True: go on.</summary>
    public bool MayEndLive(string why) => !Live.IsLive || AskToEndLive(why);

    /// <summary>The question; tests answer it themselves.</summary>
    internal Func<string, bool> AskToEndLive { get; set; } = why =>
        MessageBox.Show(why + "\n\nEnd the stream?", "You are live", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Moves an open audience window (audience view or OBS projector) to the chosen screen again.</summary>
    public async Task PlaceOpenOutputAsync()
    {
        if (UsesObs)
        {
            if (_studio.FindProjectorWindows().Count > 0) Log(await _studio.SnapProjectorAsync(), LogLevel.Success);
        }
        else if (_output is { IsLoaded: true } output)
        {
            if (output.IsMinimized) output.WindowState = WindowState.Normal;
            Log(await _studio.PlaceStudentWindowAsync(output.Handle, StudentOutputWindow.WindowTitle), LogLevel.Success);
        }
    }

    private async Task FitSourceAsync(string sourceId)
    {
        var message = await _studio.FitWindowAsync(sourceId);
        Log(message, LogLevel.Success);
    }

    private async Task ToggleBlurAsync(string sourceId)
    {
        var on = _studio.Config.FindSource(sourceId)?.BackgroundBlur != true;
        Log(await _studio.SetBackgroundBlurAsync(sourceId, on), LogLevel.Success);
        await SyncAsync();
    }

    private void StartObs()
    {
        try
        {
            var exe = ObsConfigFiles.FindObsExecutable() ?? throw new InvalidOperationException("OBS Studio installation not found.");
            Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = true });
            Log("Starting OBS…");
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    internal static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>Opens a file's folder with the file selected (tests leave the screen alone).</summary>
    public Action<string> ShowInFolder { get; set; } = path =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    // ------------------------------------------------------------------ loops

    public async Task SyncAsync(bool force = false)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            var config = _studio.Config;
            var onAir = _studio.LiveScene is { } live && Tools.CoverName is null
                ? config.ItemsOf(live).Where(live.IsItemVisible).Select(i => i.SourceId).ToHashSet()
                : [];
            // A background colour has nothing to open or to go wrong, and the pen has its own row of buttons.
            var statuses = (await _studio.SyncAsync(force))
                .Where(s => s.Kind != SourceKind.Color && (UsesObs || config.FindSource(s.SourceId)?.Adapter != SourceAdapter.ScreenOverlay)).ToList();
            var keep = statuses.Select(s => s.SourceId).ToHashSet();
            for (var i = Sources.Count - 1; i >= 0; i--)
                if (!keep.Contains(Sources[i].SourceId)) Sources.RemoveAt(i);

            for (var i = 0; i < statuses.Count; i++)
            {
                var status = statuses[i];
                var row = Sources.FirstOrDefault(s => s.SourceId == status.SourceId);
                if (row is null)
                {
                    row = new SourceStatusViewModel(status.SourceId, FitSourceCommand, BlurSourceCommand, LaunchBrowserCommand);
                    Sources.Insert(Math.Min(i, Sources.Count), row);
                }
                else if (Sources.IndexOf(row) != i && i < Sources.Count)
                {
                    Sources.Move(Sources.IndexOf(row), i);
                }
                row.Update(status, config, _studio.CurrentProgramScene, onAir.Contains(status.SourceId));
            }
            Share.Refresh();
            LiveProblem = FindLiveProblem();
            if (_output is { IsLoaded: true, IsMinimized: true } && !_warnedMinimized)
            {
                _warnedMinimized = true;
                Log("The audience view is minimized: Meet shows a frozen picture. Restore it (it may lie behind your other windows).", LogLevel.Warning);
            }
        }
        catch (Exception ex) when (ex is ObsRequestException or ObsConnectionException or InvalidOperationException)
        {
            // Transient (OBS busy, collection switching); the next tick retries.
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ApplyPreviewSetting()
    {
        if (!_studio.Config.PreviewEnabled)
        {
            _previewTimer.Stop();
            Preview = null;
            PreviewCaption = "Preview is off (Settings)";
        }
        else if (UsesObs)
        {
            _previewTimer.Start();
            if (!IsConnected)
            {
                Preview = null;
                PreviewCaption = "Preview appears when OBS is connected";
            }
        }
        else
        {
            // The built-in engine's picture itself, live: no screenshots, no delay.
            _previewTimer.Stop();
            Preview = _compositor.Preview;
            UpdateLiveScene();
        }
    }

    private async Task RefreshPreviewAsync()
    {
        if (_previewing || !UsesObs || !IsConnected || !_studio.IsStudioCollectionActive) return;
        _previewing = true;
        try
        {
            var bytes = await _studio.GetProgramPreviewAsync(640);
            if (bytes is null) return;
            var image = new BitmapImage();
            using (var stream = new MemoryStream(bytes))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
            }
            image.Freeze();
            Preview = image;
            PreviewCaption = "";
        }
        catch
        {
            // Preview is best effort only.
        }
        finally
        {
            _previewing = false;
        }
    }

    // ------------------------------------------------------------------ helpers

    private async Task RunBusyAsync(string text, Func<Task> action)
    {
        _busy = true;
        BusyText = text;
        OnPropertyChanged(nameof(IsStudioReady));
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await action();
        }
        finally
        {
            _busy = false;
            BusyText = "";
            OnPropertyChanged(nameof(IsStudioReady));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { OnError(ex); }
    }

    public void OnError(Exception ex)
    {
        var message = ex switch
        {
            ObsRequestException r => $"OBS refused {r.RequestType}: {r.Comment ?? "code " + r.Code}",
            _ => ex.Message,
        };
        ErrorText = message;
        Log(message, LogLevel.Error);
    }

    public void Log(string message, LogLevel level = LogLevel.Info)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => Log(message, level));
            return;
        }
        if (_askedBy.Value is { } who) message = $"{message.TrimEnd('.')}. Asked by {who}.";
        var entry = new LogEntry(DateTime.Now, message, level);
        _file?.Write(level.ToString(), message, entry.Time);
        LogEntries.Insert(0, entry);
        LastLog = entry;
        while (LogEntries.Count > MaxLogEntries) LogEntries.RemoveAt(LogEntries.Count - 1);
    }
}
