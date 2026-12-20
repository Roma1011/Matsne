using System.Text.Json.Serialization;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Core.Studio;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SourceKind { Window, Camera, Color, Picture, Text }

/// <summary>What OBS does when the exact window title is not found (values match OBS's window_capture "priority").</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WindowFallback
{
    /// <summary>Match title, otherwise any window of the same class.</summary>
    SameClass = 0,
    /// <summary>Title must match exactly; never fall back to another window (safest for browsers).</summary>
    ExactTitleOnly = 1,
    /// <summary>Match title, otherwise any window of the same executable (survives title changes).</summary>
    SameExecutable = 2,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SourceAdapter
{
    None,
    /// <summary>Crops PowerPoint's black bars / status bar so only the slide is shown.</summary>
    PowerPointSlideShow,
    /// <summary>
    /// A transparent full-screen drawing layer (LiveDraw). It is never placed on its own: each of its scene items
    /// covers another window source and shows exactly the part of the layer that lies over that window on screen.
    /// </summary>
    ScreenOverlay,
}

/// <summary>What builds the viewers' picture.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OutputEngine
{
    /// <summary>ShowBright itself: captures the windows and the camera and draws the audience view. No OBS needed.</summary>
    BuiltIn,
    /// <summary>OBS Studio, controlled over its WebSocket: ShowBright's scenes live in an OBS scene collection.</summary>
    Obs,
}

public sealed class ObsConnectionSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 4455;
    public bool AutoConnect { get; set; } = true;
}

public sealed class CanvasSettings
{
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int Fps { get; set; } = 30;
    /// <summary>OBS profile [Video] ScaleType: lanczos, bicubic, bilinear, area.</summary>
    public string DownscaleFilter { get; set; } = "lanczos";
    public string ColorFormat { get; set; } = "NV12";
    public string ColorSpace { get; set; } = "709";
    public string ColorRange { get; set; } = "Partial";
}

public sealed class CropSettings
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    public Crop ToCrop() => new(Left, Top, Right, Bottom);
}

/// <summary>A source ShowBright manages in OBS. The same source can appear in several scenes.</summary>
public sealed class SourceDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string ObsName { get; set; } = "";
    /// <summary>The name in the panel. OBS knows some sources by names with a dot in the middle.</summary>
    [JsonIgnore] public string DisplayName => ObsName.Replace(" · ", ", ");
    public SourceKind Kind { get; set; } = SourceKind.Window;
    public bool Enabled { get; set; } = true;
    public string Description { get; set; } = "";

    // Window capture
    public WindowMatchRule Match { get; set; } = new();
    public WindowFallback Fallback { get; set; } = WindowFallback.SameExecutable;
    public bool CaptureCursor { get; set; } = true;
    public SourceAdapter Adapter { get; set; } = SourceAdapter.None;
    public double SlideAspect { get; set; } = 16.0 / 9.0;
    public CropSettings Crop { get; set; } = new();

    // Camera
    public string? CameraDeviceHint { get; set; }
    /// <summary>Flip the image left-right, like a mirror (the view most webcam apps show you of yourself).</summary>
    public bool Mirror { get; set; }
    /// <summary>Blur everything behind the person (NVIDIA Background Blur filter; needs an RTX card and NVIDIA's Video Effects runtime).</summary>
    public bool BackgroundBlur { get; set; }

    // Color
    public string Color { get; set; } = "#0B1020";

    // Text (its colour is Color)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; set; }
    /// <summary>The text lies on a dark card, so it can be read over anything.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OnCard { get; set; }

    // Picture
    /// <summary>A copy of the chosen picture in ShowBright's own folder, so the scene stays when the original is moved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PictureFile { get; set; }

    /// <summary>
    /// Shows one window chosen by the user. When it closes, only a window opened later takes its place, never one that
    /// was open beside it: that one may be nobody else's business.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OneWindow { get; set; }

    /// <summary>The program this window belongs to, when the user gave it by its file: ShowBright opens it when it is not open.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProgramFile? Program { get; set; }

    /// <summary>The file name of what really shows the window, when <see cref="Program"/> only starts it (a launcher, a console program).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProgramWindow { get; set; }

    /// <summary>The title its window had last: tells two windows of one program apart after a restart.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastTitle { get; set; }
}

