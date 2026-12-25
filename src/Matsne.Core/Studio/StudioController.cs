using System.Diagnostics;
using System.Text.Json;
using Matsne.Core.Obs;
using Matsne.Core.Windowing;
using Matsne.Engine;

namespace Matsne.Core.Studio;

public enum SourceState { Live, Warning, Missing, Unassigned, Disabled, NotInObs, Inactive, Error }

public sealed record SourceStatus(string SourceId, string Name, SourceKind Kind, SourceState State, string Detail, WindowInfo? Window)
{
    /// <summary>Pixel size of what OBS shows from this source after cropping (0 = unknown).</summary>
    public int CapturedWidth { get; init; }
    public int CapturedHeight { get; init; }
}

/// <summary>
/// Everything the control panel and the CLI do with the studio: switch scenes, keep window sources bound to the
/// right application windows, crop slides exactly and size windows pixel-perfectly. The viewers' picture is built
/// either by Matsne's own engine (<see cref="Live"/>, drawn by the control panel's audience view) or by
/// OBS, which this class connects to and controls over its WebSocket.
/// </summary>
public sealed partial class StudioController : IAsyncDisposable
{
    private sealed class Binding
    {
        public bool Initialized;
        public IntPtr Handle;
        public WindowFallback? Fallback;
        public Crop? AppliedCrop;
        /// <summary>Window found in the last sync pass (null when missing).</summary>
        public WindowInfo? Window;
        /// <summary>Windows of the same program that were open when the chosen one closed: they never take its place by themselves.</summary>
        public HashSet<IntPtr> NotThese = [];
        /// <summary>Until then its program is still starting: the window after a splash screen takes its place.</summary>
        public DateTime StartsUntil;
    }

    private readonly record struct OverlayPlacement(double X, double Y, double Scale, Crop Crop);

    /// <summary>Overlay items are parked here while there is nothing to show (no window, LiveDraw closed).</summary>
    private static readonly OverlayPlacement Hidden = new(-20000, -20000, 1, default);

    private readonly Dictionary<string, Binding> _bindings = new();
    private readonly Dictionary<(string Scene, int Item), OverlayPlacement> _overlays = new();
    /// <summary>Camera lists per camera input; asking OBS enumerates devices, so it is not done on every sync.</summary>
    private readonly Dictionary<string, (DateTime At, IReadOnlyList<PropertyItem> Devices)> _cameraDevices = new();
    private static readonly TimeSpan CameraListLifetime = TimeSpan.FromSeconds(10);
    /// <summary>Camera inputs that are shown but deliver no picture: since when, and when OBS last retried opening them.</summary>
    private readonly Dictionary<string, (DateTime Since, DateTime LastRetry)> _cameraNoPicture = new();
    private static readonly TimeSpan CameraStartGrace = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CameraRetryInterval = TimeSpan.FromSeconds(10);
    /// <summary>Filter kinds of the connected OBS; they only change when OBS restarts.</summary>
    private IReadOnlyList<string>? _filterKinds;
    /// <summary>OBS's settings are backed up once per run before the first camera corner is added to a scene.</summary>
    private bool _backedUpForCameraCorner;
    /// <summary>Scene items are matched to OBS's items again on the next sync (after a scene collection switch).</summary>
    private bool _linkPending;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    public StudioController(StudioConfigStore store)
    {
        Store = store;
        Config = store.LoadOrCreate();
        Secrets = new SecretStore(store.Folder);
        Client = new ObsWebSocketClient();
        Api = new ObsApi(Client);
        Client.EventReceived += OnObsEvent;
        Client.Disconnected += reason => ConnectionChanged?.Invoke(false, reason);
    }

    public StudioConfigStore Store { get; }
    public StudioConfig Config { get; private set; }
    public SecretStore Secrets { get; }
    public ObsWebSocketClient Client { get; }
    public ObsApi Api { get; }
    public WindowEnumerator Windows { get; } = new();

    public bool IsConnected => Client.IsConnected;
    public string CurrentProgramScene { get; private set; } = "";
    public string CurrentSceneCollection { get; private set; } = "";
    public bool IsStudioCollectionActive => CurrentSceneCollection == Config.SceneCollectionName;
    public IReadOnlyList<SourceStatus> LastStatuses { get; private set; } = [];

    public event Action<bool, string>? ConnectionChanged;
    public event Action<string>? ProgramSceneChanged;
    public event Action? StudioStateChanged;
    /// <summary>Something the controller did on its own that the user should read about (one line).</summary>
    public event Action<string>? Notice;

    public void SaveConfig()
    {
        Store.Save(Config);
        LayoutChanged?.Invoke();
    }

    public void ReloadConfig()
    {
        Config = Store.LoadOrCreate();
        ResetTracking();
        LayoutChanged?.Invoke();
    }

    // ------------------------------------------------------------------ built-in engine

    /// <summary>OBS builds the viewers' picture (otherwise Matsne's own engine does).</summary>
    public bool UsesObs => Config.Engine == OutputEngine.Obs;

    /// <summary>Scenes can be switched: always with the built-in engine, with OBS once it is connected and set up.</summary>
    public bool IsReady => !UsesObs || (IsConnected && IsStudioCollectionActive);

    /// <summary>The window and camera captures of the built-in engine.</summary>
    public LiveCapture Live { get; } = new();

    /// <summary>The scene on air, or null.</summary>
    public SceneDefinition? LiveScene => string.IsNullOrEmpty(CurrentProgramScene)
        ? null
        : Config.Scenes.FirstOrDefault(s => s.ObsName == CurrentProgramScene);

    /// <summary>studio.json changed (scenes, boxes, camera switches, sources): the audience view is laid out again.</summary>
    public event Action? LayoutChanged;

    /// <summary>Starts the built-in engine with the scene that was on air last time; with none, nothing is live.</summary>
    public void StartBuiltIn()
    {
        ResetTracking();
        ResetLayouts();
        ForgetSplitWindows(all: false);
        RemoveUnusedPictures();
        var scene = Config.FindScene(Config.LiveScene ?? "");
        CurrentProgramScene = scene?.ObsName ?? "";
        UpdateOnAir();
        StudioStateChanged?.Invoke();
        ProgramSceneChanged?.Invoke(CurrentProgramScene);
    }

    /// <summary>
    /// Scenes with several layouts start with their first one (Live Coding: the editor alone). Only the command line
    /// switches layouts, and only with OBS, so here another layout could not be left again.
    /// </summary>
    private void ResetLayouts()
    {
        var changed = false;
        foreach (var scene in Config.Scenes.Where(s => s.Variants.Count > 0 && (s.ActiveVariant ?? s.Variants[0]) != s.Variants[0]))
        {
            scene.ActiveVariant = scene.Variants[0];
            changed = true;
        }
        if (changed) SaveConfig();
    }

    /// <summary>
    /// The windows chosen for Split Screen are not known after a restart: those halves show slides and code again.
    /// With OBS, both halves always do, because OBS's scene has exactly those two windows.
    /// </summary>
    private void ForgetSplitWindows(bool all)
    {
        _splitPins.Clear();
        if (StudioDefaults.ResetSplitHalves(Config, all)) SaveConfig();
    }

    /// <summary>Stops every capture of the built-in engine (switching to OBS, or closing).</summary>
    public void StopBuiltIn()
    {
        Live.StopAll();
        ResetTracking();
        CurrentProgramScene = "";
        StudioStateChanged?.Invoke();
        ProgramSceneChanged?.Invoke(CurrentProgramScene);
    }

    private void PutOnAirLocally(SceneDefinition scene)
    {
        CurrentProgramScene = scene.ObsName;
        // Free share is not remembered: the next start has no window to show there, so it shows the scene before it.
        if (Config.LiveScene != scene.Key && scene.Key != StudioDefaults.ShareScene)
        {
            Config.LiveScene = scene.Key;
            Store.Save(Config);
        }
        UpdateOnAir();
        ProgramSceneChanged?.Invoke(CurrentProgramScene);
    }

    /// <summary>
    /// Tells the captures what the live scene shows: those windows are read at full rate, the camera is opened while
    /// a visible item shows it and released a few seconds after none does.
    /// </summary>
    private void UpdateOnAir()
    {
        if (UsesObs) return;
        var scene = LiveScene;
        var onAir = scene is null
            ? new HashSet<string>()
            : Config.ItemsOf(scene).Where(scene.IsItemVisible).Select(i => i.SourceId).ToHashSet();
        Live.SetOnAir(onAir);
        foreach (var camera in Config.Sources.Where(s => s.Kind == SourceKind.Camera))
        {
            var shown = camera.Enabled && onAir.Contains(camera.Id);
            Live.SetCamera(camera.Id, camera.CameraDeviceHint, shown && !_cameraPaused, camera.BackgroundBlur, paused: shown && _cameraPaused);
        }
    }

    /// <summary>
    /// The break screen covers the viewers' picture: the camera is switched off meanwhile, not just hidden. Each
    /// scene keeps its own camera switch. Built-in engine only.
    /// </summary>
    public bool CameraPaused
    {
        get => _cameraPaused;
        set
        {
            if (_cameraPaused == value) return;
            _cameraPaused = value;
            UpdateOnAir();
        }
    }

    private bool _cameraPaused;

    /// <summary>
    /// Where the window viewers see is on the teacher's screen (the first one of the live scene that is open and
    /// captured), or null. Built-in engine only.
    /// </summary>
    public ScreenRect? LiveWindowOnScreen()
    {
        if (LiveScene is not { } scene) return null;
        foreach (var item in scene.Items.Where(scene.IsItemVisible))
            if (Live.WindowOf(item.SourceId) is { } feed && WindowGeometry.GetClientScreenRect(feed.Window) is { Width: > 0, Height: > 0 } rect)
                return rect;
        return null;
    }

