using Matsne.Core.Lessons;
using Matsne.Core.Obs;
using Matsne.Core.Windowing;

namespace Matsne.Core.Studio;

/// <summary>
/// What a studio starts with, how its scenes are laid out, and how older ones are brought up to date. A new studio has no
/// scenes on its panel: the user adds what they want to show. All coordinates are canvas pixels.
/// </summary>
public static class StudioDefaults
{
    public const string Background = "background";
    public const string Slides = "slides";
    public const string Code = "code";
    public const string Database = "database";
    public const string Browser = "browser";
    public const string App = "app";
    /// <summary>The window chosen with Free share. It follows no rule, only that one window until it closes.</summary>
    public const string Share = "share";
    /// <summary>The scene of Free share: one window picked while teaching. It has a button of its own instead of a tile.</summary>
    public const string ShareScene = "share";
    /// <summary>The scene with two halves. Each half shows a studio source or one window chosen for it.</summary>
    public const string SplitScene = "split";
    /// <summary>The window chosen for the left half of Split Screen. Like Free share: only that window, until it closes.</summary>
    public const string SplitLeft = "splitLeft";
    /// <summary>The window chosen for the right half of Split Screen.</summary>
    public const string SplitRight = "splitRight";
    public const string Camera = "camera";
    public const string Annotations = "annotations";

    /// <summary>
    /// Version 2 added the LiveDraw annotation layer; version 3 added VSCodium to the code editors; version 4 added a
    /// camera corner, switched on and off per scene, to every scene that has no camera of its own; version 5 moved
    /// that corner up to the top right, and mirrors the camera; version 6 replaced
    /// LiveDraw with Matsne's own pen; version 7 added the setup guide, which studios made before it skip;
    /// version 8 added the built-in engine, which builds the viewers' picture without OBS; version 9 removed the
    /// separate Presentation + Camera scene, which the camera switch of Presentation replaces;
    /// version 10 follows the panel, which no longer switches Live Coding's layout; version 11 added the teaching
    /// tools (zoom, spotlight, whiteboard, break) and their hotkeys; version 12 added Free share; version 13 added the
    /// windows chosen for the two halves of Split Screen; version 14 added lessons, the cards over the picture, the
    /// compact bar and the hotkeys of these; version 15 follows the program's new name, Matsne; version 16 begins with
    /// an empty panel, filled by the user, and takes the ready-made scenes off (<see cref="StudioConfig.Earlier"/>); version 18 finds the clean browser wherever its profile is.
    /// </summary>
    public const int CurrentVersion = 18;

    /// <summary>Switches the camera corner of the live scene. Ctrl+Alt keeps F8 free for every other app.</summary>
    public const string CameraHotkey = "Ctrl+Alt+F8";

    /// <summary>Turns the pen on or off.</summary>
    public const string DrawHotkey = "Ctrl+Alt+F9";

    /// <summary>Removes all ink.</summary>
    public const string ClearInkHotkey = "Ctrl+Alt+F10";

    /// <summary>Enlarges the viewers' picture around the mouse.</summary>
    public const string ZoomHotkey = "Ctrl+Alt+F11";

    /// <summary>Darkens everything but the place around the mouse.</summary>
    public const string SpotlightHotkey = "Ctrl+Alt+F12";

    /// <summary>The whiteboard: the pen's key with Shift.</summary>
    public const string WhiteboardHotkey = "Ctrl+Alt+Shift+F9";

    /// <summary>The break screen. The key belonged to Presentation + Camera until version 9.</summary>
    public const string BreakHotkey = "Ctrl+Alt+F6";

    /// <summary>Starts and stops recording. A letter with three modifiers: no editor or PowerPoint uses it.</summary>
    public const string RecordHotkey = "Ctrl+Alt+Shift+R";

    // The whiteboard's neighbours: Ctrl+Alt+Shift with an F key. Letters would take Ś, Ń and the like from keyboards
    // whose AltGr types them.
    /// <summary>Saves a picture of what viewers see.</summary>
    public const string SnapshotHotkey = "Ctrl+Alt+Shift+F10";

    /// <summary>The next part of the lesson.</summary>
    public const string NextPartHotkey = "Ctrl+Alt+Shift+F11";

    /// <summary>The exercise timer.</summary>
    public const string TimerHotkey = "Ctrl+Alt+Shift+F12";