/// <summary>What the user chose to show with a scene. Scenes that came ready-made with versions before 2.5 have no type.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SceneType { Window, Slides, Browser, Split, Camera, Picture }

/// <summary>The scenes a studio had before version 2.5, off the panel but not lost.</summary>
public sealed class EarlierPanel
{
    /// <summary>The order in which everything was on the panel, also what is no scene.</summary>
    public List<string> Tiles { get; set; } = [];
    public List<SceneDefinition> Scenes { get; set; } = [];
}

/// <summary>A source placed inside a scene.</summary>
public sealed class SceneItemDefinition
{
    public string SourceId { get; set; } = "";
    public Box Box { get; set; } = new(0, 0, 1920, 1080);
    /// <summary>Layout variant this item belongs to; null = shown in every variant.</summary>
    public string? Variant { get; set; }
    /// <summary>OBS scene item id once created (stable for the lifetime of the scene collection).</summary>
    public int? ObsItemId { get; set; }
    /// <summary>
    /// For screen-overlay sources: id of the source this item lies over. Its position, scale and crop are
    /// computed continuously from where that source's window is on screen; <see cref="Box"/> is not used.
    /// </summary>
    public string? OverlayOf { get; set; }
    /// <summary>
    /// The scene's switchable camera corner: shown only while the scene's <see cref="SceneDefinition.CameraOn"/>
    /// is on (the camera switch on the scene tile).
    /// </summary>
    public bool CameraCorner { get; set; }

    /// <summary>The user put the corner exactly here with the mouse, so it stays here even over a small picture.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlacedByHand { get; set; }

    /// <summary>Something the user put over the scene: a logo, a text, one more window. Changing what the scene shows leaves it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Extra { get; set; }

    public SceneItemDefinition Copy() => (SceneItemDefinition)MemberwiseClone();
}

