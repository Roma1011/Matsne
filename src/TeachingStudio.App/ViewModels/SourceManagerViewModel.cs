using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// Source management: discover application windows, point sources at them, add/rename/enable/remove
/// sources, edit crops and the position/size of each source in every scene.
/// </summary>
public sealed class SourceManagerViewModel : ObservableObject
{
    private static readonly HashSet<string> BrowserExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge.exe", "chrome.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe",
    };

    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private SourceEditorViewModel? _selected;
    private WindowCandidateViewModel? _selectedWindow;
    private bool _matchTitle;
    private string _newName = "";
    private string? _windowHint;

    public SourceManagerViewModel(MainViewModel main)
    {
        _main = main;
        _studio = main.Studio;

        RefreshWindowsCommand = new RelayCommand(RefreshWindows);
        BindWindowCommand = new AsyncCommand(BindWindowAsync, _main.OnError, () => Selected?.CanChooseWindow == true && SelectedWindow is not null);
        AddSourceCommand = new AsyncCommand(AddSourceAsync, _main.OnError,
            () => SelectedWindow is not null && !string.IsNullOrWhiteSpace(NewName) && SceneChoices.Any(c => c.IsChecked));
        RenameCommand = new AsyncCommand(() => Selected is null ? Task.CompletedTask : RenameAsync(Selected), _main.OnError, () => Selected is not null);
        ApplyCaptureCommand = new AsyncCommand(ApplyCaptureAsync, _main.OnError, () => Selected?.IsWindowSource == true);
        ApplyBoxCommand = new AsyncCommand(p => ApplyBoxAsync((UsageViewModel)p!), _main.OnError);
        FullFrameCommand = new AsyncCommand(p => FullFrameAsync((UsageViewModel)p!), _main.OnError);
        FitCommand = new AsyncCommand(FitAsync, _main.OnError, () => Selected is { IsWindowSource: true, IsOverlay: false } && _studio.IsReady);
        RemoveCommand = new AsyncCommand(RemoveAsync, _main.OnError, () => Selected is not null);
        RefreshCamerasCommand = new AsyncCommand(LoadCameraDevicesAsync, _main.OnError);

        Reload();
        RefreshWindows();
        _studio.LayoutChanged += OnLayoutChanged;
    }

    /// <summary>The window was closed.</summary>
    public void Close() => _studio.LayoutChanged -= OnLayoutChanged;

    /// <summary>Asks before something is removed; tests answer it themselves.</summary>
    internal Func<string, bool> AskToRemove { get; set; } = question =>
        MessageBox.Show(question, "Remove source", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

    public ObservableCollection<SourceEditorViewModel> Sources { get; } = [];
    public ObservableCollection<WindowCandidateViewModel> Windows { get; } = [];
    public ObservableCollection<SceneChoiceViewModel> SceneChoices { get; } = [];
    public bool HasNoScenes => SceneChoices.Count == 0;
    public IReadOnlyList<FallbackOption> FallbackOptions { get; } =
    [
        new(WindowFallback.ExactTitleOnly, "Show nothing"),
        new(WindowFallback.SameExecutable, "Follow the same program"),
        new(WindowFallback.SameClass, "Follow the same kind of window"),
    ];

    public SourceEditorViewModel? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    public WindowCandidateViewModel? SelectedWindow
    {
        get => _selectedWindow;
        set
        {
            if (!Set(ref _selectedWindow, value)) return;
            WindowHint = value is null ? null
                : BrowserExecutables.Contains(value.Window.ExeName)
                    ? "Browser windows show their tab strip and address bar. The clean browser has a profile of its own, so your tabs can never appear there."
                    : value.Window.IsMinimized ? "This window is minimized. Restore it before you start: minimized windows cannot be shown." : null;
            if (value is not null && string.IsNullOrWhiteSpace(NewName))
                NewName = SuggestName(value.Window);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool MatchTitle { get => _matchTitle; set => Set(ref _matchTitle, value); }
    public string NewName { get => _newName; set { if (Set(ref _newName, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string? WindowHint { get => _windowHint; private set => Set(ref _windowHint, value); }

    public ICommand RefreshWindowsCommand { get; }
    public ICommand BindWindowCommand { get; }
    public ICommand AddSourceCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand ApplyCaptureCommand { get; }
    public ICommand ApplyBoxCommand { get; }
    public ICommand FullFrameCommand { get; }
    public ICommand FitCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand RefreshCamerasCommand { get; }

    // ------------------------------------------------------------------ loading

    /// <summary>Ready-made ones that no scene shows are only there to be used later.</summary>
    private List<SourceDefinition> Shown()
    {
        var used = _studio.Config.UsedSources().ToHashSet();
        return [.. _studio.Config.Sources.Where(s => used.Contains(s) || !StudioDefaults.IsReadyMade(s.Id))];
    }

    /// <summary>A scene came or went while this window is open, by an AI assistant for example: so did what it shows.</summary>
    private void OnLayoutChanged()
    {
        if (!Sources.Select(s => s.Id).SequenceEqual(Shown().Select(s => s.Id))) Reload();
    }

    private void Reload(string? selectId = null)
    {
        selectId ??= Selected?.Id;
        Sources.Clear();
        foreach (var source in Shown())
            Sources.Add(new SourceEditorViewModel(source, _studio.Config, SetEnabledAsync, SetMirrorAsync, SetCameraAsync, SetBlurAsync));
        Selected = Sources.FirstOrDefault(s => s.Id == selectId) ?? Sources.FirstOrDefault(s => s.CanChooseWindow) ?? Sources.FirstOrDefault();
        _ = LoadCameraDevicesAsync();

        SceneChoices.Clear();
        // Free share shows one window and nothing else, so no source can be added to it.
        foreach (var scene in _studio.Config.PanelScenes())
            SceneChoices.Add(new SceneChoiceViewModel(scene.Key, scene.DisplayName) { IsChecked = scene.Key == "fullscreen" });
        OnPropertyChanged(nameof(HasNoScenes));
    }

    private void RefreshWindows()
    {
        var keep = SelectedWindow?.Window.Handle;
        Windows.Clear();
        foreach (var w in _studio.Windows.GetWindows().Where(w => w.ClientWidth > 0 && w.ClientHeight > 0 && !VideoCallWindows.IsCall(w) &&
                                                              !_studio.Windows.IsOwnLayer(w.Handle)))
            Windows.Add(new WindowCandidateViewModel(w));
        SelectedWindow = Windows.FirstOrDefault(w => w.Window.Handle == keep);
    }

    private static string SuggestName(WindowInfo w)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(w.ExeName);
        return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name.ToLowerInvariant()) + " Window";
    }

    private void Done(string message, string? selectId = null)
    {
        _main.Log(message, LogLevel.Success);
        Reload(selectId);
        _main.ConfigChanged();
    }

    // ------------------------------------------------------------------ actions

    private async Task BindWindowAsync()
    {
        if (Selected is null || SelectedWindow is null) return;
        await _studio.BindSourceToWindowAsync(Selected.Id, SelectedWindow.Window, MatchTitle);
        Done($"{Selected.Name} now follows {SelectedWindow.Program}{(MatchTitle ? ", only with this title" : "")}.");
    }

    private async Task AddSourceAsync()
    {
        if (SelectedWindow is null) return;
        var scenes = SceneChoices.Where(c => c.IsChecked).Select(c => c.Key).ToList();
        var source = await _studio.AddWindowSourceAsync(NewName.Trim(), SelectedWindow.Window, MatchTitle, scenes);
        NewName = "";
        Done($"Added source {source.ObsName} to {string.Join(", ", SceneChoices.Where(c => c.IsChecked).Select(c => c.Name))}." +
             (!_studio.UsesObs || (_studio.IsConnected && _studio.IsStudioCollectionActive) ? "" : " It is created in OBS the next time you run Set up studio."), source.Id);
    }

    private async Task RenameAsync(SourceEditorViewModel editor)
    {
        var old = editor.Source.ObsName;
        await _studio.RenameSourceAsync(editor.Id, editor.Name);
        Done($"{old} is now called {editor.Source.ObsName}.", editor.Id);
    }

    private async Task SetEnabledAsync(SourceEditorViewModel editor, bool enabled)
    {
        try
        {
            await _studio.SetSourceEnabledAsync(editor.Id, enabled);
            _main.Log($"{editor.Source.ObsName} {(enabled ? "enabled" : "disabled")}.");
            _main.ConfigChanged();
        }
        catch (Exception ex)
        {
            _main.OnError(ex);
        }
    }

    /// <summary>
    /// Fills the camera list of every camera source (cameras plugged in or out since last time included): from Windows
    /// with the built-in engine, from OBS otherwise.
    /// </summary>
    private async Task LoadCameraDevicesAsync()
    {
        foreach (var editor in Sources.Where(s => s.IsCamera).ToList())
        {
            if (!_studio.IsReady)
            {
                editor.LoadCameraDevices([], "Connect to OBS (with Matsne's scene collection) to choose a camera.");
                continue;
            }
            try
            {
                editor.BlurNote = await _studio.IsBackgroundBlurAvailableAsync() ? null
                    : _studio.UsesObs ? StudioProvisioner.BackgroundBlurUnavailable : StudioController.BuiltInBlurUnavailable;
                var devices = await _studio.GetCameraDevicesAsync(editor.Id);
                var current = devices.FirstOrDefault(d => d.Selected);
                editor.LoadCameraDevices(devices.Select(d => new CameraDeviceOption(d.Name, d.Connected, d.Selected)).ToList(),
                    devices.Count == 0 ? (_studio.UsesObs ? "OBS sees no camera." : "Windows offers no camera to desktop apps.") + " Plug one in and click Refresh."
                    : current is null ? "No camera selected yet. Choose one above."
                    : !current.Connected ? $"“{current.Name}” is not connected. Choose another camera above, or plug it back in and click Refresh."
                    : null);
            }
            catch (Exception ex)
            {
                editor.LoadCameraDevices([], "Could not list cameras: " + ex.Message);
            }
        }
    }

    private async Task SetCameraAsync(SourceEditorViewModel editor, CameraDeviceOption device)
    {
        try
        {
            if (!device.Connected)
                throw new InvalidOperationException($"“{device.Name}” is not connected. Plug it in and click Refresh, or choose another camera.");
            var report = await _studio.SetCameraDeviceAsync(editor.Id, device.Name);
            Done(report, editor.Id);
        }
        catch (Exception ex)
        {
            _main.OnError(ex);
            await LoadCameraDevicesAsync();
        }
    }

    private async Task SetBlurAsync(SourceEditorViewModel editor, bool on)
    {
        try
        {
            _main.Log(await _studio.SetBackgroundBlurAsync(editor.Id, on), LogLevel.Success);
            _main.ConfigChanged();
        }
        catch (Exception ex)
        {
            _main.OnError(ex);
            editor.ResetBackgroundBlur();
        }
    }

    private async Task SetMirrorAsync(SourceEditorViewModel editor, bool mirror)
    {
        try
        {
            await _studio.SetSourceMirrorAsync(editor.Id, mirror);
            _main.Log($"{editor.Source.ObsName}: {(mirror ? "mirrored (flipped left-right)" : "no longer mirrored")}.", LogLevel.Success);
            _main.ConfigChanged();
        }
        catch (Exception ex)
        {
            _main.OnError(ex);
        }
    }

    private async Task ApplyCaptureAsync()
    {
        if (Selected is null) return;
        var source = Selected.Source;
        source.CaptureCursor = Selected.CaptureCursor;
        source.Fallback = Selected.Fallback;
        source.Crop = new CropSettings
        {
            Left = Math.Max(0, Selected.CropLeft), Top = Math.Max(0, Selected.CropTop),
            Right = Math.Max(0, Selected.CropRight), Bottom = Math.Max(0, Selected.CropBottom),
        };
        _studio.SaveConfig();
        if (_studio.UsesObs && _studio.IsConnected && _studio.IsStudioCollectionActive) await _studio.ApplySourceLayoutAsync(source.Id);
        else if (!_studio.UsesObs) await _studio.SyncAsync(force: true);
        Done($"{source.DisplayName}: the changes are in use.", source.Id);
    }

    private async Task ApplyBoxAsync(UsageViewModel usage)
    {
        if (!usage.TryGetBox(out var box, out var problem))
        {
            _main.OnError(new InvalidOperationException(problem));
            return;
        }
        await _studio.SetItemBoxAsync(usage.SceneKey, usage.Item, box);
        usage.Load();
        _main.Log($"{usage.SceneName}: {Selected?.Name} placed at {BoxText.Format(box)}.", LogLevel.Success);
        _main.ConfigChanged();
    }

    private async Task FullFrameAsync(UsageViewModel usage)
    {
        usage.X = 0; usage.Y = 0;
        usage.W = _studio.Config.Canvas.Width; usage.H = _studio.Config.Canvas.Height;
        await ApplyBoxAsync(usage);
    }

    private async Task FitAsync()
    {
        if (Selected is null) return;
        _main.Log(await _studio.FitWindowAsync(Selected.Id), LogLevel.Success);
    }

    private async Task RemoveAsync()
    {
        if (Selected is not { } source) return;
        var builtIn = StudioDefaults.IsReadyMade(source.Id);
        var fromObs = _studio.UsesObs ? " from OBS" : "";
        var question = builtIn
            ? $"Remove “{source.Name}”{fromObs}?\n\nIt is a built-in source, so its place in the scenes is kept and it forgets its window. " +
              (_studio.UsesObs ? "Choose a window again or run Set up studio to recreate it." : "Choose a window again to bring it back.")
            : $"Remove “{source.Name}” from every scene{(_studio.UsesObs ? " and from OBS" : "")}?\n\nThe application window itself is not affected.";
        if (!AskToRemove(question)) return;
        // Hotkeys and AI assistants go on while the question is open: it may be gone, or another one be selected.
        if (_studio.Config.FindSource(source.Id) is null) return;
        await _studio.RemoveSourceAsync(source.Id);
        Done($"Removed {source.Name}.");
    }
}

/// <summary>What a source does while the window it follows is not there, in words.</summary>
public sealed record FallbackOption(WindowFallback Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>Editable view of one source definition.</summary>
public sealed class SourceEditorViewModel : ObservableObject
{
    private readonly Func<SourceEditorViewModel, bool, Task> _setEnabled;
    private readonly Func<SourceEditorViewModel, bool, Task> _setMirror;
    private readonly Func<SourceEditorViewModel, CameraDeviceOption, Task> _setCamera;
    private readonly Func<SourceEditorViewModel, bool, Task> _setBlur;
    private string _name;
    private bool _enabled;
    private bool _mirror;
    private bool _backgroundBlur;
    private string? _blurNote;
    private CameraDeviceOption? _selectedCameraDevice;
    private string? _cameraNote;

    public SourceEditorViewModel(SourceDefinition source, StudioConfig config,
        Func<SourceEditorViewModel, bool, Task> setEnabled, Func<SourceEditorViewModel, bool, Task> setMirror,
        Func<SourceEditorViewModel, CameraDeviceOption, Task> setCamera, Func<SourceEditorViewModel, bool, Task> setBlur)
    {
        Source = source;
        _setEnabled = setEnabled;
        _setMirror = setMirror;
        _setCamera = setCamera;
        _setBlur = setBlur;
        _backgroundBlur = source.BackgroundBlur;
        _name = source.ObsName;
        _enabled = source.Enabled;
        _mirror = source.Mirror;
        CaptureCursor = source.CaptureCursor;
        Fallback = source.Fallback;
        CropLeft = source.Crop.Left;
        CropTop = source.Crop.Top;
        CropRight = source.Crop.Right;
        CropBottom = source.Crop.Bottom;
        foreach (var (scene, item) in config.UsagesOf(source.Id).Where(u => u.Item.OverlayOf is null))
            Usages.Add(new UsageViewModel(scene, item, config.Canvas.Width, config.Canvas.Height));

        if (IsOverlay)
        {
            OverlayText = string.Join(Environment.NewLine, config.UsagesOf(source.Id)
                .Where(u => u.Item.OverlayOf is not null)
                .Select(u => $"{u.Scene.DisplayName}{(u.Item.Variant is null ? "" : $", {u.Item.Variant}")}: over {config.FindSource(u.Item.OverlayOf!)?.DisplayName ?? u.Item.OverlayOf}"));
        }
    }

    public SourceDefinition Source { get; }
    public string Id => Source.Id;
    public bool IsWindowSource => Source.Kind == SourceKind.Window;
    /// <summary>It follows a window chosen here. The window of Free share is chosen on the main window.</summary>
    public bool CanChooseWindow => IsWindowSource && !StudioDefaults.IsPinned(Source.Id);
    public bool IsOverlay => Source.Adapter == SourceAdapter.ScreenOverlay;
    public bool IsCamera => Source.Kind == SourceKind.Camera;
    public bool HasPlacements => Usages.Count > 0;
    public string OverlayText { get; private set; } = "";
    public string KindText => Source.Kind switch
    {
        SourceKind.Window => Source.Adapter switch
        {
            SourceAdapter.PowerPointSlideShow => "PowerPoint's slide show",
            SourceAdapter.ScreenOverlay => "What the pen draws",
            _ when Source.Id == StudioDefaults.Share => "The window of Free share",
            _ when StudioDefaults.IsSplitWindow(Source.Id) => "A window chosen for Split Screen",
            _ => "A window",
        },
        SourceKind.Camera => "Camera",
        _ => "A colour behind everything",
    };
    public string MatchLabel => Source.Kind switch { SourceKind.Window => "Follows: ", SourceKind.Camera => "Device: ", _ => "Colour: " };
    public string MatchText => Source.Kind switch
    {
        SourceKind.Window when Source.Id == StudioDefaults.Share => "only the window chosen with Free share, until it closes",
        SourceKind.Window when StudioDefaults.IsSplitWindow(Source.Id) => "only the window chosen by clicking Split Screen, until it closes",
        SourceKind.Window when Source.Match.IsEmpty => "no window yet",
        SourceKind.Window when Source.Adapter == SourceAdapter.PowerPointSlideShow => "PowerPoint, while a slide show runs",
        SourceKind.Window => Source.Match.Describe(),
        SourceKind.Camera => string.IsNullOrEmpty(Source.CameraDeviceHint) ? "the first camera found" : Source.CameraDeviceHint,
        _ => Source.Color,
    };
    public string Description => Source.Description;
    public ObservableCollection<UsageViewModel> Usages { get; } = [];

    public string Name { get => _name; set => Set(ref _name, value); }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (Set(ref _enabled, value)) _ = _setEnabled(this, value);
        }
    }

    /// <summary>Camera only: the cameras OBS can use.</summary>
    public ObservableCollection<CameraDeviceOption> CameraDevices { get; } = [];

    /// <summary>Camera only: choosing another camera switches OBS to it immediately.</summary>
    public CameraDeviceOption? SelectedCameraDevice
    {
        get => _selectedCameraDevice;
        set
        {
            if (Set(ref _selectedCameraDevice, value) && value is not null) _ = _setCamera(this, value);
        }
    }

    /// <summary>Camera only: a problem with the camera (not connected, none found), or null.</summary>
    public string? CameraNote { get => _cameraNote; private set => Set(ref _cameraNote, value); }

    /// <summary>Shows the cameras OBS reports without switching anything.</summary>
    public void LoadCameraDevices(IReadOnlyList<CameraDeviceOption> devices, string? note)
    {
        CameraDevices.Clear();
        foreach (var d in devices) CameraDevices.Add(d);
        _selectedCameraDevice = devices.FirstOrDefault(d => d.IsSelected);
        OnPropertyChanged(nameof(SelectedCameraDevice));
        CameraNote = note;
    }

    /// <summary>Camera only: blur the background behind the person. Applied immediately.</summary>
    public bool BackgroundBlur
    {
        get => _backgroundBlur;
        set
        {
            if (Set(ref _backgroundBlur, value)) _ = _setBlur(this, value);
        }
    }

    /// <summary>Puts the checkbox back to the saved state after a failed switch, without switching again.</summary>
    public void ResetBackgroundBlur()
    {
        _backgroundBlur = Source.BackgroundBlur;
        OnPropertyChanged(nameof(BackgroundBlur));
    }

    /// <summary>Camera only: why background blur is not available, or null.</summary>
    public string? BlurNote { get => _blurNote; set => Set(ref _blurNote, value); }

    /// <summary>Camera only: flip the image left-right. Applied immediately.</summary>
    public bool Mirror
    {
        get => _mirror;
        set
        {
            if (Set(ref _mirror, value)) _ = _setMirror(this, value);
        }
    }

    public bool CaptureCursor { get; set; }
    public WindowFallback Fallback { get; set; }
    public int CropLeft { get; set; }
    public int CropTop { get; set; }
    public int CropRight { get; set; }
    public int CropBottom { get; set; }
}

/// <summary>Position and size of a source inside one scene.</summary>
public sealed class UsageViewModel : ObservableObject
{
    private readonly int _canvasWidth;
    private readonly int _canvasHeight;
    private double _x, _y, _w, _h;

    public UsageViewModel(SceneDefinition scene, SceneItemDefinition item, int canvasWidth, int canvasHeight)
    {
        _canvasWidth = canvasWidth;
        _canvasHeight = canvasHeight;
        SceneKey = scene.Key;
        SceneName = scene.DisplayName + (item.Variant is null ? "" : $", {item.Variant}") +
                    (item.CameraCorner ? $", corner ({(scene.CameraOn ? "on" : "off")})" : "");
        Item = item;
        Load();
    }

    public string SceneKey { get; }
    public string SceneName { get; }
    public SceneItemDefinition Item { get; }
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public double W { get => _w; set => Set(ref _w, value); }
    public double H { get => _h; set => Set(ref _h, value); }

    public void Load()
    {
        X = Item.Box.X; Y = Item.Box.Y; W = Item.Box.W; H = Item.Box.H;
    }

    public bool TryGetBox(out Box box, out string problem)
    {
        box = new Box(Math.Round(X), Math.Round(Y), Math.Round(W), Math.Round(H));
        problem = "";
        if (box.W < 16 || box.H < 16) problem = "Width and height must be at least 16 pixels.";
        else if (box.X < 0 || box.Y < 0 || box.X + box.W > _canvasWidth || box.Y + box.H > _canvasHeight)
            problem = $"The box must stay inside the {_canvasWidth}×{_canvasHeight} canvas, otherwise part of the source would be cut off.";
        return problem.Length == 0;
    }
}

/// <summary>One camera in the camera list of the Sources window.</summary>
public sealed record CameraDeviceOption(string Name, bool Connected, bool IsSelected)
{
    public string Display => Connected ? Name : $"{Name}  (not connected)";
}

public sealed class WindowCandidateViewModel(WindowInfo window)
{
    public WindowInfo Window { get; } = window;
    public string Program => WindowMatchRule.ProgramName(Window.ExeName);
    public override string ToString() => $"{Program}: {Title}";
    public string Title => string.IsNullOrWhiteSpace(Window.Title) ? "(untitled)" : Window.Title;
    public string Size => Window.IsMinimized ? "minimized" : $"{Window.ClientWidth}×{Window.ClientHeight}";
    public string ClassName => Window.ClassName;
}

public sealed class SceneChoiceViewModel(string key, string name) : ObservableObject
{
    private bool _isChecked;
    public string Key { get; } = key;
    public string Name { get; } = name;
    public bool IsChecked { get => _isChecked; set { if (Set(ref _isChecked, value)) CommandManager.InvalidateRequerySuggested(); } }
}