    // ------------------------------------------------------------------ connection

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        var password = Secrets.ResolvePassword(out _);
        await Client.ConnectAsync(Config.Connection.Host, Config.Connection.Port, password, ct);
        _filterKinds = null;
        ResetTracking();
        await RefreshStateAsync();
        await RunLockedAsync(LinkSceneItemsAsync);
        await PlaceCameraCornersAsync();
        ConnectionChanged?.Invoke(true, $"OBS {Client.ObsVersion}, WebSocket {Client.WebSocketVersion}");
    }

    /// <summary>
    /// Gives scene items whose OBS id is missing or stale the id of the item OBS already shows for them
    /// (<see cref="SceneItemLinker"/>). Creates nothing in OBS; studio.json is backed up before it is saved.
    /// Returns how many items were linked.
    /// </summary>
    private async Task<int> LinkSceneItemsAsync()
    {
        if (!IsConnected || !IsStudioCollectionActive) return 0;
        try
        {
            var scenes = (await Api.GetSceneListAsync()).Scenes.ToHashSet(StringComparer.Ordinal);
            var linked = 0;
            foreach (var scene in Config.Scenes.Where(s => scenes.Contains(s.ObsName)))
                linked += SceneItemLinker.Link(Config, scene, await Api.GetSceneItemListAsync(scene.ObsName));
            if (linked == 0) return 0;

            var backup = Store.Backup("before-relink");
            SaveConfig();
            _overlays.Clear();
            foreach (var binding in _bindings.Values) binding.AppliedCrop = null;
            Notice?.Invoke($"Linked {linked} scene items to the ones OBS already has (studio.json had lost their OBS ids), " +
                           $"so slide crops and the drawing layer reach the viewers again. Previous studio.json: {backup}");
            return linked;
        }
        catch (ObsRequestException)
        {
            // OBS is switching collections; the next sync tries again.
            _linkPending = true;
            return 0;
        }
    }

    /// <summary>
    /// Puts every camera corner OBS already has where its scene draws it now, mirrored as set, so a corner moved or
    /// re-mirrored by an upgrade or while disconnected is right before it is shown.
    /// </summary>
    private async Task PlaceCameraCornersAsync()
    {
        if (!IsStudioCollectionActive) return;
        foreach (var scene in Config.Scenes)
        {
            var corners = scene.Items.Where(i => i.CameraCorner && i.ObsItemId is not null).ToList();
            if (corners.Count == 0) continue;
            try
            {
                var items = await Api.GetSceneItemListAsync(scene.ObsName);
                foreach (var corner in corners)
                {
                    var camera = Config.FindSource(corner.SourceId);
                    if (camera is null || !items.Any(i => i.Id == corner.ObsItemId && i.SourceName == camera.ObsName)) continue;
                    await Api.SetSceneItemBoxAsync(scene.ObsName, corner.ObsItemId!.Value, scene.PlacementOf(corner), camera.Mirror);
                }
            }
            catch (ObsRequestException)
            {
                // The scene is missing in OBS; Set up studio recreates it.
            }
        }
    }

    public Task DisconnectAsync() => Client.DisconnectAsync();

    public async Task RefreshStateAsync()
    {
        CurrentSceneCollection = (await Api.GetSceneCollectionListAsync()).Current;
        CurrentProgramScene = (await Api.GetSceneListAsync()).CurrentProgramScene;
        StudioStateChanged?.Invoke();
        ProgramSceneChanged?.Invoke(CurrentProgramScene);
    }

    private void OnObsEvent(ObsEvent e)
    {
        switch (e.EventType)
        {
            case "CurrentProgramSceneChanged":
                CurrentProgramScene = e.Data.GetProperty("sceneName").GetString() ?? "";
                ProgramSceneChanged?.Invoke(CurrentProgramScene);
                break;
            case "CurrentSceneCollectionChanged":
                CurrentSceneCollection = e.Data.GetProperty("sceneCollectionName").GetString() ?? "";
                ResetTracking();
                _linkPending = true;
                StudioStateChanged?.Invoke();
                break;
            case "SceneListChanged":
            case "InputCreated":
            case "InputRemoved":
            case "InputNameChanged":
                StudioStateChanged?.Invoke();
                break;
        }
    }

    // ------------------------------------------------------------------ scenes

    public async Task SwitchSceneAsync(string sceneKey)
    {
        var scene = Config.FindScene(sceneKey) ?? throw new InvalidOperationException($"Unknown scene '{sceneKey}'.");
        if (UsesObs) EnsureStudioActive();
        if (scene.Key == StudioDefaults.ShareScene && !IsSharing)
            throw new InvalidOperationException("No window is shared yet. Click Free share and choose one.");
        if (Config.PixelPerfectOnSwitch)
        {
            foreach (var item in scene.Items.Where(scene.IsItemVisible))
            {
                var source = Config.FindSource(item.SourceId);
                // A window shared with Free share or chosen for Split Screen keeps its size: Calculator is not made for 1920x1080.
                if (source is { Kind: SourceKind.Window } && source.Adapter != SourceAdapter.ScreenOverlay && !StudioDefaults.IsPinned(source.Id))
                    await TryFitWindowAsync(source, item.Box);
            }
        }
        await PutOnAirAsync(scene);
    }

    /// <summary>Puts a scene on air as it is (no window is resized).</summary>
    public async Task PutOnAirAsync(SceneDefinition scene)
    {
        // Where Stop goes back to when Free share ends.
        if (scene.Key == StudioDefaults.ShareScene && LiveScene?.Key != scene.Key) _sceneBeforeShare = LiveScene?.Key;
        if (UsesObs) await Api.SetCurrentProgramSceneAsync(scene.ObsName);
        else PutOnAirLocally(scene);
    }

    /// <summary>No scene is live any more: viewers see an empty picture. Built-in engine only; OBS always has one.</summary>
    public void TakeOffAir()
    {
        if (UsesObs) return;
        CurrentProgramScene = "";
        if (Config.LiveScene is not null)
        {
            Config.LiveScene = null;
            Store.Save(Config);
        }
        UpdateOnAir();
        ProgramSceneChanged?.Invoke(CurrentProgramScene);
    }

    public async Task SetVariantAsync(string sceneKey, string variant)
    {
        var scene = Config.FindScene(sceneKey) ?? throw new InvalidOperationException($"Unknown scene '{sceneKey}'.");
        if (!scene.Variants.Contains(variant)) throw new InvalidOperationException($"Scene {scene.ObsName} has no layout '{variant}'.");
        scene.ActiveVariant = variant;
        SaveConfig();
        UpdateOnAir();
        if (!IsConnected || !IsStudioCollectionActive) return;
        foreach (var item in scene.Items.Where(i => i.ObsItemId is not null))
        {
            var source = Config.FindSource(item.SourceId);
            // The camera corner moves out from under the slide thumbnail of "Code + slides", and back.
            if (item.CameraCorner)
                await Api.SetSceneItemBoxAsync(scene.ObsName, item.ObsItemId!.Value, scene.PlacementOf(item), source?.Mirror == true);
            await Api.SetSceneItemEnabledAsync(scene.ObsName, item.ObsItemId!.Value,
                scene.IsItemVisible(item) && source?.Enabled == true);
        }
    }

    /// <summary>
    /// Shows or hides a scene's camera corner, live and remembered. The first time, the corner's OBS item is created
    /// (on top of the scene, after a backup of OBS's settings), so an existing studio needs no new Set up studio.
    /// Returns a one-line report.
    /// </summary>
    public Task<string> SetSceneCameraAsync(string sceneKey, bool on) => RunLockedAsync(async () =>
    {
        var scene = Config.FindScene(sceneKey) ?? throw new InvalidOperationException($"Unknown scene '{sceneKey}'.");
        var corner = scene.Items.FirstOrDefault(i => i.CameraCorner);
        if (corner is null)
        {
            return scene.Items.Any(i => Config.FindSource(i.SourceId)?.Kind == SourceKind.Camera)
                ? $"{scene.DisplayName} always shows the camera; its switch is the scene itself."
                : throw new InvalidOperationException($"{scene.DisplayName} has no camera corner.");
        }
        var camera = Config.FindSource(corner.SourceId) ?? throw new InvalidOperationException("The camera source is missing.");
        if (!UsesObs)
        {
            scene.CameraOn = on;
            SaveConfig();
            UpdateOnAir();
            return CameraSwitchReport(scene, camera, on);
        }
        EnsureStudioActive();
        if ((await Api.GetInputListAsync()).All(i => i.Name != camera.ObsName))
            throw new InvalidOperationException($"{camera.ObsName} is not in OBS yet. Click Set up studio once.");

        var previous = scene.CameraOn;
        scene.CameraOn = on;
        try
        {
            var visible = scene.IsItemVisible(corner) && camera.Enabled;
            var items = await Api.GetSceneItemListAsync(scene.ObsName);
            if (items.All(i => i.Id != corner.ObsItemId || i.SourceName != camera.ObsName))
            {
                if (!_backedUpForCameraCorner)
                {
                    ObsConfigFiles.Backup("before-camera-corner");
                    _backedUpForCameraCorner = true;
                }
                // OBS adds a new item on top of the scene: above the windows and the drawing layer.
                corner.ObsItemId = await Api.CreateSceneItemAsync(scene.ObsName, camera.ObsName, visible);
                await Api.SetSceneItemLockedAsync(scene.ObsName, corner.ObsItemId.Value, true);
            }
            // Placed and mirrored every time, so a corner made by an older version is put right as it is shown.
            await Api.SetSceneItemBoxAsync(scene.ObsName, corner.ObsItemId!.Value, scene.PlacementOf(corner), camera.Mirror);
            await Api.SetSceneItemEnabledAsync(scene.ObsName, corner.ObsItemId!.Value, visible);
        }
        catch
        {
            scene.CameraOn = previous;
            throw;
        }
        SaveConfig();
        return CameraSwitchReport(scene, camera, on);
    });

    private string CameraSwitchReport(SceneDefinition scene, SourceDefinition camera, bool on)
    {
        if (!on) return $"{scene.DisplayName}: camera off.";
        if (!camera.Enabled) return $"{scene.DisplayName}: camera corner on, but {camera.ObsName} is disabled in Sources, so nothing shows.";
        return $"{scene.DisplayName}: camera on{(camera.Mirror ? ", mirrored" : "")}" +
               (CurrentProgramScene == scene.ObsName ? " (live now; the camera needs a second to start)." : ".");
    }

    public Task<string> ToggleSceneCameraAsync(string sceneKey)
    {
        var scene = Config.FindScene(sceneKey) ?? throw new InvalidOperationException($"Unknown scene '{sceneKey}'.");
        return SetSceneCameraAsync(scene.Key, !scene.CameraOn);
    }

    public Task<string> ProvisionAsync(IProgress<string>? log = null, CancellationToken ct = default) =>
        RunLockedAsync(async () =>
        {
            var backup = await new StudioProvisioner(Api, Config, Windows).ProvisionAsync(log, ct);
            SaveConfig();
            ResetTracking();
            await RefreshStateAsync();
            return backup;
        });

    // ------------------------------------------------------------------ window sources

    /// <summary>
    /// One pass of source tracking: binds each window source to its current window (re-binding after an app
    /// restart), applies crops and reports status. Cheap enough to run every couple of seconds.
    /// </summary>
    public Task<IReadOnlyList<SourceStatus>> SyncAsync(bool force = false) => RunLockedAsync(async () =>
    {
        _openWindows = default; // a window that was just closed must not be found in the list of the pass before
        if (!UsesObs) return Publish(SyncBuiltIn());
        ForgetSplitWindows(all: true);
        var statuses = new List<SourceStatus>();
        if (!IsConnected)
        {
            statuses.AddRange(Config.UsedSources().Select(s => Status(s, SourceState.Inactive, "Not connected to OBS")));
            return Publish(statuses);
        }

        if (!IsStudioCollectionActive)
        {
            statuses.AddRange(Config.UsedSources().Select(s => Status(s, SourceState.Inactive,
                $"OBS is on scene collection \"{CurrentSceneCollection}\". Click Set up studio.")));
            return Publish(statuses);
        }

        if (_linkPending)
        {
            _linkPending = false;
            if (await LinkSceneItemsAsync() > 0) force = true;
        }

        var inputs = (await Api.GetInputListAsync()).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var snapshot = Windows.GetWindows();

        foreach (var source in Config.UsedSources().ToList())
        {
            if (!inputs.Contains(source.ObsName))
            {
                statuses.Add(Status(source, SourceState.NotInObs, "Not in OBS yet. Click Set up studio."));
                continue;
            }
            if (!source.Enabled)
            {
                statuses.Add(Status(source, SourceState.Disabled, "Disabled"));
                continue;
            }

            try
            {
                statuses.Add(source.Kind switch
                {
                    SourceKind.Window => await SyncWindowSourceAsync(source, snapshot, force),
                    SourceKind.Camera => await SyncCameraAsync(source, force),
                    _ => Status(source, SourceState.Live, "Ready"),
                });
            }
            catch (Exception ex)
            {
                statuses.Add(Status(source, SourceState.Error, ex.Message));
            }
        }

        try
        {
            await SyncOverlaysAsync(force);
        }
        catch (ObsRequestException)
        {
            // An item was removed in OBS meanwhile; the next pass recreates the state.
            _overlays.Clear();
        }

        return Publish(statuses);
    });

    private async Task<SourceStatus> SyncWindowSourceAsync(SourceDefinition source, IReadOnlyList<WindowInfo> snapshot, bool force)
    {
        if (source.Id != StudioDefaults.Share && source.Match.IsEmpty)
            return Status(source, SourceState.Unassigned, "No window chosen yet. Choose one in Sources, Manage.");

        if (!_bindings.TryGetValue(source.Id, out var binding))
            _bindings[source.Id] = binding = new Binding();

        if (source.Id == StudioDefaults.Share)
        {
            if (FindShared() is null)
            {
                // OBS looks for a window by its title. Left there, it would show the next window that has the same one.
                if (!binding.Initialized || binding.Handle != IntPtr.Zero)
                    await Api.SetInputSettingsAsync(source.ObsName, StudioProvisioner.WindowCaptureSettings(source, "", source.Fallback));
                binding.Initialized = true;
                binding.Handle = IntPtr.Zero;
                binding.Window = null;
                binding.AppliedCrop = null;
                return MissingShareStatus(source);
            }
            binding.Initialized = true;
        }

        if (!binding.Initialized)
        {
            // Adopt the window OBS is already capturing, so starting the app never makes a source jump.
            binding.Initialized = true;
            var settings = await Api.GetInputSettingsAsync(source.ObsName);
            var current = settings.TryGetProperty("window", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
            var adopted = snapshot.FirstOrDefault(x => ObsWindowString.For(x) == current && source.Match.Accepts(x, Windows));
            if (adopted is not null)
            {
                binding.Handle = adopted.Handle;
                binding.Fallback = settings.TryGetProperty("priority", out var p) && p.TryGetInt32(out var pv)
                    ? (WindowFallback)pv : null;
            }
        }

        var window = FindWindow(source, snapshot, binding.Handle);
        binding.Window = window;
        if (window is null)
            return Status(source, SourceState.Missing, source.Adapter != SourceAdapter.ScreenOverlay
                ? MissingWindowText(source, snapshot)
                : StudioDefaults.IsBuiltInInk(source)
                    ? "The drawing layer is not open. It opens with the panel."
                    : $"{source.Match.Describe()} is not running. Start it to draw on the viewers' picture.");

        var fallback = source.Adapter == SourceAdapter.PowerPointSlideShow &&
                       window.ClassName == WindowGeometry.FullScreenSlideShowClass
            ? WindowFallback.SameClass // Only full-screen slide shows use this class, so the fallback is safe.
            : source.Fallback;

        if (force || window.Handle != binding.Handle || binding.Fallback != fallback)
        {
            await Api.SetInputSettingsAsync(source.ObsName,
                StudioProvisioner.WindowCaptureSettings(source, ObsWindowString.For(window), fallback));
            binding.Handle = window.Handle;
            binding.Fallback = fallback;
            binding.AppliedCrop = null;
        }

        if (source.Adapter == SourceAdapter.ScreenOverlay)
        {
            // Placement and crop of each overlay item are handled by SyncOverlaysAsync.
            return window.IsMinimized
                ? new SourceStatus(source.Id, source.DisplayName, source.Kind, SourceState.Warning,
                    "The drawing app is minimized, so its ink cannot be shown. Restore it.", window)
                : new SourceStatus(source.Id, source.DisplayName, source.Kind, SourceState.Live,
                    $"Drawing layer {window.ClientWidth}x{window.ClientHeight}" +
                    (StudioDefaults.IsBuiltInInk(source) ? " (Matsne pen)" : $" ({window.ExeName})") +
                    ". Ink appears over the captured windows.", window);
        }

        var (crop, geometryNote) = MeasureCrop(source, window);

        if (force || binding.AppliedCrop != crop)
        {
            foreach (var (scene, item) in Config.UsagesOf(source.Id).ToList())
            {
                if (item.ObsItemId is { } id) await Api.SetSceneItemCropAsync(scene.ObsName, id, crop);
            }
            binding.AppliedCrop = crop;
        }

        var size = geometryNote ?? $"{window.ClientWidth}x{window.ClientHeight}";
        if (window.IsMinimized)
            return new SourceStatus(source.Id, source.DisplayName, source.Kind, SourceState.Warning,
                $"Minimized, so viewers see its last picture. Restore it: {window.Title}", window);
        return new SourceStatus(source.Id, source.DisplayName, source.Kind, SourceState.Live, $"{window.Title} ({size})", window)
        {
            CapturedWidth = Math.Max(0, window.ClientWidth - crop.Left - crop.Right),
            CapturedHeight = Math.Max(0, window.ClientHeight - crop.Top - crop.Bottom),
        };
    }

    /// <summary>
    /// One pass of the built-in engine: binds each window source to its current window and captures it, with the
    /// crop applied, and reports the windows' and the camera's state.
    /// </summary>
    private List<SourceStatus> SyncBuiltIn()
    {
        var statuses = new List<SourceStatus>();
        var snapshot = Windows.GetWindows();
        var used = Config.UsedSources().ToList();
        foreach (var source in used)
        {
            if (!source.Enabled)
            {
                Live.StopWindow(source.Id);
                statuses.Add(Status(source, SourceState.Disabled, "Disabled"));
                continue;
            }
            try
            {
                statuses.Add(source.Kind switch
                {
                    SourceKind.Window => SyncBuiltInWindow(source, snapshot),
                    SourceKind.Camera => BuiltInCameraStatus(source),
                    SourceKind.Picture when !File.Exists(source.PictureFile) => Status(source, SourceState.Missing, "The picture file is gone. Choose the picture again."),
                    _ => Status(source, SourceState.Live, "Ready"),
                });
            }
            catch (Exception ex)
            {
                statuses.Add(Status(source, SourceState.Error, ex.Message));
            }
        }
        Live.Retain(used.Where(s => s.Enabled).Select(s => s.Id));
        UpdateOnAir();
        return statuses;
    }

    private SourceStatus SyncBuiltInWindow(SourceDefinition source, IReadOnlyList<WindowInfo> snapshot)
    {
        if (source.Adapter == SourceAdapter.ScreenOverlay)
        {
            // The pen's ink is drawn straight into the audience view; there is no window to capture.
            Live.StopWindow(source.Id);
            return StudioDefaults.IsBuiltInInk(source)
                ? Status(source, SourceState.Live, "Matsne's pen, drawn straight into the audience view")
                : Status(source, SourceState.Warning,
                    $"{source.Match.Describe()}: the built-in engine shows only Matsne's own pen (Drawing). Switch to OBS in Settings to use another drawing app.");
        }
        if (!StudioDefaults.IsPinned(source.Id) && source.Match.IsEmpty)
        {
            Live.StopWindow(source.Id);
            return Status(source, SourceState.Unassigned, "No window chosen yet. Choose one in Sources, Manage.");
        }

        if (!_bindings.TryGetValue(source.Id, out var binding))
            _bindings[source.Id] = binding = new Binding { Initialized = true };
        var window = FindWindow(source, snapshot, binding.Handle);
        binding.Window = window;
        if (window is null)
        {
            binding.Handle = IntPtr.Zero;
            binding.AppliedCrop = null;
            Live.StopWindow(source.Id);
            return source.Id == StudioDefaults.Share ? MissingShareStatus(source)
                : StudioDefaults.IsSplitWindow(source.Id) ? MissingSplitStatus(source)
                : Status(source, SourceState.Missing, MissingWindowText(source, snapshot));
        }
        binding.Handle = window.Handle;

        var (crop, geometryNote) = MeasureCrop(source, window);
        binding.AppliedCrop = crop;
        Live.ShowWindow(source.Id, window.Handle, crop, source.CaptureCursor);

        if (window.IsMinimized)
            return new SourceStatus(source.Id, source.DisplayName, source.Kind, SourceState.Warning,
                $"Minimized, so viewers see its last picture. Restore it: {window.Title}", window);
        if (Live.WindowOf(source.Id)?.Error is { } error)
            return new SourceStatus(source.Id, source.DisplayName, source.Kind, SourceState.Warning,
                $"{window.Title}: {error} Matsne tries again every {LiveCapture.RetryInterval.TotalSeconds:0} seconds.", window);
        var size = geometryNote ?? $"{window.ClientWidth}x{window.ClientHeight}";
        return new SourceStatus(source.Id, source.DisplayName, source.Kind, SourceState.Live, $"{window.Title} ({size})", window)
        {
            CapturedWidth = Math.Max(0, window.ClientWidth - crop.Left - crop.Right),
            CapturedHeight = Math.Max(0, window.ClientHeight - crop.Top - crop.Bottom),
        };
    }

    /// <summary>The window a source shows now: the one its rule finds, or for Free share exactly the window that was chosen.</summary>
    private WindowInfo? FindWindow(SourceDefinition source, IReadOnlyList<WindowInfo> snapshot, IntPtr bound) =>
        source.Id == StudioDefaults.Share ? FindShared()
        : StudioDefaults.IsSplitWindow(source.Id) ? FindSplitWindow(source.Id)
        : source.OneWindow ? FindOneWindow(source, bound)
        : source.Match.FindBest(snapshot, bound, Windows);

    // ------------------------------------------------------------------ Free share

    private SharedWindow? _shared;
    private string? _sceneBeforeShare;
    /// <summary>How long viewers keep the scene before, while the first picture of a shared window is on its way.</summary>
    private static readonly TimeSpan FirstPictureWait = TimeSpan.FromSeconds(1.5);
    /// <summary>How long a minimized window may take to come back before it counts as not available.</summary>
    private static readonly TimeSpan RestoreWait = TimeSpan.FromSeconds(3);

    /// <summary>The window chosen with Free share, also after it was closed (see <see cref="SharedState"/>); null when none is.</summary>
    public SharedWindow? Shared => _shared;

    /// <summary>How the shared window was at the last look; null when none is shared.</summary>
    public SharedWindowState? SharedState { get; private set; }

    /// <summary>A window was chosen with Free share and is still open.</summary>
    public bool IsSharing => _shared is not null && SharedState != SharedWindowState.Closed;

    private WindowInfo? FindShared()
    {
        // Closed is for good: the same program opened again is another window.
        if (_shared is not { } shared || SharedState == SharedWindowState.Closed) return null;
        var (state, window) = Windows.Find(shared);
        SharedState = state;
        if (window is not null && window.Title != shared.Title) _shared = shared with { Title = window.Title };
        return window;
    }

    private SourceStatus MissingShareStatus(SourceDefinition source)
    {
        if (_shared is not { } shared) return Status(source, SourceState.Unassigned, "No window is shared. Click Free share to choose one.");
        return Status(source, SourceState.Missing, SharedState switch
        {
            SharedWindowState.VideoCall => "Not shown: that window is the video call now.",
            SharedWindowState.Hidden => $"“{shared.Title}” is not on the screen now.",
            _ => $"“{shared.Title}” was closed. Choose another window with Free share.",
        });
    }

    /// <summary>
    /// Shows viewers this one window and nothing else: it goes on air in the Free share scene. Only this window is
    /// shown, never another one of the same program, and nothing when it closes. A minimized window is restored.
    /// Viewers keep the scene before until the window's first picture is there; if it cannot be captured, that scene
    /// (and the window shared before) stays.
    /// </summary>
    public async Task ShareWindowAsync(WindowInfo window)
    {
        var scene = Config.FindScene(StudioDefaults.ShareScene);
        var source = Config.FindSource(StudioDefaults.Share);
        if (scene is null || source is null) throw new InvalidOperationException("Free share is missing in studio.json. Restart Matsne.");
        if (UsesObs)
        {
            EnsureStudioActive();
            if (!(await Api.GetSceneListAsync()).Scenes.Contains(scene.ObsName) ||
                (await Api.GetInputListAsync()).All(i => i.Name != source.ObsName))
                throw new InvalidOperationException($"OBS has no {scene.ObsName} scene yet. Click Set up studio once to add it.");
        }

        var pinned = await PinWindowAsync(window);

        var before = (_shared, SharedState);
        if (!source.Enabled)
        {
            source.Enabled = true;
            SaveConfig();
        }
        (_shared, SharedState) = (pinned, SharedWindowState.Visible);
        await SyncAsync();
        if (!UsesObs)
        {
            if (await FirstPictureErrorAsync(source.Id) is { } error)
            {
                (_shared, SharedState) = before;
                await SyncAsync();
                throw new InvalidOperationException($"“{window.Title}” can't be shared. {error}");
            }
        }
        await PutOnAirAsync(scene);
    }

    /// <summary>
    /// Remembers exactly this window, restoring it first when it is minimized. Throws when it is closed, shows a video
    /// call, or hides itself from screen capture.
    /// </summary>
    private async Task<SharedWindow> PinWindowAsync(WindowInfo window)
    {
        // Restoring takes a moment, and a suspended Windows app returns to its frame only then.
        var until = DateTime.UtcNow + (WindowGeometry.StartRestoring(window.Handle) ? RestoreWait : TimeSpan.Zero);
        SharedWindow? pinned;
        while (true)
        {
            pinned = Windows.Pin(window.Handle);
            if (pinned is not null && Windows.Find(pinned).State != SharedWindowState.Visible) pinned = null;
            if (pinned is not null || DateTime.UtcNow >= until) break;
            await Task.Delay(50);
        }
        // The list can be a moment old: the same handle must still be the same program's window.
        if (pinned is null || (pinned.ProcessId != window.ProcessId && !window.IsMinimized))
            throw new InvalidOperationException($"“{window.Title}” can't be shown: it was closed, or it shows a video call now. Choose another window.");
        if (WindowGeometry.HidesFromCapture(window.Handle))
            throw new InvalidOperationException($"“{window.Title}” hides itself from every screen capture, so viewers would see only black.");
        return pinned;
    }

    /// <summary>Waits a moment for a window's first picture; returns why it can't be captured, or null.</summary>
    private async Task<string?> FirstPictureErrorAsync(string sourceId)
    {
        var until = DateTime.UtcNow + FirstPictureWait;
        while (Live.WindowOf(sourceId) is { Error: null } feed && feed.Frames.Sequence == 0 && DateTime.UtcNow < until) await Task.Delay(15);
        return Live.WindowOf(sourceId)?.Error;
    }

    // ------------------------------------------------------------------ Split Screen

    /// <summary>What one half of Split Screen shows: a studio source (such as the slides), or one open window.</summary>
    public sealed record SplitChoice(string? SourceId, WindowInfo? Window);

    /// <summary>The windows chosen for the halves of Split Screen, by source id.</summary>
    private readonly Dictionary<string, (SharedWindow Window, SharedWindowState State)> _splitPins = [];

    /// <summary>The window chosen for a half of Split Screen, also after it was closed; null when none is.</summary>
    public SharedWindow? SplitWindowOf(string sourceId) => _splitPins.TryGetValue(sourceId, out var pin) ? pin.Window : null;

    private WindowInfo? FindSplitWindow(string sourceId)
    {
        if (!_splitPins.TryGetValue(sourceId, out var pin) || pin.State == SharedWindowState.Closed) return null;
        var (state, window) = Windows.Find(pin.Window);
        _splitPins[sourceId] = (window is not null && window.Title != pin.Window.Title ? pin.Window with { Title = window.Title } : pin.Window, state);
        return window;
    }

    private SourceStatus MissingSplitStatus(SourceDefinition source)
    {
        if (!_splitPins.TryGetValue(source.Id, out var pin))
            return Status(source, SourceState.Unassigned, "No window chosen. Click Split Screen to choose one.");
        return Status(source, SourceState.Missing, pin.State switch
        {
            SharedWindowState.VideoCall => "Not shown: that window is the video call now.",
            SharedWindowState.Hidden => $"“{pin.Window.Title}” is not on the screen now.",
            _ => $"“{pin.Window.Title}” was closed. Click Split Screen to choose another window.",
        });
    }

    /// <summary>
    /// The sources the two halves of Split Screen show now, left first; for a chosen window, the source of that half
    /// (see <see cref="SplitWindowOf"/>). Null when the scene has no two halves.
    /// </summary>
    public (string Left, string Right)? SplitSources() =>
        StudioDefaults.SplitHalves(Config) is var (left, right) ? (left.SourceId, right.SourceId) : null;

    /// <summary>
    /// Shows Split Screen with these two halves. A chosen window is shown exactly, never another window of the same
    /// program, and nothing when it closes; a minimized one is restored. Viewers keep the scene before until each
    /// chosen window's first picture is there; if one can't be captured, nothing changes. Built-in engine only: OBS's
    /// scene has the slides and the code editor.
    /// </summary>
    public async Task ShowSplitAsync(SplitChoice left, SplitChoice right)
    {
        if (UsesObs)
            throw new InvalidOperationException("With OBS, Split Screen shows the slides and the code editor. To choose other windows for its halves, switch to the built-in engine in Settings.");
        var scene = Config.FindScene(StudioDefaults.SplitScene) ?? throw new InvalidOperationException("Split Screen is missing in studio.json.");
        if (StudioDefaults.SplitHalves(Config) is not var (leftHalf, rightHalf))
            throw new InvalidOperationException("Split Screen's layout was changed in studio.json, so it has no left and right half to choose.");
        if (left.Window is { } lw && right.Window is { } rw && lw.Handle == rw.Handle)
            throw new InvalidOperationException("Choose two different windows: one window can't be on both halves.");
        if (left.Window is null && right.Window is null && left.SourceId == right.SourceId)
            throw new InvalidOperationException("Choose two different sources for the two halves.");

        var leftId = await PrepareHalfAsync(StudioDefaults.SplitLeft, left);
        var rightId = await PrepareHalfAsync(StudioDefaults.SplitRight, right);
        var before = (Left: leftHalf.SourceId, Right: rightHalf.SourceId);
        // The halves change one after the other: a source may move from one half to the other.
        StudioDefaults.SetSplitHalf(Config, leftHalf, StudioDefaults.SplitLeft);
        StudioDefaults.SetSplitHalf(Config, rightHalf, StudioDefaults.SplitRight);
        StudioDefaults.SetSplitHalf(Config, leftHalf, leftId);
        StudioDefaults.SetSplitHalf(Config, rightHalf, rightId);
        SaveConfig();
        await SyncAsync();

        foreach (var id in new[] { leftId, rightId }.Where(StudioDefaults.IsSplitWindow))
        {
            if (await FirstPictureErrorAsync(id) is not { } error) continue;
            var title = _splitPins[id].Window.Title;
            StudioDefaults.SetSplitHalf(Config, leftHalf, StudioDefaults.SplitLeft);
            StudioDefaults.SetSplitHalf(Config, rightHalf, StudioDefaults.SplitRight);
            StudioDefaults.SetSplitHalf(Config, leftHalf, before.Left);
            StudioDefaults.SetSplitHalf(Config, rightHalf, before.Right);
            _splitPins.Remove(id);
            SaveConfig();
            await SyncAsync();
            throw new InvalidOperationException($"“{title}” can't be shown. {error}");
        }
        await SwitchSceneAsync(scene.Key);
    }

    /// <summary>Gets one half ready: pins its window, or checks its studio source. Returns the source the half shows.</summary>
    private async Task<string> PrepareHalfAsync(string halfSourceId, SplitChoice choice)
    {
        if (choice.Window is { } window)
        {
            var pinned = await PinWindowAsync(window);
            var source = Config.FindSource(halfSourceId) ?? throw new InvalidOperationException("Split Screen's window sources are missing in studio.json. Restart Matsne.");
            if (!source.Enabled) source.Enabled = true;
            _splitPins[halfSourceId] = (pinned, SharedWindowState.Visible);
            return halfSourceId;
        }
        var id = choice.SourceId ?? throw new InvalidOperationException("Choose what each half shows.");
        // The window chosen before for this half stays when it is chosen again.
        if (id == halfSourceId || StudioDefaults.IsSplitWindow(id))
            return _splitPins.ContainsKey(id) ? id : throw new InvalidOperationException("The window chosen before is gone. Choose another one.");
        if (Config.FindSource(id) is not { Kind: SourceKind.Window } chosen || chosen.Adapter == SourceAdapter.ScreenOverlay || StudioDefaults.IsPinned(id))
            throw new InvalidOperationException("That source can't be shown in a half of Split Screen.");
        _splitPins.Remove(halfSourceId);
        return id;
    }

    /// <summary>
    /// Forgets the shared window. If viewers see it, the scene that was on air before comes back first. Returns that
    /// scene, or null when another scene is on air anyway.
    /// </summary>
    public async Task<SceneDefinition?> StopSharingAsync()
    {
        SceneDefinition? back = null;
        if (LiveScene?.Key == StudioDefaults.ShareScene)
        {
            back = Config.FindScene(_sceneBeforeShare ?? "") ?? (UsesObs ? Config.PanelScenes().FirstOrDefault() : null);
            if (back is not null) await PutOnAirAsync(back);
            else TakeOffAir();
        }
        (_shared, SharedState) = (null, null);
        await SyncAsync();
        return back;
    }

    private string MissingWindowText(SourceDefinition source, IReadOnlyList<WindowInfo> snapshot) =>
        source.Match.IsHeldBackByCall(snapshot, Windows)
            ? "Not shown: that window is the video call now. Open the page in another window, or use the clean browser."
            : source.Adapter == SourceAdapter.PowerPointSlideShow ? "The slide show is not running. Start it in PowerPoint with F5."
            : source.Match.CommandLineContains is { Length: > 0 } ? "Not open. Launch starts it with a clean profile of its own."
            : source.Program is { } program ? $"{program.Name} is not open. Click its scene to open it."
            : source.OneWindow ? $"The window of {source.Match.Programs()} that was chosen is not open."
            : $"Not open. Shows {source.Match.Programs()}.";

    /// <summary>What is cut off a window: the source's own crop, plus PowerPoint's black bars around the slide.</summary>
    private (Crop Crop, string? Note) MeasureCrop(SourceDefinition source, WindowInfo window)
    {
        var crop = source.Crop.ToCrop();
        if (source.Adapter != SourceAdapter.PowerPointSlideShow ||
            WindowGeometry.MeasurePowerPointSlide(window.Handle, window.ClassName, source.SlideAspect) is not { } g)
            return (crop, null);
        var m = g.Crop;
        crop = new Crop(m.Left + crop.Left, m.Top + crop.Top, m.Right + crop.Right, m.Bottom + crop.Bottom);
        return (crop, $"slide {g.SlideWidth}x{g.SlideHeight}" +
                      (g.SlideWidth == Config.Canvas.Width && g.SlideHeight == Config.Canvas.Height ? " (1:1, pixel-perfect)" : ""));
    }

    private SourceStatus BuiltInCameraStatus(SourceDefinition source)
    {
        var feed = Live.CameraOf(source.Id);
        var chosen = source.CameraDeviceHint ?? "The first camera";
        if (feed is null) return Status(source, SourceState.Live, $"{chosen}, off until a live scene shows it");
        if (feed.Error is { } error)
        {
            var retry = $" Matsne tries again every {LiveCapture.RetryInterval.TotalSeconds:0} seconds.";
            return error.Contains("connected", StringComparison.OrdinalIgnoreCase)
                ? Status(source, SourceState.Missing, $"{error} Plug it back in, or choose another one in Sources, Manage.{retry}")
                : Status(source, SourceState.Warning, error + retry);
        }
        var name = feed.IsSubstitute ? $"{feed.CameraName} (“{chosen}” is not connected)" : feed.CameraName ?? chosen;
        if (feed.BlurError is { } blurError)
            return Status(source, SourceState.Warning,
                $"{name} is not shown, because the background can't be blurred: {blurError}. Switch Blur off to show the camera without it.");
        var fps = feed.MeasureFps();
        var (width, height) = feed.Frames.Size;
        if (feed.Frames.Sequence == 0) return Status(source, SourceState.Live, $"{name} is starting…");
        return Status(source, SourceState.Live, $"{name}, {width}x{height}{(fps >= 1 ? $", {fps:0} pictures a second" : "")}{(feed.Blur ? ", background blurred" : "")}") with
        {
            CapturedWidth = width, CapturedHeight = height,
        };
    }

    /// <summary>Resizes a source's window so it lands 1:1 in its layout box (no scaling, sharpest text).</summary>
    public async Task<string> FitWindowAsync(string sourceId, string? sceneKey = null)
    {
        var source = Config.FindSource(sourceId) ?? throw new InvalidOperationException("Unknown source.");
        if (source.Adapter == SourceAdapter.ScreenOverlay)
            throw new InvalidOperationException("The annotation layer follows the windows under it automatically; there is nothing to fit.");
        var usage = Config.UsagesOf(sourceId)
            .Where(u => sceneKey is null || u.Scene.Key == sceneKey)
            .OrderByDescending(u => u.Item.Box.W * u.Item.Box.H)
            .Select(u => u.Item.Box)
            .FirstOrDefault() ?? new Box(0, 0, Config.Canvas.Width, Config.Canvas.Height);
        var result = await TryFitWindowAsync(source, usage)
                     ?? throw new InvalidOperationException($"{source.ObsName}: the window is not open.");
        await SyncAsync();
        return result;
    }

    private async Task<string?> TryFitWindowAsync(SourceDefinition source, Box box)
    {
        await Task.Yield();
        var binding = _bindings.GetValueOrDefault(source.Id);
        var window = FindWindow(source, Windows.GetWindows(), binding?.Handle ?? IntPtr.Zero);
        if (window is null) return null;

        if (source.Adapter == SourceAdapter.PowerPointSlideShow)
        {
            if (window.ClassName == WindowGeometry.FullScreenSlideShowClass)
                return "Full-screen slide shows fill the monitor and cannot be resized. For pixel-perfect slides use " +
                       "Slide Show → Set Up Slide Show → Browsed by an individual (window).";

            var g = WindowGeometry.MeasurePowerPointSlide(window.Handle, window.ClassName, source.SlideAspect)
                    ?? throw new InvalidOperationException("Could not measure the slide show window.");
            var (slideW, slideH) = FitAspect(box, source.SlideAspect);
            var (cw, ch) = WindowGeometry.SetClientSize(window.Handle, slideW + g.ExtraWidth, slideH + g.ExtraHeight);
            var after = WindowGeometry.MeasurePowerPointSlide(window.Handle, window.ClassName, source.SlideAspect);
            return $"Slide show window set to {cw}x{ch}; slide is {after?.SlideWidth}x{after?.SlideHeight}.";
        }

        var (w, h) = WindowGeometry.SetClientSize(window.Handle, (int)Math.Round(box.W), (int)Math.Round(box.H));
        return $"{source.ObsName}: window client area set to {w}x{h}.";
    }

    private static (int W, int H) FitAspect(Box box, double aspect) =>
        box.W / box.H > aspect
            ? ((int)Math.Round(box.H * aspect), (int)Math.Round(box.H))
            : ((int)Math.Round(box.W), (int)Math.Round(box.W / aspect));

    /// <summary>Points a source at a specific window and remembers how to find that app again after restarts.</summary>
    public async Task BindSourceToWindowAsync(string sourceId, WindowInfo window, bool matchTitle)
    {
        var source = Config.FindSource(sourceId) ?? throw new InvalidOperationException("Unknown source.");
        if (source.Kind != SourceKind.Window) throw new InvalidOperationException("Only window sources can follow a window.");
        if (source.Id == StudioDefaults.Share) throw new InvalidOperationException("Choose this window with Free share on the main window.");
        if (StudioDefaults.IsSplitWindow(source.Id)) throw new InvalidOperationException("Choose this window by clicking Split Screen on the main window.");
        source.Match = WindowMatchRule.FromWindow(window, matchTitle);
        if (source.OneWindow) source.LastTitle = window.Title;
        // Another program than the one that was given by its file: from now on it is this one.
        if (source.Program?.ExeName.Equals(window.ExeName, StringComparison.OrdinalIgnoreCase) == false) (source.Program, source.ProgramWindow) = (null, null);
        SaveConfig();
        _bindings[source.Id] = new Binding { Initialized = true, Handle = window.Handle };
        if (IsConnected && IsStudioCollectionActive)
        {
            await Api.SetInputSettingsAsync(source.ObsName,
                StudioProvisioner.WindowCaptureSettings(source, ObsWindowString.For(window), source.Fallback));
        }
        await SyncAsync(force: true);
    }

    /// <summary>Adds a new window source and places it full-frame in the given scenes.</summary>
    public async Task<SourceDefinition> AddWindowSourceAsync(string name, WindowInfo window, bool matchTitle, IEnumerable<string> sceneKeys)
    {
        if (Config.Sources.Any(s => s.ObsName.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"A source named \"{name}\" already exists.");

        var source = new SourceDefinition
        {
            ObsName = name,
            Kind = SourceKind.Window,
            Fallback = WindowFallback.ExactTitleOnly,
            Match = WindowMatchRule.FromWindow(window, matchTitle),
            Description = $"Added from {window.ExeName}",
        };
        Config.Sources.Add(source);
        foreach (var key in sceneKeys)
        {
            var scene = Config.FindScene(key);
            scene?.Items.Add(new SceneItemDefinition { SourceId = source.Id, Box = new Box(0, 0, Config.Canvas.Width, Config.Canvas.Height) });
        }
        SaveConfig();
        if (IsConnected && IsStudioCollectionActive) await ApplySourceLayoutAsync(source.Id);
        return source;
    }

    /// <summary>Creates missing OBS items for a source and re-applies its boxes and visibility.</summary>
    public async Task ApplySourceLayoutAsync(string sourceId)
    {
        EnsureStudioActive();
        var source = Config.FindSource(sourceId) ?? throw new InvalidOperationException("Unknown source.");
        var inputs = (await Api.GetInputListAsync()).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var (scene, item) in Config.UsagesOf(sourceId).ToList())
        {
            var items = await Api.GetSceneItemListAsync(scene.ObsName);
            var visible = scene.IsItemVisible(item) && source.Enabled;
            if (item.ObsItemId is null || items.All(i => i.Id != item.ObsItemId))
            {
                if (!inputs.Contains(source.ObsName))
                {
                    var window = FindWindow(source, Windows.GetWindows(), IntPtr.Zero);
                    item.ObsItemId = await Api.CreateInputAsync(scene.ObsName, source.ObsName, StudioProvisioner.InputKind(source),
                        StudioProvisioner.WindowCaptureSettings(source, window is null ? "" : ObsWindowString.For(window), source.Fallback), visible);
                    inputs.Add(source.ObsName);
                }
                else
                {
                    item.ObsItemId = await Api.CreateSceneItemAsync(scene.ObsName, source.ObsName, visible);
                }
            }

            if (item.OverlayOf is null)
                await Api.SetSceneItemBoxAsync(scene.ObsName, item.ObsItemId!.Value, scene.PlacementOf(item), source.Mirror);
            else
                await ParkOverlayAsync(scene.ObsName, item.ObsItemId!.Value);
            await Api.SetSceneItemEnabledAsync(scene.ObsName, item.ObsItemId.Value, visible);
            await Api.SetSceneItemLockedAsync(scene.ObsName, item.ObsItemId.Value, true);
        }

        if (source.Kind == SourceKind.Window && inputs.Contains(source.ObsName))
            await Api.SetInputSettingsAsync(source.ObsName, new Dictionary<string, object> { ["cursor"] = source.CaptureCursor });

        SaveConfig();
        _bindings.Remove(sourceId);
        await SyncAsync(force: true);
    }

    public async Task RenameSourceAsync(string sourceId, string newName)
    {
        var source = Config.FindSource(sourceId) ?? throw new InvalidOperationException("Unknown source.");
        newName = newName.Trim();
        if (newName.Length == 0 || newName == source.ObsName) return;
        if (Config.Sources.Any(s => s.Id != sourceId && s.ObsName.Equals(newName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"A source named \"{newName}\" already exists.");
        if (IsConnected && IsStudioCollectionActive)
        {
            var inputs = await Api.GetInputListAsync();
            if (inputs.Any(i => i.Name == source.ObsName)) await Api.SetInputNameAsync(source.ObsName, newName);
        }
        source.ObsName = newName;
        SaveConfig();
    }

    public async Task SetSourceEnabledAsync(string sourceId, bool enabled)
    {
        var source = Config.FindSource(sourceId) ?? throw new InvalidOperationException("Unknown source.");
        source.Enabled = enabled;
        SaveConfig();
        if (!IsConnected || !IsStudioCollectionActive) return;
        foreach (var (scene, item) in Config.UsagesOf(sourceId))
        {
            if (item.ObsItemId is { } id)
                await Api.SetSceneItemEnabledAsync(scene.ObsName, id, enabled && scene.IsItemVisible(item));
        }
    }

    /// <summary>Removes a source from every scene and from OBS. Built-in sources are kept but unassigned.</summary>
    public async Task RemoveSourceAsync(string sourceId)
    {
        var source = Config.FindSource(sourceId) ?? throw new InvalidOperationException("Unknown source.");
        var builtIn = StudioDefaults.IsReadyMade(sourceId);

        if (IsConnected && IsStudioCollectionActive)
        {
            foreach (var (scene, item) in Config.UsagesOf(sourceId).ToList())
            {
                if (item.ObsItemId is { } id)
                {
                    try { await Api.RemoveSceneItemAsync(scene.ObsName, id); } catch (ObsRequestException) { }
                }
                item.ObsItemId = null;
            }
            var inputs = await Api.GetInputListAsync();
            if (inputs.Any(i => i.Name == source.ObsName)) await Api.RemoveInputAsync(source.ObsName);
        }

        if (builtIn)
        {
            // Keep the scene slot so "Set up studio" can recreate it; just forget the window.
            source.Match = new WindowMatchRule();
            if (sourceId == StudioDefaults.Share) (_shared, SharedState) = (null, null);
            _splitPins.Remove(sourceId);
        }
        else
        {
            foreach (var scene in Config.Scenes) scene.Items.RemoveAll(i => i.SourceId == sourceId);
            Config.Sources.Remove(source);
        }
        _bindings.Remove(sourceId);
        Live.StopWindow(sourceId);
        Live.StopCamera(sourceId);
        SaveConfig();
    }

    public async Task SetItemBoxAsync(string sceneKey, SceneItemDefinition item, Box box)
    {
        var scene = Config.FindScene(sceneKey) ?? throw new InvalidOperationException("Unknown scene.");
        item.Box = box;
        SaveConfig();
        if (IsConnected && IsStudioCollectionActive && item.ObsItemId is { } id)
            await Api.SetSceneItemBoxAsync(scene.ObsName, id, scene.PlacementOf(item), Config.FindSource(item.SourceId)?.Mirror == true);
    }

    // ------------------------------------------------------------------ cameras

    /// <summary>
    /// Puts the camera corner of every scene at one place and size, live and remembered. One corner for the whole
    /// studio: viewers find the teacher where they were in the scene before.
    /// </summary>
    /// <param name="byHand">
    /// Put there with the mouse: in the live scene it stays exactly there. In a scene the user does not see now, it still
    /// makes room for a small picture it would cover.
    /// </param>
    /// <param name="seenIn">The scene the user put it down in; the live one when left out.</param>
    public async Task SetCameraCornersAsync(Box box, bool byHand = false, SceneDefinition? seenIn = null)
    {
        foreach (var (scene, corner) in Config.Scenes.SelectMany(s => s.Items.Where(i => i.CameraCorner).Select(i => (s, i))).ToList())
        {
            var exactly = byHand && ReferenceEquals(scene, seenIn ?? LiveScene);
            if (corner.Box == box && corner.PlacedByHand == exactly) continue;
            (corner.Box, corner.PlacedByHand) = (box, exactly);
            if (IsConnected && IsStudioCollectionActive && corner.ObsItemId is { } id)
                await Api.SetSceneItemBoxAsync(scene.ObsName, id, scene.PlacementOf(corner), Config.FindSource(corner.SourceId)?.Mirror == true);
        }
        SaveConfig();
    }

    /// <summary>The corner as it is now: the live scene's, else the first scene's that has one.</summary>
    public Box? CameraCorner => (LiveScene?.Items.FirstOrDefault(i => i.CameraCorner) ??
                                 Config.Scenes.SelectMany(s => s.Items).FirstOrDefault(i => i.CameraCorner))?.Box;

    public sealed record CameraDevice(string Name, bool Connected, bool Selected);

    /// <summary>Cameras OBS can use for this camera source (OBS's own virtual camera excluded), and which one is selected.</summary>
    public Task<IReadOnlyList<CameraDevice>> GetCameraDevicesAsync(string sourceId) => RunLockedAsync(async () =>
    {
        var source = CameraSource(sourceId);
        if (!UsesObs) return await BuiltInCameraDevicesAsync(source);
        EnsureStudioActive();
        var current = await CurrentCameraIdAsync(source);
        var devices = await CameraDeviceItemsAsync(source, refresh: true);
        return (IReadOnlyList<CameraDevice>)devices.Select(d => new CameraDevice(d.Name, d.Enabled, d.Value == current)).ToList();
    });

    /// <summary>
    /// Switches a camera source to the connected camera whose name contains <paramref name="deviceName"/> and
    /// remembers it, so Set up studio picks the same camera. Returns a one-line report.
    /// </summary>
    public Task<string> SetCameraDeviceAsync(string sourceId, string deviceName) => RunLockedAsync(async () =>
    {
        var source = CameraSource(sourceId);
        if (!UsesObs) return await SetBuiltInCameraAsync(source, deviceName);
        EnsureStudioActive();
        var devices = await CameraDeviceItemsAsync(source, refresh: true);
        var device = devices.FirstOrDefault(d => d.Enabled && d.Name.Equals(deviceName, StringComparison.OrdinalIgnoreCase))
                     ?? devices.FirstOrDefault(d => d.Enabled && d.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase));
        if (device is null)
        {
            var connected = devices.Where(d => d.Enabled).Select(d => d.Name).ToList();
            throw new InvalidOperationException($"No connected camera matches “{deviceName}”. " +
                (connected.Count == 0 ? "No camera is connected." : "Connected: " + string.Join(", ", connected) + "."));
        }
        source.CameraDeviceHint = device.Name;
        SaveConfig();
        var report = await StudioProvisioner.ConfigureCameraAsync(Api, source);
        _cameraDevices.Remove(source.ObsName);
        return report;
    });

    /// <summary>The cameras Windows offers to desktop apps (virtual cameras left out), and which one is chosen.</summary>
    private static async Task<IReadOnlyList<CameraDevice>> BuiltInCameraDevicesAsync(SourceDefinition source)
    {
        var cameras = (await CameraCapture.ListAsync()).Where(c => !CameraCapture.IsVirtual(c.Name)).ToList();
        var hint = source.CameraDeviceHint;
        var chosen = string.IsNullOrWhiteSpace(hint) ? null
            : cameras.FirstOrDefault(c => c.Name.Equals(hint, StringComparison.OrdinalIgnoreCase)) ??
              cameras.FirstOrDefault(c => c.Name.Contains(hint, StringComparison.OrdinalIgnoreCase));
        var devices = cameras.Select(c => new CameraDevice(c.Name, true, c == chosen)).ToList();
        if (!string.IsNullOrWhiteSpace(hint) && chosen is null) devices.Add(new CameraDevice(hint, false, true));
        return devices;
    }

    private async Task<string> SetBuiltInCameraAsync(SourceDefinition source, string deviceName)
    {
        var cameras = (await CameraCapture.ListAsync()).Where(c => !CameraCapture.IsVirtual(c.Name)).ToList();
        var camera = cameras.FirstOrDefault(c => c.Name.Equals(deviceName, StringComparison.OrdinalIgnoreCase)) ??
                     cameras.FirstOrDefault(c => c.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase));
        if (camera is null)
            throw new InvalidOperationException($"No connected camera matches “{deviceName}”. " +
                (cameras.Count == 0 ? "No camera is connected." : "Connected: " + string.Join(", ", cameras.Select(c => c.Name)) + "."));
        source.CameraDeviceHint = camera.Name;
        SaveConfig();
        UpdateOnAir();
        var onAir = LiveScene is { } scene && scene.Items.Any(i => i.SourceId == source.Id && scene.IsItemVisible(i));
        return $"{source.ObsName}: {camera.Name}" + (onAir ? " (live now; the camera needs a second to start)." : ". It turns on when a scene shows it.");
    }

    /// <summary>Shown when the built-in engine cannot blur because NVIDIA's runtime is missing.</summary>
    public const string BuiltInBlurUnavailable =
        "Background blur needs an NVIDIA RTX card and NVIDIA's free Video Effects runtime, which is not installed. Get it from " +
        "nvidia.com/broadcast-sdk-resources (the Video Effects installer for your card), then restart Matsne.";

    /// <summary>Whether NVIDIA's background blur can be used: its runtime is installed (built-in engine), or OBS has the filter.</summary>
    public async Task<bool> IsBackgroundBlurAvailableAsync()
    {
        if (!UsesObs) return BackgroundBlur.IsInstalled;
        _filterKinds ??= await Api.GetSourceFilterKindListAsync();
        return _filterKinds.Contains(StudioProvisioner.BackgroundBlurFilterKind);
    }

    /// <summary>Turns the camera's background blur on or off, live and remembered.</summary>
    public Task<string> SetBackgroundBlurAsync(string sourceId, bool on) => RunLockedAsync(async () =>
    {
        var source = CameraSource(sourceId);
        if (!UsesObs)
        {
            if (on && !BackgroundBlur.IsInstalled) throw new InvalidOperationException(BuiltInBlurUnavailable);
            source.BackgroundBlur = on;
            SaveConfig();
            UpdateOnAir();
            return $"{source.ObsName}: background blur {(on ? "on (it needs a second or two to start)" : "off")}.";
        }
        EnsureStudioActive();
        if (on && !await IsBackgroundBlurAvailableAsync())
            throw new InvalidOperationException(StudioProvisioner.BackgroundBlurUnavailable);
        source.BackgroundBlur = on;
        await StudioProvisioner.ApplyBackgroundBlurAsync(Api, source);
        SaveConfig();
        return $"{source.ObsName}: background blur {(on ? "on" : "off")}.";
    });

    private async Task<SourceStatus> SyncCameraAsync(SourceDefinition source, bool force)
    {
        var current = await CurrentCameraIdAsync(source);
        var devices = await CameraDeviceItemsAsync(source, refresh: force);
        var selected = devices.FirstOrDefault(d => d.Value == current);
        if (selected is { Enabled: true })
            return await CameraPictureStatusAsync(source, selected.Name, current);

        _cameraNoPicture.Remove(source.ObsName);
        var connected = devices.Where(d => d.Enabled).Select(d => d.Name).ToList();
        var available = connected.Count == 0 ? "no camera is connected" : "connected: " + string.Join(", ", connected);
        var name = selected?.Name ?? CameraNameFromId(current);
        return Status(source, SourceState.Missing, name.Length == 0
            ? $"No camera chosen yet. Choose one in Sources, Manage ({available})."
            : $"“{name}” is not connected. Choose another camera in Sources, Manage ({available}).");
    }

    /// <summary>
    /// A connected camera can still give no picture: Windows lets one app at a time use a webcam, and OBS does not
    /// retry when the camera was busy. While the camera is shown without a picture, re-open it every few seconds,
    /// so it appears as soon as the other app lets go.
    /// </summary>
    private async Task<SourceStatus> CameraPictureStatusAsync(SourceDefinition source, string deviceName, string deviceId)
    {
        var (_, showing) = await Api.GetSourceActiveAsync(source.ObsName);
        if (!showing)
        {
            _cameraNoPicture.Remove(source.ObsName);
            return Status(source, SourceState.Live, $"{deviceName}, off until a live scene shows it");
        }

        // The source size is the same in every scene; any scene item of the camera reports it.
        var (scene, item) = Config.UsagesOf(source.Id).FirstOrDefault(u => u.Item.ObsItemId is not null);
        var info = scene is null ? null
            : (await Api.GetSceneItemListAsync(scene.ObsName)).FirstOrDefault(i => i.Id == item.ObsItemId);
        if (info is { SourceWidth: > 0, SourceHeight: > 0 })
        {
            _cameraNoPicture.Remove(source.ObsName);
            var blur = source.BackgroundBlur ? ", background blurred" : "";
            return Status(source, SourceState.Live, $"{deviceName}, {info.SourceWidth:0}x{info.SourceHeight:0}{blur}") with
            {
                CapturedWidth = (int)info.SourceWidth, CapturedHeight = (int)info.SourceHeight,
            };
        }

        var now = DateTime.UtcNow;
        if (!_cameraNoPicture.TryGetValue(source.ObsName, out var state))
            _cameraNoPicture[source.ObsName] = state = (now, now);
        if (now - state.Since < CameraStartGrace)
            return Status(source, SourceState.Live, $"{deviceName} is starting…");

        if (now - state.LastRetry >= CameraRetryInterval)
        {
            // Writing the device again makes OBS close and re-open the camera.
            await Api.SetInputSettingsAsync(source.ObsName, new Dictionary<string, object> { ["video_device_id"] = deviceId });
            _cameraNoPicture[source.ObsName] = (state.Since, now);
        }
        return Status(source, SourceState.Warning,
            $"{deviceName} gives no picture. Another app is probably using it (Windows Camera, Meet, WhatsApp…). " +
            "Close it there; Matsne tries again every 10 seconds.");
    }

    private SourceDefinition CameraSource(string sourceId)
    {
        var source = Config.FindSource(sourceId) ?? throw new InvalidOperationException("Unknown source.");
        return source.Kind == SourceKind.Camera ? source : throw new InvalidOperationException($"{source.ObsName} is not a camera.");
    }

    private async Task<string> CurrentCameraIdAsync(SourceDefinition source)
    {
        var settings = await Api.GetInputSettingsAsync(source.ObsName);
        return settings.TryGetProperty("video_device_id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() ?? "" : "";
    }

    /// <summary>OBS lists a configured but unplugged camera as a disabled item; connected cameras are enabled.</summary>
    private async Task<IReadOnlyList<PropertyItem>> CameraDeviceItemsAsync(SourceDefinition source, bool refresh)
    {
        if (!refresh && _cameraDevices.TryGetValue(source.ObsName, out var cached) && DateTime.UtcNow - cached.At < CameraListLifetime)
            return cached.Devices;
        var devices = (await Api.GetPropertyItemsAsync(source.ObsName, "video_device_id"))
            .Where(d => !string.IsNullOrEmpty(d.Value) && !StudioProvisioner.IsVirtualCamera(d)).ToList();
        _cameraDevices[source.ObsName] = (DateTime.UtcNow, devices);
        return devices;
    }

    /// <summary>OBS stores a camera as "name:device-path", with ':' and '#' in the name escaped as #3A and #22.</summary>
    private static string CameraNameFromId(string id)
    {
        var colon = id.IndexOf(':');
        return (colon < 0 ? id : id[..colon]).Replace("#3A", ":").Replace("#22", "#");
    }

    /// <summary>Flips a camera left-right (or back) in every scene that shows it. Saved, and applied live if OBS is connected.</summary>
    public async Task SetSourceMirrorAsync(string sourceId, bool mirror)
    {
        var source = Config.FindSource(sourceId) ?? throw new InvalidOperationException("Unknown source.");
        if (source.Kind != SourceKind.Camera) throw new InvalidOperationException("Only cameras can be mirrored.");
        source.Mirror = mirror;
        SaveConfig();
        if (!IsConnected || !IsStudioCollectionActive) return;
        foreach (var (scene, item) in Config.UsagesOf(sourceId))
        {
            if (item.ObsItemId is { } id)
                await Api.SetSceneItemBoxAsync(scene.ObsName, id, scene.PlacementOf(item), mirror);
        }
    }

    // ------------------------------------------------------------------ output

    /// <summary>
    /// Opens OBS's windowed projector of the program output and sizes it to exactly 1920x1080 client pixels,
    /// so Google Meet ("Present → A window") receives the canvas 1:1.
    /// </summary>
    public async Task<string> OpenProjectorAsync()
    {
        var before = FindProjectorWindows().Select(w => w.Handle).ToHashSet();
        await Api.OpenProgramProjectorAsync();

        WindowInfo? projector = null;
        for (var i = 0; i < 30 && projector is null; i++)
        {
            await Task.Delay(100);
            projector = FindProjectorWindows().FirstOrDefault(w => !before.Contains(w.Handle));
        }
        projector ??= FindProjectorWindows().FirstOrDefault();
        if (projector is null) return "Projector opened. Resize it so it is not minimized, then share it in Meet.";

        return await SizeProjectorAsync(projector);
    }

    /// <summary>Re-applies the exact 1920x1080 size (and the chosen screen) to an already open projector.</summary>
    public async Task<string> SnapProjectorAsync()
    {
        var projector = FindProjectorWindows().FirstOrDefault()
                        ?? throw new InvalidOperationException("No OBS program projector is open. Use Open audience view first.");
        return await SizeProjectorAsync(projector);
    }

    /// <summary>The screen chosen for the audience window, if it is connected.</summary>
    public MonitorInfo? OutputMonitor => DisplayMonitors.Find(Config.OutputMonitor);

    private Task<string> SizeProjectorAsync(WindowInfo projector) => PlaceStudentWindowAsync(projector.Handle, projector.Title);

    /// <summary>
    /// Moves an audience window (the audience view or OBS's projector) onto the chosen screen, top right, with a
    /// client area of exactly the canvas size, so Google Meet receives the picture 1:1. Returns a one-line report.
    /// </summary>
    public async Task<string> PlaceStudentWindowAsync(IntPtr handle, string title)
    {
        var monitor = OutputMonitor;
        if (monitor is not null && !monitor.Bounds.Contains(WindowGeometry.GetWindowRect(handle).Center))
        {
            // Onto the chosen screen first: a screen with other scaling makes the window resize as it arrives.
            WindowGeometry.MoveTo(handle, monitor.WorkArea.X, monitor.WorkArea.Y);
            await Task.Delay(200);
        }
        var (w, h) = WindowGeometry.SetClientSize(handle, Config.Canvas.Width, Config.Canvas.Height);
        WindowGeometry.MoveToTopRight(handle);
        var where = monitor is null ? "" : $" on {monitor.Name}";
        var fits = w == Config.Canvas.Width && h == Config.Canvas.Height
            ? ""
            : $" (not {Config.Canvas.Width}x{Config.Canvas.Height}: the screen is too small for it; choose a larger one in the setup guide)";
        return $"The audience view is open at {w}x{h}{where}{fits}. In Meet choose Present now, A window, then “{title}”.";
    }

    public IReadOnlyList<WindowInfo> FindProjectorWindows() =>
        Windows.GetWindows(includeExcluded: true)
            .Where(w => w.ExeName.Equals("obs64.exe", StringComparison.OrdinalIgnoreCase) &&
                        w.Title.Contains("Projector", StringComparison.OrdinalIgnoreCase) &&
                        !w.Title.Contains("Preview", StringComparison.OrdinalIgnoreCase) &&
                        !w.Title.Contains("Multiview", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(w => w.Title.Contains("Program", StringComparison.OrdinalIgnoreCase))
            .ToList();

    public async Task<byte[]?> GetProgramPreviewAsync(int width)
    {
        if (!IsConnected || string.IsNullOrEmpty(CurrentProgramScene)) return null;
        return await Api.GetSourceScreenshotAsync(CurrentProgramScene, width, "jpg", 75);
    }

    /// <summary>A picture of one source on its own (a camera shows a picture only while a live scene shows it).</summary>
    public async Task<byte[]?> GetSourcePreviewAsync(string sourceId, int width)
    {
        if (!IsConnected || !IsStudioCollectionActive || Config.FindSource(sourceId) is not { } source) return null;
        return await Api.GetSourceScreenshotAsync(source.ObsName, width, "jpg", 75);
    }

    /// <summary>The studio's camera (the first camera source), or null when it has none.</summary>
    public SourceDefinition? MainCamera =>
        Config.FindSource(StudioDefaults.Camera) is { Kind: SourceKind.Camera } camera
            ? camera
            : Config.Sources.FirstOrDefault(s => s.Kind == SourceKind.Camera);

    /// <summary>
    /// The scene that shows a camera largest without a switch, so it can be looked at while it is chosen; null when
    /// every scene shows it only in its switchable corner (the default).
    /// </summary>
    public SceneDefinition? SceneShowingLargest(string sourceId) =>
        Config.Scenes
            .SelectMany(s => s.Items.Where(i => i.SourceId == sourceId && !i.CameraCorner && s.IsItemVisible(i)).Select(i => (s, i)))
            .OrderByDescending(u => u.i.Box.W * u.i.Box.H)
            .Select(u => u.s)
            .FirstOrDefault();

    /// <summary>The scene whose camera corner shows a camera: the live scene if it has one, otherwise the first that does.</summary>
    public SceneDefinition? SceneWithCorner(string sourceId)
    {
        bool HasCorner(SceneDefinition scene) => scene.Items.Any(i => i.CameraCorner && i.SourceId == sourceId);
        var live = Config.Scenes.FirstOrDefault(s => s.ObsName == CurrentProgramScene);
        return live is not null && HasCorner(live) ? live : Config.Scenes.FirstOrDefault(HasCorner);
    }

    /// <summary>Starts the dedicated demo browser (own profile: no personal tabs, history or sign-ins).</summary>
    public string LaunchDemoBrowser()
    {
        var settings = Config.DemoBrowser;
        var browser = new[]
        {
            settings.BrowserPath,
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        }.FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("No Edge or Chrome installation found. Set the browser path in Settings.");

        // Until 2.12 the folder had the program's first name; a profile that is there goes on being used, with what is saved in it.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var earlier = Path.Combine(local, "TeachingStudio", settings.ProfileFolderName);
        var profile = Directory.Exists(earlier) ? earlier : Path.Combine(local, "Matsne", settings.ProfileFolderName);
        Directory.CreateDirectory(profile);

        var start = new ProcessStartInfo(browser) { UseShellExecute = false };
        start.ArgumentList.Add($"--user-data-dir={profile}");
        start.ArgumentList.Add("--no-first-run");
        start.ArgumentList.Add("--no-default-browser-check");
        start.ArgumentList.Add("--disable-notifications");
        start.ArgumentList.Add("--window-size=1920,1080");
        start.ArgumentList.Add(settings.AppMode ? $"--app={settings.StartUrl}" : settings.StartUrl);
        Process.Start(start);
        return $"The clean browser started with its own profile ({Path.GetFileName(browser)}).";
    }

    public async ValueTask DisposeAsync()
    {
        Live.Dispose();
        await Client.DisposeAsync();
    }

    // ------------------------------------------------------------------ annotation overlays

    /// <summary>
    /// Keeps every screen-overlay item (LiveDraw) exactly on top of the window item it covers: crops the drawing
    /// layer to the on-screen rectangle that the covered item shows, and gives it the same scale and position on
    /// the canvas. Ink drawn over the slide on screen therefore lands on the same spot of the slide for viewers.
    /// </summary>
    private async Task SyncOverlaysAsync(bool force)
    {
        foreach (var overlay in Config.Sources.Where(s => s.Adapter == SourceAdapter.ScreenOverlay && s.Kind == SourceKind.Window).ToList())
        {
            var layerWindow = overlay.Enabled ? _bindings.GetValueOrDefault(overlay.Id)?.Window : null;
            var layer = layerWindow is null ? null : WindowGeometry.GetClientScreenRect(layerWindow.Handle);
            foreach (var (scene, item) in Config.UsagesOf(overlay.Id).ToList())
            {
                if (item.ObsItemId is not { } id) continue;
                var placement = item.OverlayOf is null ? Hidden : ComputeOverlay(scene, item, layer);
                var key = (scene.Key, id);
                if (!force && _overlays.TryGetValue(key, out var last) && last == placement) continue;
                await Api.SetSceneItemPlacementAsync(scene.ObsName, id, placement.X, placement.Y, placement.Scale, placement.Crop);
                _overlays[key] = placement;
            }
        }
    }

    private OverlayPlacement ComputeOverlay(SceneDefinition scene, SceneItemDefinition item, ScreenRect? layer)
    {
        if (layer is not { } l) return Hidden;
        var targetItem = scene.Items.FirstOrDefault(i => i.SourceId == item.OverlayOf && i.OverlayOf is null && i.Variant == item.Variant);
        var target = _bindings.GetValueOrDefault(item.OverlayOf!);
        if (targetItem is null || target?.Window is not { IsMinimized: false } window || target.AppliedCrop is not { } crop) return Hidden;
        if (Config.FindSource(item.OverlayOf!) is not { Enabled: true }) return Hidden;
        if (WindowGeometry.GetClientScreenRect(window.Handle) is not { } client) return Hidden;

        // On-screen rectangle of exactly what the covered item shows (its window's client area minus its crop).
        var shown = new ScreenRect(client.X + crop.Left, client.Y + crop.Top,
            client.Width - crop.Left - crop.Right, client.Height - crop.Top - crop.Bottom);
        if (shown.Width <= 0 || shown.Height <= 0 || shown.Intersect(l) is not { } visible) return Hidden;

        // Same maths OBS uses for "scale to inner bounds", centred in the box.
        var box = targetItem.Box;
        var scale = Math.Min(box.W / shown.Width, box.H / shown.Height);
        var originX = box.X + (box.W - shown.Width * scale) / 2;
        var originY = box.Y + (box.H - shown.Height * scale) / 2;
        return new OverlayPlacement(
            Math.Round(originX + (visible.X - shown.X) * scale, 3),
            Math.Round(originY + (visible.Y - shown.Y) * scale, 3),
            Math.Round(scale, 6),
            new Crop(visible.X - l.X, visible.Y - l.Y, l.Right - visible.Right, l.Bottom - visible.Bottom));
    }

    private Task ParkOverlayAsync(string sceneName, int itemId) =>
        Api.SetSceneItemPlacementAsync(sceneName, itemId, Hidden.X, Hidden.Y, Hidden.Scale, Hidden.Crop);

    private void ResetTracking()
    {
        _bindings.Clear();
        _overlays.Clear();
    }

    // ------------------------------------------------------------------ helpers

    private void EnsureStudioActive()
    {
        if (!IsConnected) throw new InvalidOperationException("Not connected to OBS.");
        if (!IsStudioCollectionActive)
            throw new InvalidOperationException($"OBS is using the \"{CurrentSceneCollection}\" scene collection. Click Set up studio first.");
    }

    private static SourceStatus Status(SourceDefinition s, SourceState state, string detail) =>
        new(s.Id, s.ObsName, s.Kind, state, detail, null);

    private IReadOnlyList<SourceStatus> Publish(List<SourceStatus> statuses)
    {
        LastStatuses = statuses;
        return statuses;
    }

    private async Task<T> RunLockedAsync<T>(Func<Task<T>> action)
    {
        await _syncLock.WaitAsync();
        try { return await action(); }
        finally { _syncLock.Release(); }
    }
}