public sealed class SceneDefinition
{
    public string Key { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SceneType? Type { get; set; }
    public string ObsName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "\uE786";
    public string Hotkey { get; set; } = "";
    public List<SceneItemDefinition> Items { get; set; } = [];
    public List<string> Variants { get; set; } = [];
    public string? ActiveVariant { get; set; }
    /// <summary>Shows this scene's camera corner (its items with <see cref="SceneItemDefinition.CameraCorner"/>).</summary>
    public bool CameraOn { get; set; }

    /// <summary>The scene has a camera corner that can be switched on and off.</summary>
    [JsonIgnore]
    public bool HasCameraSwitch => Items.Any(i => i.CameraCorner);

    public bool IsItemVisible(SceneItemDefinition item) =>
        (!item.CameraCorner || CameraOn) &&
        (item.Variant is null || string.Equals(item.Variant, ActiveVariant ?? Variants.FirstOrDefault(), StringComparison.Ordinal));

    /// <summary>Items narrower than this are insets (such as the slide thumbnail of Live Coding), not full windows.</summary>
    private const double InsetMaxWidth = 640;
    private const double CanvasHeight = 1080;

    /// <summary>
    /// Where an item is drawn in OBS: its box, except that a camera corner moves down below a visible inset it would
    /// otherwise cover (the slide thumbnail of the "Code + slides" layout), unless the user put it there by hand or it is
    /// too tall to fit below.
    /// </summary>
    public Box PlacementOf(SceneItemDefinition item)
    {
        if (!item.CameraCorner || item.PlacedByHand) return item.Box;
        var box = item.Box;
        foreach (var other in Items)
        {
            if (ReferenceEquals(other, item) || other.CameraCorner || other.OverlayOf is not null || !IsItemVisible(other)) continue;
            if (other.Box.W >= InsetMaxWidth) continue; // full windows lie under the corner by design
            var overlaps = box.X < other.Box.X + other.Box.W && other.Box.X < box.X + box.W &&
                           box.Y < other.Box.Y + other.Box.H && other.Box.Y < box.Y + box.H;
            var below = other.Box.Y + other.Box.H + 16;
            if (overlaps && below + box.H <= CanvasHeight) box = box with { Y = below };
        }
        return box;
    }
}

public sealed class DemoBrowserSettings
{
    public string BrowserPath { get; set; } = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
    public string StartUrl { get; set; } = "https://www.google.com";
    /// <summary>App mode = a window without tabs or address bar.</summary>
    public bool AppMode { get; set; } = false;
    public string ProfileFolderName { get; set; } = "DemoBrowserProfile";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InkTool { Pen, Highlighter, Eraser, Rectangle, Ellipse, Line, Arrow, Text }

/// <summary>Colour, size and tool of ShowBright's pen, remembered between runs.</summary>
public sealed class InkSettings
{
    public string Color { get; set; } = "#FF3B30";
    /// <summary>Pen width in device-independent pixels; the highlighter is several times wider.</summary>
    public double Width { get; set; } = 5;
    /// <summary>What Draw starts with: the pen or the highlighter. Shapes, text and the eraser are never remembered.</summary>
    public InkTool Tool { get; set; } = InkTool.Pen;
    /// <summary>What is drawn over a window disappears by itself a few seconds after the last stroke.</summary>
    public bool Fade { get; set; }
}

/// <summary>AI assistants that work with ShowBright (Settings, AI assistants).</summary>
public sealed class AssistantSettings
{
    /// <summary>They may see the panel, and fill, change and arrange it.</summary>
    public bool Allowed { get; set; }
    /// <summary>They may also change what viewers see.</summary>
    public bool MayShow { get; set; }
}

/// <summary>Going live. The stream keys are not here: see <see cref="SecretStore"/>.</summary>
public sealed class LiveSettings
{
    public bool Twitch { get; set; }
    public bool YouTube { get; set; }
    /// <summary>Viewers hear the microphone, the one chosen for recordings.</summary>
    public bool Microphone { get; set; } = true;
    /// <summary>Viewers hear what the computer plays: also calls and notifications, so only when it is wanted.</summary>
    public bool ComputerSound { get; set; }
    /// <summary>Only the programs in <see cref="SoundPrograms"/> are heard, not everything the computer plays.</summary>
    public bool OnlyChosenPrograms { get; set; }
    /// <summary>The programs viewers hear, by their file names, for example "chrome.exe".</summary>
    public List<string> SoundPrograms { get; set; } = [];
    /// <summary>Height of the picture YouTube gets. Twitch takes no more than Full HD.</summary>
    public int YouTubeHeight { get; set; } = 1080;
}

/// <summary>Alerts in the picture when somebody follows, subscribes, cheers or raids.</summary>
public sealed class AlertSettings
{
    public bool On { get; set; } = true;
    /// <summary>Where they are shown, in every scene; null: at the top in the middle.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Box? Box { get; set; }
    /// <summary>ShowBright's number at Twitch, when it is another one than the one it was built with.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TwitchClientId { get; set; }

    public Box BoxOn(CanvasSettings canvas) => Box ?? new Box((canvas.Width - 760) / 2.0, 48, 760, 190);
}

/// <summary>Recording the audience view to an MP4 file (built-in engine).</summary>
public sealed class RecordingSettings
{
    /// <summary>Where recordings are saved; empty: Videos\ShowBright.</summary>
    public string Folder { get; set; } = "";
    /// <summary>Height of the picture: 1080 for Full HD, 1440, or 2160 for 4K.</summary>
    public int Height { get; set; } = 1080;
    /// <summary>The microphone is recorded with the picture.</summary>
    public bool RecordMicrophone { get; set; } = true;
    /// <summary>A text file with the chapters is saved beside each recording.</summary>
    public bool SaveChapters { get; set; } = true;
    /// <summary>The microphone's id; empty: Windows' default microphone.</summary>
    public string Microphone { get; set; } = "";
    /// <summary>The microphone's name, to say which one is meant when it is not connected.</summary>
    public string? MicrophoneName { get; set; }
    /// <summary>The file that is being recorded. Still there at the next start: the program or the computer stopped in the middle.</summary>
    public string? Unfinished { get; set; }

