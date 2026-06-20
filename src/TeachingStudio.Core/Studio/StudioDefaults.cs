using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Core.Studio;

/// <summary>
/// The default studio: seven teaching scenes on a 1920x1080 canvas, built from a small set of shared sources.
/// All coordinates are canvas pixels.
/// </summary>
public static class StudioDefaults
{
    public const string Background = "background";
    public const string Slides = "slides";
    public const string Code = "code";
    public const string Database = "database";
    public const string Browser = "browser";
    public const string App = "app";
    public const string Camera = "camera";

    public const string VariantCodeOnly = "Code only";
    public const string VariantCodeAndSlides = "Code + slides";

    private static readonly Box Full = new(0, 0, 1920, 1080);

    public static StudioConfig Create() => new()
    {
        Sources =
        [
            new SourceDefinition
            {
                Id = Background, ObsName = "Background", Kind = SourceKind.Color, Color = "#0B1020",
                Description = "Solid backdrop behind every scene, so empty areas are never transparent.",
            },
            new SourceDefinition
            {
                Id = Slides, ObsName = "Slides (PowerPoint)", Adapter = SourceAdapter.PowerPointSlideShow,
                Fallback = WindowFallback.ExactTitleOnly, CaptureCursor = true,
                Description = "The PowerPoint Slide Show window only — never the editing window.",
                Match = new WindowMatchRule
                {
                    Executables = ["POWERPNT.EXE"],
                    Patterns =
                    [
                        new WindowPattern { ClassPattern = "^screenClass$" },
                        new WindowPattern { ClassPattern = "^PPTFrameClass$", TitlePattern = "^PowerPoint Slide Show" },
                    ],
                },
            },
            new SourceDefinition
            {
                Id = Code, ObsName = "Code Editor", Fallback = WindowFallback.SameExecutable,
                Description = "Rider, Visual Studio Code or Visual Studio — whichever editor you last used.",
                Match = new WindowMatchRule { Executables = ["rider64.exe", "Code.exe", "devenv.exe"] },
            },
            new SourceDefinition
            {
                Id = Database, ObsName = "Database Tool", Fallback = WindowFallback.SameExecutable,
                Description = "SQL Server Management Studio or Azure Data Studio.",
                Match = new WindowMatchRule { Executables = ["Ssms.exe", "azuredatastudio.exe"] },
            },
            new SourceDefinition
            {
                Id = Browser, ObsName = "Demo Browser", Fallback = WindowFallback.ExactTitleOnly,
                Description = "A dedicated browser window with its own clean profile — your personal tabs are never captured.",
                Match = new WindowMatchRule
                {
                    Executables = ["msedge.exe", "chrome.exe"],
                    CommandLineContains = @"TeachingStudio\DemoBrowserProfile",
                    ExcludeTitlePattern = @"\bMeet\b",
                },
            },
            new SourceDefinition
            {
                Id = App, ObsName = "Full Screen App", Fallback = WindowFallback.ExactTitleOnly,
                Description = "Any one application window you pick in Sources.",
            },
            new SourceDefinition
            {
                Id = Camera, ObsName = "Camera", Kind = SourceKind.Camera, CameraDeviceHint = "FaceCam",
                Description = "Webcam. OBS releases it whenever the camera scene is not live.",
            },
        ],
        Scenes =
        [
            Scene("presentation", "PRESENTATION", "Presentation", "\uE786", "Ctrl+Alt+F1",
                "Slide show edge-to-edge", Item(Background), Item(Slides)),
            new SceneDefinition
            {
                Key = "coding", ObsName = "LIVE CODING", DisplayName = "Live Coding", Icon = "\uE943", Hotkey = "Ctrl+Alt+F2",
                Description = "Editor full screen, optional slide inset",
                Variants = [VariantCodeOnly, VariantCodeAndSlides], ActiveVariant = VariantCodeOnly,
                Items =
                [
                    Item(Background),
                    Item(Code),
                    // Small slide inset in the top-right corner, over the editor toolbar area.
                    new SceneItemDefinition { SourceId = Slides, Box = new Box(1488, 16, 416, 234), Variant = VariantCodeAndSlides },
                ],
            },
            Scene("database", "DATABASE", "Database", "\uE8F1", "Ctrl+Alt+F3",
                "Queries and results, full frame", Item(Background), Item(Database)),
            Scene("browser", "BROWSER DEMO", "Browser Demo", "\uE774", "Ctrl+Alt+F4",
                "Dedicated demo browser only", Item(Background), Item(Browser)),
            Scene("split", "SPLIT SCREEN", "Split Screen", "\uE90D", "Ctrl+Alt+F5",
                "Slides left, code right",
                Item(Background),
                new SceneItemDefinition { SourceId = Slides, Box = new Box(0, 0, 960, 1080) },
                new SceneItemDefinition { SourceId = Code, Box = new Box(960, 0, 960, 1080) }),
            Scene("camera", "PRESENTATION + CAMERA", "Presentation + Camera", "\uE714", "Ctrl+Alt+F6",
                "Slides with camera beside them",
                Item(Background),
                // Slide 1600x900 (centred vertically); the camera sits in the free column so it never covers the slide.
                new SceneItemDefinition { SourceId = Slides, Box = new Box(0, 0, 1600, 1080) },
                new SceneItemDefinition { SourceId = Camera, Box = new Box(1608, 90, 304, 171) }),
            Scene("fullscreen", "FULL SCREEN DEMO", "Full Screen Demo", "\uE740", "Ctrl+Alt+F7",
                "One selected application", Item(Background), Item(App)),
        ],
    };

    private static SceneItemDefinition Item(string sourceId) => new() { SourceId = sourceId, Box = Full };

    private static SceneDefinition Scene(string key, string obsName, string display, string icon, string hotkey,
        string description, params SceneItemDefinition[] items) => new()
    {
        Key = key, ObsName = obsName, DisplayName = display, Icon = icon, Hotkey = hotkey,
        Description = description, Items = [.. items],
    };
}
