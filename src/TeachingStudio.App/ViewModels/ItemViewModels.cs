using System.Windows.Input;
using System.Windows.Media;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

public enum LogLevel { Info, Success, Warning, Error }

public sealed record LogEntry(DateTime Time, string Message, LogLevel Level)
{
    public string TimeText => Time.ToString("HH:mm:ss");
    public string LevelText => Level.ToString();
    /// <summary>What a screen reader says.</summary>
    public override string ToString() => $"{TimeText}, {Message}";
}

/// <summary>A large scene button on the main window, with the scene's camera switch.</summary>
public sealed class SceneTileViewModel(SceneDefinition scene, ICommand switchCommand, ICommand cameraCommand) : ObservableObject
{
    private bool _isLive, _isOpening;
    private ImageSource? _picture;
    private string _hotkey = scene.Hotkey;
    private string? _hotkeyProblem;
    private string _cameraHotkey = "";

    public SceneDefinition Scene { get; } = scene;
    public string Key => Scene.Key;
    public string ObsName => Scene.ObsName;
    public string DisplayName => Scene.DisplayName;
    public string Description => Scene.Description;
    public string Icon => Scene.Icon;
    public ICommand SwitchCommand { get; } = switchCommand;
    /// <summary>Switches this scene's camera corner on or off (parameter: scene key).</summary>
    public ICommand CameraCommand { get; } = cameraCommand;

    public string Hotkey { get => _hotkey; set => Set(ref _hotkey, value); }
    public string? HotkeyProblem { get => _hotkeyProblem; set => Set(ref _hotkeyProblem, value); }
    public bool IsLive { get => _isLive; set => Set(ref _isLive, value); }
    /// <summary>Its program was started; the scene goes live when the window is there.</summary>
    public bool IsOpening { get => _isOpening; set => Set(ref _isOpening, value); }
    /// <summary>What viewers see, or would see, in this scene; null while none of its windows is open.</summary>
    public ImageSource? Picture
    {
        get => _picture;
        set
        {
            if (!Set(ref _picture, value)) return;
            OnPropertyChanged(nameof(HasPicture));
            OnPropertyChanged(nameof(ShowsProgramIcon));
            OnPropertyChanged(nameof(ShowsKindIcon));
        }
    }
    public bool HasPicture => Picture is not null;
    /// <summary>The icon of the program the user gave by its file: it stands there while the program is closed.</summary>
    public ImageSource? ProgramIcon { get; init; }
    public bool ShowsProgramIcon => !HasPicture && ProgramIcon is not null;
    public bool ShowsKindIcon => !HasPicture && ProgramIcon is null;
    public override string ToString() => DisplayName;

    public bool HasCameraSwitch => Scene.HasCameraSwitch;
    public bool CameraOn => Scene.CameraOn;
    public string CameraText => CameraOn ? "Camera on" : "Camera off";

    /// <summary>The global hotkey that switches the camera of the live scene (shown in the tooltip).</summary>
    public string CameraHotkey
    {
        get => _cameraHotkey;
        set { if (Set(ref _cameraHotkey, value)) OnPropertyChanged(nameof(CameraToolTip)); }
    }

    public string CameraToolTip =>
        $"{(CameraOn ? "Viewers see your camera" : "Show your camera")} in the corner of {DisplayName}. Click to switch it " +
        $"{(CameraOn ? "off" : "on")}." +
        (CameraHotkey.Length == 0 ? "" : $" {CameraHotkey} switches it in the live scene.") +
        " The Camera button under the large picture moves the corner.";

    /// <summary>Re-reads the camera switch after it changed.</summary>
    public void RefreshCamera()
    {
        OnPropertyChanged(nameof(CameraOn));
        OnPropertyChanged(nameof(CameraText));
        OnPropertyChanged(nameof(CameraToolTip));
    }
}

/// <summary>One row of the live source list (state dot, name, detail, quality hint).</summary>
public sealed class SourceStatusViewModel(string sourceId, ICommand fitCommand, ICommand blurCommand, ICommand launchCommand) : ObservableObject
{
    private string _name = "";
    private string _state = "Inactive";
    private string _detail = "";
    private string _kindIcon = "";
    private string? _qualityHint;
    private bool _canFit;
    private bool _canBlur;
    private bool _canLaunch;
    private bool _blurOn;