    /// <summary>
    /// Where recordings go when Windows does not let ShowBright write to the chosen folder: Controlled folder
    /// access (Windows Security) protects Videos, Documents, Pictures and the Desktop from apps it does not know.
    /// The user's own folder is not protected.
    /// </summary>
    [JsonIgnore]
    public static string FallbackFolder =>
        FolderNamed(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ShowBright recordings", "Teaching Studio recordings");

    /// <summary>The folder recordings are saved in.</summary>
    [JsonIgnore]
    public string FolderOrDefault => string.IsNullOrWhiteSpace(Folder)
        ? FolderNamed(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ShowBright", "Teaching Studio")
        : Environment.ExpandEnvironmentVariables(Folder.Trim());

    /// <summary>
    /// The folder in <paramref name="parent"/>; or the one from when the program was called Teaching Studio, if only
    /// that one exists: recordings made before and after the new name stay together.
    /// </summary>
    internal static string FolderNamed(string parent, string name, string oldName)
    {
        var folder = System.IO.Path.Combine(parent, name);
        var old = System.IO.Path.Combine(parent, oldName);
        return !System.IO.Directory.Exists(folder) && System.IO.Directory.Exists(old) ? old : folder;
    }
}

/// <summary>The panel's colours.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PanelTheme { Dark, Light, Windows }

/// <summary>The outline of the camera corner (built-in engine; OBS shows it as a rectangle).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CameraShape { Rounded, Circle, Square }

/// <summary>Where a window of the panel was, in physical pixels; empty until it was moved once.</summary>
public sealed class WindowPlace
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
    [JsonIgnore]
    public bool IsSet => Width > 0 && Height > 0;
}

/// <summary>How the panel looks and where its windows are.</summary>
public sealed class PanelSettings
{
    public PanelTheme Theme { get; set; } = PanelTheme.Dark;
    public WindowPlace Window { get; set; } = new();
    /// <summary>The compact bar that replaces the panel on a small screen.</summary>
    public WindowPlace Bar { get; set; } = new();
    /// <summary>The version whose news was shown last.</summary>
    public string SeenVersion { get; set; } = "";
}

/// <summary>What viewers see over the live picture: timer, message, link and a picked name (built-in engine).</summary>
public sealed class CardSettings
{
    public int TimerMinutes { get; set; } = 5;
    /// <summary>The timer fills the middle of the picture instead of a corner.</summary>
    public bool TimerLarge { get; set; }
    public string Message { get; set; } = "";
    public string Link { get; set; } = "";
    /// <summary>The group's names, for picking one at random. They stay on this computer.</summary>
    public List<string> Names { get; set; } = [];
}

/// <summary>
/// The teaching tools of the built-in engine, remembered between runs. They change only the viewers' picture.
/// Zoom, spotlight, whiteboard and break always start off.
/// </summary>
public sealed class TeachingToolsSettings
{
    /// <summary>How much Zoom enlarges the viewers' picture.</summary>
    public double ZoomLevel { get; set; } = 2;
    /// <summary>Viewers see a circle around the mouse, and a ring for every click.</summary>
    public bool ShowPointer { get; set; }
    /// <summary>Viewers see the key combinations pressed in the windows they see.</summary>
    public bool ShowKeys { get; set; }
    /// <summary>The whiteboard is dark instead of white.</summary>
    public bool DarkWhiteboard { get; set; }
    /// <summary>Lines on the whiteboard to write on.</summary>
    public BoardPattern BoardPattern { get; set; } = BoardPattern.Plain;
    public int BreakMinutes { get; set; } = 10;
    /// <summary>Language of the words ShowBright itself shows viewers (<see cref="StudentTexts"/>); empty: not chosen yet.</summary>
    public string StudentLanguage { get; set; } = "";
    public string BreakTitle { get; set; } = "შესვენება";
    /// <summary>Under the countdown; {time} is the time the break ends, for example 19:45.</summary>
    public string BreakNote { get; set; } = "დავბრუნდებით {time}-ზე";
    /// <summary>Replaces the note when the time is up, until the teacher ends the break.</summary>
    public string BreakOver { get; set; } = "ახლავე ვიწყებთ";
}

/// <summary>What is printed on the whiteboard.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BoardPattern { Plain, Grid, Dots, Lines }

public sealed class StudioConfig
{
    public int Version { get; set; } = StudioDefaults.CurrentVersion;
    /// <summary>What builds the viewers' picture: ShowBright itself (no OBS needed), or OBS Studio.</summary>
    public OutputEngine Engine { get; set; } = OutputEngine.BuiltIn;
    /// <summary>Key of the scene the built-in engine has on air, so it comes back after a restart (OBS keeps its own).</summary>
    public string? LiveScene { get; set; }
    /// <summary>The setup guide was finished or closed once; it opens by itself only on the very first start.</summary>
    public bool SetupCompleted { get; set; }
    /// <summary>
    /// Screen the audience window (the audience view, or OBS's program projector) opens on: a <see cref="MonitorInfo.Id"/>.
    /// Null, or a screen that is not connected: the screen the projector is on already.
    /// </summary>
    public string? OutputMonitor { get; set; }
    public ObsConnectionSettings Connection { get; set; } = new();
    public string ProfileName { get; set; } = "ShowBright";
    public string SceneCollectionName { get; set; } = "ShowBright";
    public CanvasSettings Canvas { get; set; } = new();
    public bool PreviewEnabled { get; set; } = true;
    public int PreviewIntervalMs { get; set; } = 1000;
    /// <summary>Resize source windows to their layout box on scene switch, so text is captured 1:1.</summary>
    public bool PixelPerfectOnSwitch { get; set; } = false;
    /// <summary>Hide the control panel from every screen capture (OBS, Meet, screenshots) via SetWindowDisplayAffinity.</summary>
    public bool HideControlPanelFromCapture { get; set; } = true;
    /// <summary>Global hotkey that switches the camera corner of the live scene on or off.</summary>
    public string CameraHotkey { get; set; } = StudioDefaults.CameraHotkey;
    /// <summary>Global hotkey that turns the pen on or off.</summary>
    public string DrawHotkey { get; set; } = StudioDefaults.DrawHotkey;
    /// <summary>Global hotkey that removes all ink.</summary>
    public string ClearInkHotkey { get; set; } = StudioDefaults.ClearInkHotkey;
    /// <summary>Global hotkeys of the teaching tools (built-in engine only).</summary>
    public string ZoomHotkey { get; set; } = StudioDefaults.ZoomHotkey;
    public string SpotlightHotkey { get; set; } = StudioDefaults.SpotlightHotkey;
    public string WhiteboardHotkey { get; set; } = StudioDefaults.WhiteboardHotkey;
    public string BreakHotkey { get; set; } = StudioDefaults.BreakHotkey;
    /// <summary>Global hotkey that starts or stops recording the audience view (built-in engine only).</summary>
    public string RecordHotkey { get; set; } = StudioDefaults.RecordHotkey;
    /// <summary>Global hotkey that saves a picture of what viewers see (built-in engine only).</summary>
    public string SnapshotHotkey { get; set; } = StudioDefaults.SnapshotHotkey;
    /// <summary>Global hotkey that goes on to the lesson's next part.</summary>
    public string NextPartHotkey { get; set; } = StudioDefaults.NextPartHotkey;
    /// <summary>Global hotkey that shows or hides the exercise timer (built-in engine only).</summary>
    public string TimerHotkey { get; set; } = StudioDefaults.TimerHotkey;
    /// <summary>Global hotkey that swaps the panel for the compact bar and back.</summary>
    public string CompactHotkey { get; set; } = StudioDefaults.CompactHotkey;
    public RecordingSettings Recording { get; set; } = new();
    public LiveSettings Live { get; set; } = new();
    public AlertSettings Alerts { get; set; } = new();
    public AssistantSettings Assistants { get; set; } = new();
    public PanelSettings Panel { get; set; } = new();
    public CardSettings Cards { get; set; } = new();
    /// <summary>The lessons prepared beforehand.</summary>
    public List<LessonPlan> Lessons { get; set; } = [];
    /// <summary>Id of the lesson chosen last.</summary>
    public string? CurrentLesson { get; set; }
    public CameraShape CameraShape { get; set; } = CameraShape.Rounded;
    /// <summary>The pen as last used.</summary>
    public InkSettings Ink { get; set; } = new();
    public TeachingToolsSettings Tools { get; set; } = new();
    public DemoBrowserSettings DemoBrowser { get; set; } = new();
    public List<SourceDefinition> Sources { get; set; } = [];
    public List<SceneDefinition> Scenes { get; set; } = [];
    /// <summary>
    /// What the user put on the panel, in order: keys of scenes (Free share's is <see cref="StudioDefaults.ShareScene"/>),
    /// <see cref="LessonPlan.Whiteboard"/> and <see cref="LessonPlan.Break"/>. Empty in a new studio.
    /// </summary>
    public List<string> Tiles { get; set; } = [];
    /// <summary>What lies over every scene: a logo, a name, a text (built-in engine).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SceneItemDefinition>? Everywhere { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EarlierPanel? Earlier { get; set; }