    /// <summary>The compact bar instead of the panel, and back.</summary>
    public const string CompactHotkey = "Ctrl+Alt+Shift+F8";

    /// <summary>Title of Matsne's drawing layer window, which OBS's annotation source captures.</summary>
    public const string InkWindowTitle = "Matsne Ink";

    private const string InkExecutable = "Matsne.exe";

    /// <summary>What the clean browser's windows are known by: the folder of its profile, in the command line that started it.</summary>
    private const string BrowserProfile = @"\DemoBrowserProfile";

    /// <summary>The program's file names until version 2.0, when it was called Teaching Studio, and until 2.11.</summary>
    private static readonly string[] OldInkExecutables = ["TeachingStudio.exe", "ShowBright.exe"];

    /// <summary>Follows Matsne's own drawing layer, and no other window of the control panel.</summary>
    public static WindowMatchRule InkWindowMatch() => new()
    {
        Executables = [InkExecutable],
        Patterns = [new WindowPattern { TitlePattern = "^" + System.Text.RegularExpressions.Regex.Escape(InkWindowTitle) + "$" }],
    };

    /// <summary>The drawing layer is Matsne's own pen (not an external app such as LiveDraw).</summary>
    public static bool IsBuiltInInk(SourceDefinition source) =>
        source.Adapter == SourceAdapter.ScreenOverlay &&
        source.Match.Executables.Any(e => e.Equals(InkExecutable, StringComparison.OrdinalIgnoreCase));

    private const string LiveDrawDescription = "LiveDraw ink, layered over the slides, editor and other windows exactly where you draw on screen.";
    private const string InkDescription =
        "Ink from Matsne's pen, layered over the slides, editor and other windows exactly where you draw on screen.";

    /// <summary>
    /// Top right. Where Live Coding shows its slide thumbnail there, the corner moves down below it
    /// (<see cref="SceneDefinition.PlacementOf"/>).
    /// </summary>
    public static readonly Box CameraCornerBox = new(1608, 90, 304, 171);

    /// <summary>The bottom-right corner of version 4; corners still there move up on upgrade.</summary>
    private static readonly Box OldCameraCornerBox = new(1584, 884, 320, 180);

    private const string OldCameraDescription = "Webcam. OBS releases it whenever the camera scene is not live.";
    private const string ObsCameraDescription = "Webcam. OBS turns it on only while a live scene shows it, and releases it otherwise.";
    private const string CameraDescription = "Webcam. It is turned on only while a live scene shows it, and released otherwise.";

    /// <summary>Window sources the annotation layer is placed over, per scene (not the small slide inset).</summary>
    private static readonly string[] AnnotatedSources = [Slides, Code, Database, Browser, App, Share, SplitLeft, SplitRight];

    public const string VariantCodeOnly = "Code only";
    public const string VariantCodeAndSlides = "Code + slides";

    private const string CodingDescription = "Editor full screen";
    private const string SplitDescription = "Two windows side by side; click to choose them";
    private const string OldCodingDescription = "Editor full screen, optional slide inset";
    /// <summary>Key of the Presentation + Camera scene that studios had before version 9.</summary>
    private const string OldCameraSceneKey = "camera";
    private const string PresentationKey = "presentation";

    private static readonly Box Full = new(0, 0, 1920, 1080);

    private static readonly string[] CodeEditors = ["rider64.exe", "Code.exe", "VSCodium.exe", "devenv.exe"];

    /// <summary>
    /// A new studio: nothing on the panel. It has what everything else needs: the camera, the pen, the backdrop and Free
    /// share, which is there without a tile too.
    /// </summary>
    public static StudioConfig Create()
    {
        var config = CreateReady();
        config.Tiles.Clear();
        config.Scenes.RemoveAll(s => s.Key != ShareScene);
        config.Sources.RemoveAll(s => s.Id is not (Background or Share or Camera or Annotations));
        return config;
    }

    /// <summary>
    /// The studio that came ready-made until version 2.4: slides, code, database, browser, split screen and one program.
    /// Its sources are also the ones that the slides and the clean browser are added with.
    /// </summary>
    public static StudioConfig CreateReady()
    {
        var config = CreateBase();
        config.Tiles = [.. config.Scenes.Select(s => s.Key), LessonPlan.Whiteboard, LessonPlan.Break];
        foreach (var scene in config.Scenes)
        {
            AddAnnotationItems(scene);
            AddCameraCorner(scene, CameraCornerBox);
        }
        SetStudentLanguage(config, StudentTexts.Detect());
        return config;
    }