    public string SourceId { get; } = sourceId;
    public ICommand FitCommand { get; } = fitCommand;
    /// <summary>Camera rows: switches background blur on/off.</summary>
    public ICommand BlurCommand { get; } = blurCommand;
    public bool CanBlur { get => _canBlur; set => Set(ref _canBlur, value); }
    /// <summary>The Demo Browser row, while it has no window: starts the demo browser.</summary>
    public ICommand LaunchCommand { get; } = launchCommand;
    public bool CanLaunch { get => _canLaunch; set => Set(ref _canLaunch, value); }
    public bool BlurOn
    {
        get => _blurOn;
        set { if (Set(ref _blurOn, value)) OnPropertyChanged(nameof(BlurText)); }
    }
    public string BlurText => BlurOn ? "Blur on" : "Blur off";
    public string Name { get => _name; set => Set(ref _name, value); }
    public string State { get => _state; set => Set(ref _state, value); }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public string KindIcon { get => _kindIcon; set => Set(ref _kindIcon, value); }
    public string? QualityHint { get => _qualityHint; set => Set(ref _qualityHint, value); }
    public bool CanFit { get => _canFit; set => Set(ref _canFit, value); }

    public override string ToString() => $"{Name}: {Detail}";

    /// <param name="status">What the engine found.</param>
    /// <param name="config">The studio.</param>
    /// <param name="currentProgramScene">The live scene in OBS's words.</param>
    /// <param name="isOnAir">The live scene shows this source.</param>
    public void Update(SourceStatus status, StudioConfig config, string currentProgramScene, bool isOnAir)
    {
        Name = status.Name;
        // A window that is not open is a problem only in the scene viewers see now.
        State = (!isOnAir && status.State is SourceState.Missing or SourceState.Unassigned ? SourceState.Inactive : status.State).ToString();
        Detail = status.Detail;
        KindIcon = status.Kind switch
        {
            SourceKind.Camera => "",
            SourceKind.Color => "",
            _ => "",
        };
        var source = config.FindSource(status.SourceId);
        CanFit = status.Kind == SourceKind.Window && status.Window is not null && source?.Adapter != SourceAdapter.ScreenOverlay &&
                 status.State is SourceState.Live or SourceState.Warning;
        QualityHint = source is null ? null : ScaleHint(status, source, config, currentProgramScene);
        // A small program such as Calculator is better enlarged for viewers than blown up on the teacher's screen.
        if (status.SourceId == StudioDefaults.Share && QualityHint is { } hint && hint.StartsWith("Enlarged", StringComparison.Ordinal))
        {
            CanFit = false;
            QualityHint = hint[..hint.IndexOf('.')] + " for viewers.";
        }
        CanBlur = status.Kind == SourceKind.Camera && status.State is SourceState.Live or SourceState.Warning;
        BlurOn = source?.BackgroundBlur == true;
        CanLaunch = status.SourceId == StudioDefaults.Browser && status.Window is null && source?.Enabled == true;
    }

    /// <summary>
    /// Text is only sharp when a window is captured 1:1. Reports how much the source has to be scaled in the
    /// box it occupies (preferring the scene that is live right now).
    /// </summary>
    private static string? ScaleHint(SourceStatus status, SourceDefinition source, StudioConfig config, string liveScene)
    {
        // Only captured windows carry text; a camera or a drawing layer has no 1:1 size to aim for.
        if (status.Kind != SourceKind.Window || source.Adapter == SourceAdapter.ScreenOverlay) return null;
        if (status.State != SourceState.Live || status.CapturedWidth <= 0 || status.CapturedHeight <= 0) return null;
        var usages = config.UsagesOf(source.Id).Where(u => u.Scene.IsItemVisible(u.Item)).ToList();
        if (usages.Count == 0) return null;
        var box = usages.FirstOrDefault(u => u.Scene.ObsName == liveScene).Item?.Box
                  ?? usages.OrderByDescending(u => u.Item.Box.W * u.Item.Box.H).First().Item.Box;

        var scale = Math.Min(box.W / status.CapturedWidth, box.H / status.CapturedHeight);
        if (Math.Abs(scale - 1) < 0.03) return "Sharp, 1:1";
        return scale > 1
            ? $"Enlarged to {scale:P0}. Fit makes the text sharp."
            : $"Shrunk to {scale:P0}. Fit makes the text sharp.";
    }
}

public static class BoxText
{
    public static string Format(Box b) => $"{b.X:0},{b.Y:0}  {b.W:0}×{b.H:0}";
}