    /// <summary>Everything a scene shows, back to front: its own items, then what lies over every scene.</summary>
    public IEnumerable<SceneItemDefinition> ItemsOf(SceneDefinition scene) => UsesObs || Everywhere is null ? scene.Items : scene.Items.Concat(Everywhere);

    private bool UsesObs => Engine == OutputEngine.Obs;

    /// <summary>
    /// <see cref="Tiles"/> without what is gone, and with every scene: one that got into the file some other way must not
    /// be out of reach. Free share, the whiteboard and the break work without a tile too.
    /// </summary>
    public IReadOnlyList<string> PanelKeys() =>
        [.. Tiles.Where(k => k is LessonPlan.Whiteboard or LessonPlan.Break || Scenes.Any(s => s.Key == k))
            .Concat(Scenes.Select(s => s.Key).Where(k => k != StudioDefaults.ShareScene)).Distinct()];

    /// <summary>The scenes on the panel, in its order, without Free share.</summary>
    public IEnumerable<SceneDefinition> PanelScenes() =>
        PanelKeys().Where(k => k != StudioDefaults.ShareScene).Select(k => Scenes.FirstOrDefault(s => s.Key == k)).OfType<SceneDefinition>();

    /// <summary>The sources that some scene shows. The others are neither looked for nor captured.</summary>
    public IEnumerable<SourceDefinition> UsedSources()
    {
        var used = Scenes.SelectMany(ItemsOf).Select(i => i.SourceId).ToHashSet();
        return Sources.Where(s => used.Contains(s.Id));
    }

    /// <summary>The words ShowBright itself shows viewers.</summary>
    [JsonIgnore]
    public StudentTexts StudentTexts => Tools.StudentLanguage.Length == 0 ? StudentTexts.Detect() : StudentTexts.For(Tools.StudentLanguage);

    public SourceDefinition? FindSource(string id) => Sources.FirstOrDefault(s => s.Id == id);
    public SceneDefinition? FindScene(string keyOrName) => Scenes.FirstOrDefault(s =>
        string.Equals(s.Key, keyOrName, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(s.ObsName, keyOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Some scene, or all of them, show this source.</summary>
    public bool IsUsed(string sourceId) => UsagesOf(sourceId).Any() || Everywhere?.Any(i => i.SourceId == sourceId) == true;

    public IEnumerable<(SceneDefinition Scene, SceneItemDefinition Item)> UsagesOf(string sourceId) =>
        Scenes.SelectMany(s => s.Items.Where(i => i.SourceId == sourceId).Select(i => (s, i)));
}