    /// <summary>
    /// Changes the language of the words viewers read. Texts the teacher wrote stay; those that are still the ones of
    /// some language become the new language's.
    /// </summary>
    public static void SetStudentLanguage(StudioConfig config, StudentTexts texts)
    {
        config.Tools.StudentLanguage = texts.Code;
        config.Tools.BreakTitle = Translated(config.Tools.BreakTitle, t => t.BreakTitle);
        config.Tools.BreakNote = Translated(config.Tools.BreakNote, t => t.BreakNote);
        config.Tools.BreakOver = Translated(config.Tools.BreakOver, t => t.BreakOver);

        string Translated(string now, Func<StudentTexts, string> text) =>
            now.Trim().Length == 0 || StudentTexts.All.Any(t => text(t) == now.Trim()) ? text(texts) : now;
    }

    private static StudioConfig CreateBase() => new()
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
                Description = "The PowerPoint slide show only, never the window you edit in.",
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
                Description = "Rider, Visual Studio Code, VSCodium or Visual Studio: whichever you used last.",
                Match = new WindowMatchRule { Executables = [.. CodeEditors] },
            },
            new SourceDefinition
            {
                Id = Database, ObsName = "Database Tool", Fallback = WindowFallback.SameExecutable,
                Description = "SQL Server Management Studio or Azure Data Studio.",
                Match = new WindowMatchRule { Executables = ["Ssms.exe", "azuredatastudio.exe"] },
            },
            new SourceDefinition
            {
                Id = Browser, ObsName = "Clean browser", Fallback = WindowFallback.ExactTitleOnly,
                Description = "A browser of its own with an empty profile. Your own tabs are never shown.",
                Match = new WindowMatchRule
                {
                    Executables = ["msedge.exe", "chrome.exe"],
                    CommandLineContains = BrowserProfile,
                    ExcludeTitlePattern = @"\bMeet\b",
                },
            },
            new SourceDefinition
            {
                Id = App, ObsName = "Full Screen App", Fallback = WindowFallback.ExactTitleOnly,
                Description = "Any one application window you pick in Sources.",
            },
            ShareSource(),
            SplitSource(SplitLeft),
            SplitSource(SplitRight),
            new SourceDefinition
            {
                Id = Camera, ObsName = "Camera", Kind = SourceKind.Camera, Mirror = true,
                Description = CameraDescription,
            },
            AnnotationSource(),
        ],
        Scenes =
        [
            Scene(PresentationKey, "PRESENTATION", "Presentation", "\uE786", "Ctrl+Alt+F1",
                "Slide show edge-to-edge", Item(Background), Item(Slides)),
            new SceneDefinition
            {
                Key = "coding", ObsName = "LIVE CODING", DisplayName = "Live Coding", Icon = "\uE943", Hotkey = "Ctrl+Alt+F2",
                Description = CodingDescription,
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
                SplitDescription,
                Item(Background),
                new SceneItemDefinition { SourceId = Slides, Box = new Box(0, 0, 960, 1080) },
                new SceneItemDefinition { SourceId = Code, Box = new Box(960, 0, 960, 1080) }),
            // Ctrl+Alt+F6 is the break screen. It belonged to Presentation + Camera until version 9; the scene after it kept its key.
            Scene("fullscreen", "FULL SCREEN DEMO", "Full Screen Demo", "\uE740", "Ctrl+Alt+F7",
                "One selected application", Item(Background), Item(App)),
            ShareSceneDefinition(),
        ],
    };

    /// <summary>The sources that come with the program; those that the user added are not among them.</summary>
    public static bool IsReadyMade(string sourceId) =>
        sourceId is Background or Slides or Code or Database or Browser or App or Share or SplitLeft or SplitRight or Camera or Annotations;

    // ------------------------------------------------------------------ scenes the user adds

    /// <summary>The hotkeys new scenes get, as long as they are free.</summary>
    public static readonly IReadOnlyList<string> SceneHotkeys = ["Ctrl+Alt+F1", "Ctrl+Alt+F2", "Ctrl+Alt+F3", "Ctrl+Alt+F4", "Ctrl+Alt+F5", "Ctrl+Alt+F7"];

    /// <summary>The first hotkey for scenes that nothing has yet, or none.</summary>
    public static string FreeSceneHotkey(StudioConfig config)
    {
        var taken = AllHotkeys(config).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SceneHotkeys.FirstOrDefault(h => !taken.Contains(h)) ?? "";
    }

    /// <summary>What a hotkey does already, in words; null when it is free.</summary>
    public static string? UseOf(StudioConfig c, string hotkey, SceneDefinition? except = null)
    {
        if (string.IsNullOrWhiteSpace(hotkey)) return null;
        if (c.Scenes.FirstOrDefault(s => s != except && s.Hotkey.Equals(hotkey, StringComparison.OrdinalIgnoreCase)) is { } scene) return scene.DisplayName;
        return AllHotkeys(c).Contains(hotkey, StringComparer.OrdinalIgnoreCase) && except?.Hotkey.Equals(hotkey, StringComparison.OrdinalIgnoreCase) != true
            ? "a tool" : null;
    }

    private static IEnumerable<string> AllHotkeys(StudioConfig c) => c.Scenes.Select(s => s.Hotkey).Concat(
        [c.CameraHotkey, c.DrawHotkey, c.ClearInkHotkey, c.ZoomHotkey, c.SpotlightHotkey, c.WhiteboardHotkey, c.BreakHotkey,
            c.RecordHotkey, c.SnapshotHotkey, c.NextPartHotkey, c.TimerHotkey, c.CompactHotkey]).Where(h => !string.IsNullOrWhiteSpace(h));

    /// <summary>
    /// What a scene is made of: the backdrop, one source over the whole picture or two beside each other, the pen's ink
    /// over the windows, and the camera corner where the other scenes have theirs (unless the scene shows the camera anyway).
    /// </summary>
    public static List<SceneItemDefinition> Layout(StudioConfig config, IReadOnlyList<string> sourceIds)
    {
        var (width, height) = ((double)config.Canvas.Width / sourceIds.Count, (double)config.Canvas.Height);
        var items = new List<SceneItemDefinition> { new() { SourceId = Background, Box = new Box(0, 0, config.Canvas.Width, height) } };
        for (var i = 0; i < sourceIds.Count; i++)
        {
            var box = new Box(i * width, 0, width, height);
            items.Add(new SceneItemDefinition { SourceId = sourceIds[i], Box = box });
            if (config.FindSource(sourceIds[i])?.Kind == SourceKind.Window)
                items.Add(new SceneItemDefinition { SourceId = Annotations, OverlayOf = sourceIds[i], Box = box });
        }
        if (config.FindSource(Camera) is { Kind: SourceKind.Camera } && !sourceIds.Contains(Camera))
        {
            var corner = config.Scenes.SelectMany(s => s.Items).FirstOrDefault(i => i.CameraCorner);
            items.Add(new SceneItemDefinition { SourceId = Camera, Box = corner?.Box ?? CameraCornerBox, CameraCorner = true });
        }
        return items;
    }

    /// <summary>
    /// Puts the scenes that version 16 took off the panel back on it, after what is there now. A hotkey that something
    /// else has by now stays there.
    /// </summary>
    public static void BringBackEarlier(StudioConfig config)
    {
        if (config.Earlier is not { } earlier) return;
        config.Earlier = null;
        foreach (var scene in earlier.Scenes.Where(s => config.Scenes.All(now => now.Key != s.Key && now.ObsName != s.ObsName)))
        {
            if (AllHotkeys(config).Contains(scene.Hotkey, StringComparer.OrdinalIgnoreCase)) scene.Hotkey = "";
            var corner = config.Scenes.SelectMany(s => s.Items).FirstOrDefault(i => i.CameraCorner)?.Box;
            foreach (var item in scene.Items.Where(i => i.CameraCorner)) item.Box = corner ?? item.Box;
            config.Scenes.Add(scene);
        }
        config.Tiles = [.. config.PanelKeys().Where(k => !earlier.Scenes.Any(s => s.Key == k)).Concat(earlier.Tiles).Distinct()];
    }

    /// <summary>
    /// The panel shows only what the user put there. Ready-made scenes nobody asked for go off it: they stay in the file
    /// and come back with one click. What the user made their own stays: a scene of a prepared session, with another name
    /// or a source of their own, or the one program they chose. With OBS all of them stay, because OBS has them too.
    /// </summary>
    private static void EmptyPanel(StudioConfig config)
    {
        List<string> before = [.. config.Scenes.Select(s => s.Key)];
        if (config.Engine == OutputEngine.Obs)
        {
            config.Tiles = before;
            return;
        }
        before.AddRange([LessonPlan.Whiteboard, LessonPlan.Break]);
        var ready = CreateReady();
        var planned = config.Lessons.SelectMany(l => l.Parts).Select(p => p.Show).OfType<string>().ToHashSet();
        var gone = config.Scenes.Where(s => s.Key != ShareScene && !IsTheirs(s)).ToList();
        config.Earlier = new EarlierPanel { Tiles = before, Scenes = gone };
        config.Scenes.RemoveAll(gone.Contains);
        if (config.FindScene(config.LiveScene ?? "") is null) config.LiveScene = null;
        config.Tiles = [.. before.Where(k => k is ShareScene or LessonPlan.Whiteboard or LessonPlan.Break ? planned.Contains(k) : config.FindScene(k) is not null)];

        bool IsTheirs(SceneDefinition scene) =>
            planned.Contains(scene.Key) || ready.FindScene(scene.Key) is not { } same || same.DisplayName != scene.DisplayName ||
            scene.Items.Any(i => !IsReadyMade(i.SourceId) || (i.SourceId == App && config.FindSource(App) is { Match.IsEmpty: false }));
    }

    /// <summary>A source that shows exactly one window chosen with a click, and nothing once it closes.</summary>
    public static bool IsPinned(string sourceId) => sourceId is Share or SplitLeft or SplitRight;

    /// <summary>The window source of one half of Split Screen.</summary>
    public static bool IsSplitWindow(string sourceId) => sourceId is SplitLeft or SplitRight;

    private static SourceDefinition SplitSource(string id) => new()
    {
        Id = id, ObsName = id == SplitLeft ? "Split Screen · left window" : "Split Screen · right window",
        Fallback = WindowFallback.ExactTitleOnly,
        Description = $"The window you chose for the {(id == SplitLeft ? "left" : "right")} half of Split Screen. Matsne forgets it when the window closes.",
    };

    /// <summary>
    /// The two halves of Split Screen: its two window items, left first. Null when the scene is missing or its layout
    /// was changed so that it has no two halves.
    /// </summary>
    public static (SceneItemDefinition Left, SceneItemDefinition Right)? SplitHalves(StudioConfig config)
    {
        if (config.FindScene(SplitScene) is not { } scene) return null;
        var halves = scene.Items
            .Where(i => i.OverlayOf is null && !i.CameraCorner && i.Variant is null && i.Box.W >= 640 &&
                        config.FindSource(i.SourceId) is { Kind: SourceKind.Window, Adapter: not SourceAdapter.ScreenOverlay })
            .OrderBy(i => i.Box.X)
            .ToList();
        return halves.Count == 2 ? (halves[0], halves[1]) : null;
    }

    /// <summary>
    /// Puts another source in one half of Split Screen. The drawing layer over that half follows it, so ink still
    /// lies exactly where it was drawn. Returns false when the half shows that source already.
    /// </summary>
    public static bool SetSplitHalf(StudioConfig config, SceneItemDefinition half, string sourceId)
    {
        if (half.SourceId == sourceId || config.FindScene(SplitScene) is not { } scene) return false;
        foreach (var overlay in scene.Items.Where(o => o.OverlayOf == half.SourceId && o.Box == half.Box && o.Variant == half.Variant))
            overlay.OverlayOf = sourceId;
        half.SourceId = sourceId;
        return true;
    }

    /// <summary>
    /// Brings Split Screen back to slides on the left and code on the right where a half showed a chosen window (it is
    /// not known after a restart), or everywhere when <paramref name="all"/>. Returns true when something changed.
    /// </summary>
    public static bool ResetSplitHalves(StudioConfig config, bool all)
    {
        if (SplitHalves(config) is not var (left, right)) return false;
        var changed = false;
        if (all)
        {
            // Through the windows' sources: slides and code may only be swapped.
            if (config.FindSource(Slides) is null || config.FindSource(Code) is null || (left.SourceId == Slides && right.SourceId == Code)) return false;
            changed |= SetSplitHalf(config, left, SplitLeft) | SetSplitHalf(config, right, SplitRight);
            SetSplitHalf(config, left, Slides);
            SetSplitHalf(config, right, Code);
            return changed;
        }
        // A half that had a window shows the default of its side, or the other one when the other half shows that.
        if (IsSplitWindow(left.SourceId) && FreeDefault(right.SourceId, Slides, Code) is { } forLeft)
            changed |= SetSplitHalf(config, left, forLeft);
        if (IsSplitWindow(right.SourceId) && FreeDefault(left.SourceId, Code, Slides) is { } forRight)
            changed |= SetSplitHalf(config, right, forRight);
        return changed;

        string? FreeDefault(string other, params string[] defaults) =>
            defaults.FirstOrDefault(d => d != other && config.FindSource(d) is not null);
    }

    private static SourceDefinition ShareSource() => new()
    {
        Id = Share, ObsName = "Shared Window", Fallback = WindowFallback.ExactTitleOnly,
        Description = "The window you chose with Free share on the main window. Matsne forgets it when the window closes.",
    };

    /// <summary>No hotkey by default; with one, it opens the list of windows from any program.</summary>
    private static SceneDefinition ShareSceneDefinition() =>
        Scene(ShareScene, "FREE SHARE", "Free share", "\uE72D", "", "Any one window you choose", Item(Background), Item(Share));

    private static SceneItemDefinition Item(string sourceId) => new() { SourceId = sourceId, Box = Full };

    /// <summary>
    /// The drawing layer. Exact title only: OBS must never fall back to another Matsne window (the control
    /// panel is hidden from capture and would show black).
    /// </summary>
    private static SourceDefinition AnnotationSource() => new()
    {
        Id = Annotations, ObsName = "Annotations", Adapter = SourceAdapter.ScreenOverlay,
        Fallback = WindowFallback.ExactTitleOnly, CaptureCursor = false,
        Description = InkDescription,
        Match = InkWindowMatch(),
    };

    /// <summary>Puts an annotation item directly above every full-size window item (stack order = list order).</summary>
    private static void AddAnnotationItems(SceneDefinition scene)
    {
        for (var i = 0; i < scene.Items.Count; i++)
        {
            var target = scene.Items[i];
            if (target.OverlayOf is not null || !AnnotatedSources.Contains(target.SourceId)) continue;
            if (target.Box.W < 640) continue; // thumbnails such as the slide inset
            var exists = scene.Items.Any(o => o.SourceId == Annotations && o.OverlayOf == target.SourceId && o.Variant == target.Variant);
            if (exists) continue;
            scene.Items.Insert(i + 1, new SceneItemDefinition
            {
                SourceId = Annotations, OverlayOf = target.SourceId, Variant = target.Variant, Box = target.Box,
            });
            i++;
        }
    }

    /// <summary>
    /// Gives a scene without a camera a camera corner, last in the list so it lies on top of the windows and the
    /// drawing layer. It stays hidden until the scene's camera switch is turned on.
    /// </summary>
    private static void AddCameraCorner(SceneDefinition scene, Box box)
    {
        if (scene.Items.Any(i => i.SourceId == Camera)) return;
        scene.Items.Add(new SceneItemDefinition { SourceId = Camera, Box = box, CameraCorner = true });
    }

    /// <summary>Where an older studio's Presentation + Camera scene shows the camera, or the default corner.</summary>
    private static Box CameraModeBox(StudioConfig config) =>
        config.Scenes.SelectMany(s => s.Items).FirstOrDefault(i => i.SourceId == Camera && !i.CameraCorner)?.Box ?? CameraCornerBox;

    /// <summary>
    /// Brings an older studio.json up to date without touching the user's own changes: adds missing built-in
    /// sources, the annotation layer and new built-in editors. Returns true when something was changed.
    /// </summary>
    public static bool Upgrade(StudioConfig config)
    {
        if (config.Version >= CurrentVersion) return false;
        if (config.Version < 2)
        {
            if (config.FindSource(Annotations) is null) config.Sources.Add(AnnotationSource());
            foreach (var scene in config.Scenes) AddAnnotationItems(scene);
        }
        if (config.Version < 3 && config.FindSource(Code)?.Match is { Executables.Count: > 0 } codeMatch &&
            !codeMatch.Executables.Contains("VSCodium.exe", StringComparer.OrdinalIgnoreCase))
        {
            // Only extends an editor list; a source the user pinned to one exact window keeps its rule.
            var at = codeMatch.Executables.FindIndex(e => e.Equals("Code.exe", StringComparison.OrdinalIgnoreCase));
            codeMatch.Executables.Insert(at < 0 ? codeMatch.Executables.Count : at + 1, "VSCodium.exe");
        }
        if (config.Version < 4 && config.FindSource(Camera) is { Kind: SourceKind.Camera } camera)
        {
            // Every scene gets a camera corner, off until switched on; scenes that already show the camera keep their layout.
            var box = CameraModeBox(config);
            foreach (var scene in config.Scenes) AddCameraCorner(scene, box);
            if (camera.Description == OldCameraDescription) camera.Description = CameraDescription;
        }
        if (config.Version < 5 && config.FindSource(Camera) is { Kind: SourceKind.Camera } mirrored)
        {
            // Corners still in the old bottom-right spot move up to where the camera mode shows the camera; a corner
            // the user placed elsewhere keeps its place. The camera is mirrored, the view people know of themselves.
            var box = CameraModeBox(config);
            foreach (var corner in config.Scenes.SelectMany(s => s.Items).Where(i => i.CameraCorner && i.Box == OldCameraCornerBox))
                corner.Box = box;
            mirrored.Mirror = true;
        }
        if (config.Version < 6 && config.FindSource(Annotations) is { Adapter: SourceAdapter.ScreenOverlay } ink &&
            ink.Match.Executables.Count > 0 &&
            ink.Match.Executables.All(e => e.Equals("LiveDraw.exe", StringComparison.OrdinalIgnoreCase)))
        {
            // The pen is built in now: the layer follows Matsne's ink window instead of LiveDraw (also when a
            // LiveDraw window was picked in Sources). The OBS input keeps its name, so the scenes stay as they are.
            // A layer the user pointed at another drawing app is left alone.
            ink.Match = InkWindowMatch();
            ink.Fallback = WindowFallback.ExactTitleOnly;
            if (ink.Description == LiveDrawDescription) ink.Description = InkDescription;
        }
        // A studio from before the setup guide is already set up; the guide stays available from the toolbar.
        if (config.Version < 7) config.SetupCompleted = true;
        if (config.Version < 8)
        {
            // The viewers' picture is built by Matsne itself from now on; OBS stays one click away in
            // Settings, with its scene collection untouched. The scene that was live in OBS is not known here, so
            // the built-in engine starts with the first scene.
            config.Engine = OutputEngine.BuiltIn;
            if (config.FindSource(Camera) is { Description: ObsCameraDescription } webcam) webcam.Description = CameraDescription;
        }
        if (config.Version < 9) RemoveCameraScene(config);
        if (config.Version < 10 && config.Scenes.FirstOrDefault(s => s.Description == OldCodingDescription) is { } coding)
            coding.Description = CodingDescription;
        if (config.Version < 11) DropTakenHotkeys(config);
        if (config.Version < 12) AddShare(config);
        if (config.Version < 13) AddSplitWindows(config);
        if (config.Version < 14)
        {
            // Break texts of earlier versions were Georgian unless the teacher changed them: whoever kept them teaches in Georgian.
            if (config.Tools.StudentLanguage.Length == 0)
                config.Tools.StudentLanguage = (StudentTexts.All.FirstOrDefault(t => t.BreakTitle == config.Tools.BreakTitle.Trim()) ?? StudentTexts.Detect()).Code;
            DropTakenHotkeys(config);
        }
        if (config.Version < 17)
        {
            // Teaching Studio became ShowBright, and ShowBright became Matsne: the program's file and its drawing layer have new names. The names of
            // the OBS profile and scene collection stay as they were saved, so a studio already made in OBS goes on working.
            if (config.FindSource(Annotations) is { Adapter: SourceAdapter.ScreenOverlay } pen &&
                pen.Match.Executables.Any(e => OldInkExecutables.Contains(e, StringComparer.OrdinalIgnoreCase)))
                pen.Match = InkWindowMatch();
            // The descriptions of the sources that come with the studio are the program's own words; nobody can edit them.
            var fresh = CreateReady();
            foreach (var source in config.Sources)
                if (fresh.FindSource(source.Id) is { } same && same.Kind == source.Kind) source.Description = same.Description;
        }
        if (config.Version < 16) EmptyPanel(config);
        // The folder of the clean browser's profile no longer has the program's first name in its path.
        if (config.Version < 18 && config.FindSource(Browser) is { Match.CommandLineContains: @"TeachingStudio\DemoBrowserProfile" } browser)
            browser.Match.CommandLineContains = BrowserProfile;
        config.Version = CurrentVersion;
        return true;
    }

    /// <summary>Adds the source and the scene of Free share, with the camera corner where the other scenes have theirs.</summary>
    private static void AddShare(StudioConfig config)
    {
        if (config.FindSource(Share) is null)
        {
            var app = config.Sources.FindIndex(s => s.Id == App);
            config.Sources.Insert(app < 0 ? config.Sources.Count : app + 1, ShareSource());
        }
        if (config.FindScene(ShareScene) is not null) return;
        var corner = config.Scenes.SelectMany(s => s.Items).FirstOrDefault(i => i.CameraCorner)?.Box;
        var scene = ShareSceneDefinition();
        AddAnnotationItems(scene);
        if (config.FindSource(Camera) is { Kind: SourceKind.Camera }) AddCameraCorner(scene, corner ?? CameraCornerBox);
        config.Scenes.Add(scene);
    }

    /// <summary>Adds the sources of the windows chosen for the halves of Split Screen, after Free share's.</summary>
    private static void AddSplitWindows(StudioConfig config)
    {
        foreach (var id in new[] { SplitLeft, SplitRight })
        {
            if (config.FindSource(id) is not null) continue;
            var after = config.Sources.FindLastIndex(s => s.Id is Share or SplitLeft or App);
            config.Sources.Insert(after < 0 ? config.Sources.Count : after + 1, SplitSource(id));
        }
        if (config.FindScene(SplitScene) is { Description: "Slides left, code right" } split) split.Description = SplitDescription;
    }

    /// <summary>A hotkey the user already gave to something else stays there; the new tool starts without one.</summary>
    private static void DropTakenHotkeys(StudioConfig config)
    {
        var taken = config.Scenes.Select(s => s.Hotkey)
            .Concat([config.CameraHotkey, config.DrawHotkey, config.ClearInkHotkey])
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // In the order they came: an older tool keeps its key when a newer one starts with the same.
        config.ZoomHotkey = Free(config.ZoomHotkey);
        config.SpotlightHotkey = Free(config.SpotlightHotkey);
        config.WhiteboardHotkey = Free(config.WhiteboardHotkey);
        config.BreakHotkey = Free(config.BreakHotkey);
        config.RecordHotkey = Free(config.RecordHotkey);
        config.SnapshotHotkey = Free(config.SnapshotHotkey);
        config.NextPartHotkey = Free(config.NextPartHotkey);
        config.TimerHotkey = Free(config.TimerHotkey);
        config.CompactHotkey = Free(config.CompactHotkey);

        string Free(string? hotkey) => string.IsNullOrWhiteSpace(hotkey) || !taken.Add(hotkey) ? "" : hotkey;
    }

    /// <summary>
    /// Presentation + Camera is gone: Presentation shows the camera with its own switch. If that scene was on air,
    /// Presentation takes over with its camera on, so viewers keep seeing the slides and the teacher. In OBS the
    /// old scene is left as it is; nothing uses it.
    /// </summary>
    private static void RemoveCameraScene(StudioConfig config)
    {
        var presentation = config.Scenes.FirstOrDefault(s => s.Key == PresentationKey);
        if (presentation is null || config.Scenes.RemoveAll(s => s.Key == OldCameraSceneKey) == 0) return;
        if (config.LiveScene != OldCameraSceneKey) return;
        config.LiveScene = presentation.Key;
        presentation.CameraOn = presentation.HasCameraSwitch;
    }

    private static SceneDefinition Scene(string key, string obsName, string display, string icon, string hotkey,
        string description, params SceneItemDefinition[] items) => new()
    {
        Key = key, ObsName = obsName, DisplayName = display, Icon = icon, Hotkey = hotkey,
        Description = description, Items = [.. items],
    };
}
