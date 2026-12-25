using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Tests;

/// <summary>The panel is empty until the user fills it: every kind of tile, their order, and what becomes of older panels.</summary>
public static class SceneTests
{
    [Test]
    public static void ANewPanelIsEmptyAndFilledByTheUser() => PanelTests.InPanel(null, async (main, folder) =>
    {
        Check.That(main.HasNoTiles && main.Tiles.Count == 0 && !main.HasEarlierScenes, "a new panel has something on it");
        Check.Equal("Nothing is live", main.LiveName);
        Check.That(main.LiveHint.StartsWith("Add what", StringComparison.Ordinal), main.LiveHint);
        Check.Sequence(["background", "share", "camera", "annotations"], main.Studio.Config.Sources.Select(s => s.Id));

        var empty = await PanelTests.SnapshotAsync(main, folder);
        var add = new AddSceneViewModel(main, open: () => []);
        Check.Equal(9, add.Kinds.Count);
        foreach (var title in new[] { "Whiteboard", "Break", "Free share", "PowerPoint slides", "Clean browser", "Camera" }) await AddAsync(main, title);
        Check.Sequence(["Whiteboard", "Break", "Free share", "PowerPoint slides", "Clean browser", "Camera"], Names(main));
        Check.That(main.Tiles[^1] is AddTile, "nothing to click for the next one");
        Check.Equal("Nothing is live", main.LiveName, "adding puts something on air");
        var after = await PanelTests.SnapshotAsync(main, folder);
        Check.That(PanelTests.Bytes(empty).AsSpan().SequenceEqual(PanelTests.Bytes(after)), "viewers see something else after adding");
        Check.That(main.LiveHint.StartsWith("Click a scene", StringComparison.Ordinal), main.LiveHint);

        add = new AddSceneViewModel(main, open: () => []);
        Check.Sequence(["A program", "Two side by side", "Picture"], add.Kinds.Where(k => k.CanAdd).Select(k => k.Title), "these can be added again");
        var again = new StudioConfigStore(folder).LoadOrCreate();
        Check.Sequence(main.Studio.Config.Tiles, again.PanelKeys());
        Check.Equal(6, again.Tiles.Count);
        Check.Sequence(["Ctrl+Alt+F1", "Ctrl+Alt+F2", "Ctrl+Alt+F3"], again.PanelScenes().Select(s => s.Hotkey));
        foreach (var scene in again.PanelScenes().Where(s => s.Type != SceneType.Camera))
            Check.That(scene.Items.Any(i => i.CameraCorner) && scene.Items.Any(i => i.OverlayOf is not null), $"{scene.DisplayName} has no camera or no pen");
    });

    [Test]
    public static void AWindowIsAddedAndShownAtAClick() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var red = new TestWindow("Red window", Colors.Red);
        var add = new AddSceneViewModel(main, open: Open(main, red));
        add.Enter(SceneType.Window);
        Check.That(add.OffersWindows && !add.ConfirmCommand.CanExecute(null), "it can be added before a window is chosen");
        var choice = add.Choices.Single();
        add.PickCommand.Execute(choice);
        Check.Equal("Chosen", choice.Mark);
        await Until(() => add.Name.Length > 0 && !add.Name.EndsWith(".exe", StringComparison.Ordinal), "it has no name");
        add.Name = "My game";
        await DoneAsync(add);
        Check.Sequence(["My game"], Names(main));
        Check.Equal("Nothing is live", main.LiveName);

        await ShowAsync(main, "My game");
        Check.Equal(Colors.Red, await ColorAsync(main, folder, 960, 540));
        // At the next start it is live again, in the same window.
        var again = new StudioConfigStore(folder).LoadOrCreate();
        Check.Equal("My game", again.FindScene(again.LiveScene!)!.DisplayName);
    });

    [Test]
    public static void TwoWindowsOfOneProgramStayApart() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var blue = new TestWindow("Blue window", Colors.Blue);
        var red = new TestWindow("Red window", Colors.Red);
        foreach (var (window, name) in new[] { (red, "First"), (blue, "Second") }) await AddWindowAsync(main, name, window);
        await ShowAsync(main, "First");
        Check.Equal(Colors.Red, await ColorAsync(main, folder, 960, 540));
        await ShowAsync(main, "Second");
        Check.Equal(Colors.Blue, await ColorAsync(main, folder, 960, 540));

        // The first one closes: the other window of the same program must not take its place.
        red.Dispose();
        await main.SyncAsync();
        await main.SyncAsync();
        var first = main.Studio.Config.PanelScenes().First();
        var taken = main.Studio.WindowNow(main.Studio.PartsOf(first)[0]);
        Check.That(taken is null, $"the scene shows a window nobody chose for it: {taken?.Title}, {(WindowGeometry.Exists(taken?.Handle ?? 0) ? "open" : "closed")}");
        SceneDefinition? asked = null;
        main.AddSceneRequested += scene => asked = scene;
        main.Scenes[0].SwitchCommand.Execute(first.Key);
        await Until(() => asked == first, "nobody is asked for another window");
        Check.Equal("Second", main.LiveName, "viewers get an empty picture");

        // Opened again, it is found by itself.
        using var green = new TestWindow("Another window", Colors.Lime);
        await Task.Delay(250);
        await main.SyncAsync();
        await ShowAsync(main, "First");
        Check.Equal(Colors.Lime, await ColorAsync(main, folder, 960, 540));
        await ShowAsync(main, "Second");
        Check.Equal(Colors.Blue, await ColorAsync(main, folder, 960, 540));
    });

    [Test]
    public static void TwoWindowsAreShownSideBySide() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var red = new TestWindow("Red window", Colors.Red);
        using var blue = new TestWindow("Blue window", Colors.Blue);
        var add = new AddSceneViewModel(main, open: Open(main, red, blue));
        add.Enter(SceneType.Split);
        var (first, second) = (add.Choices.Single(c => c.Title == "Red window"), add.Choices.Single(c => c.Title == "Blue window"));
        Check.That(add.Choices.Any(c => c.SourceId == StudioDefaults.Slides), "the slides can't be chosen");
        add.PickCommand.Execute(first);
        Check.That(add.IsRightActive && !add.ConfirmCommand.CanExecute(null), "the right half is next");
        add.PickCommand.Execute(first);
        Check.Sequence([null, "Right"], [add.IsLeftActive ? null : "left is not next", first.Mark], "one window is on both halves");
        add.PickCommand.Execute(second);
        Check.Sequence(["Right", "Left"], [first.Mark!, second.Mark!]);
        add.SwapCommand.Execute(null);
        add.Name = "Both";
        await DoneAsync(add);
        await ShowAsync(main, "Both");
        Check.Equal((Colors.Red, Colors.Blue), (await ColorAsync(main, folder, 480, 540), await ColorAsync(main, folder, 1440, 540)));

        // Changed afterwards: only the right half, with everything else as it was.
        var scene = main.Studio.Config.PanelScenes().Single();
        var corner = scene.Items.Single(i => i.CameraCorner);
        using var green = new TestWindow("Green window", Colors.Lime);
        var edit = new AddSceneViewModel(main, scene, Open(main, red, blue, green));
        Check.Sequence(["Red window", "Blue window"], [edit.LeftName, edit.RightName]);
        edit.RightCommand.Execute(null);
        edit.PickCommand.Execute(edit.Choices.Single(c => c.Title == "Green window"));
        await DoneAsync(edit);
        await Until(() => main.Studio.Live.WindowOf(main.Studio.PartsOf(scene)[1])?.Frames.Sequence > 0, "no picture of the new window");
        await Task.Delay(300);
        Check.Equal((Colors.Red, Colors.Lime), (await ColorAsync(main, folder, 480, 540), await ColorAsync(main, folder, 1440, 540)));
        Check.That(ReferenceEquals(corner, scene.Items.Single(i => i.CameraCorner)), "the camera of the scene was reset");
        Check.Equal(2, main.Studio.Config.Sources.Count(s => s.OneWindow), "the window that is no longer shown is still followed");
    });

    [Test]
    public static void APictureStaysWhenItsFileIsGone() => PanelTests.InPanel(null, async (main, folder) =>
    {
        var file = Path.Combine(folder, "Welcome.png");
        SavePicture(file, Colors.Lime, 640, 360);
        var add = new AddSceneViewModel(main, open: () => []) { AskForPicture = () => null };
        add.Kinds.Single(k => k.Title == "Picture").Command.Execute(null);
        Check.That(add.IsChoosingKind, "no picture was chosen, but the page changed");
        File.WriteAllText(Path.Combine(folder, "text.png"), "no picture");
        add.AskForPicture = () => Path.Combine(folder, "text.png");
        add.Kinds.Single(k => k.Title == "Picture").Command.Execute(null);
        Check.That(add.IsChoosingKind && add.Problem!.Contains("text.png"), "a file that is no picture is taken");
        add.AskForPicture = () => file;
        add.Kinds.Single(k => k.Title == "Picture").Command.Execute(null);
        Check.Equal("Welcome", add.Name);
        await DoneAsync(add);
        File.Delete(file);
        await ShowAsync(main, "Welcome");
        Check.Equal(Colors.Lime, await ColorAsync(main, folder, 960, 540));

        // Taken off, the copy is kept for Undo, and is gone at the next start.
        var copies = Path.Combine(folder, "pictures");
        await main.RemoveTileAsync(main.Studio.Config.PanelKeys()[0]);
        Check.Equal(1, Directory.GetFiles(copies).Length);
        await using var next = new StudioController(new StudioConfigStore(folder));
        next.StartBuiltIn();
        Check.Equal(0, Directory.GetFiles(copies).Length, "pictures nobody uses pile up");
    });

    [Test]
    public static void TilesAreArrangedRemovedAndPutBack() => PanelTests.InPanel(null, async (main, folder) =>
    {
        foreach (var title in new[] { "PowerPoint slides", "Whiteboard", "Clean browser", "Break" }) await AddAsync(main, title);
        PanelTileViewModel Tile(string name) => main.Tiles.OfType<PanelTileViewModel>().Single(t => t.Name == name);
        Check.That(!Tile("PowerPoint slides").EarlierCommand.CanExecute(null) && !Tile("Break").LaterCommand.CanExecute(null), "a tile leaves the panel at its end");
        Tile("PowerPoint slides").LaterCommand.Execute(null);
        Check.Sequence(["Whiteboard", "PowerPoint slides", "Clean browser", "Break"], Names(main));
        main.DragTile(LessonPlan.Break, LessonPlan.Whiteboard);
        Check.Sequence(["Break", "Whiteboard", "PowerPoint slides", "Clean browser"], Names(main), "while it is dragged");
        main.ForgetOrder();
        Check.Sequence(["Whiteboard", "PowerPoint slides", "Clean browser", "Break"], Names(main), "the drag was given up");
        main.DragTile(LessonPlan.Break, LessonPlan.Whiteboard);
        main.KeepOrder();
        Check.Sequence(main.Studio.Config.Tiles, new StudioConfigStore(folder).LoadOrCreate().Tiles, "after a restart");

        await ShowAsync(main, "PowerPoint slides");
        var hotkey = main.Scenes[0].Scene.Hotkey;
        Tile("PowerPoint slides").RemoveCommand.Execute(null);
        await Until(() => main.RemovedText is not null, "nothing offers to put it back");
        await Until(() => main.LiveName == "Nothing is live", "the removed scene is still live");
        Check.Sequence(["Break", "Whiteboard", "Clean browser"], Names(main));
        Check.That(new StudioConfigStore(folder).LoadOrCreate().LiveScene is null, "the removed scene is live at the next start");
        main.UndoRemoveCommand.Execute(null);
        await Until(() => main.LiveName == "PowerPoint slides", "it does not come back live");
        Check.Sequence(["Break", "Whiteboard", "PowerPoint slides", "Clean browser"], Names(main));
        Check.Equal(hotkey, main.Scenes[0].Scene.Hotkey);
        Check.That(main.RemovedText is null, "it can be put back twice");

        // The whiteboard works without a tile too, and can be closed then.
        await main.RemoveTileAsync(LessonPlan.Whiteboard);
        Check.Equal(StudioDefaults.WhiteboardHotkey, main.Studio.Config.WhiteboardHotkey);
        main.Tools.IsWhiteboard = true;
        Check.That(main.NeedsWhiteboardRow, "nothing closes the whiteboard");
        main.Tools.IsWhiteboard = false;
        Check.That(!main.NeedsWhiteboardRow, "it is closed");
    });

    [Test]
    public static void ATileIsDraggedOverAnother() => PanelTests.InPanel(null, async (main, folder) =>
    {
        foreach (var title in new[] { "PowerPoint slides", "Whiteboard", "Break" }) await AddAsync(main, title);
        var window = new TeachingStudio.App.Views.MainWindow { DataContext = main, ShowActivated = false, Width = 1100, Height = 720 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var handled = Drag(DragDrop.DragOverEvent, "Break", "PowerPoint slides");
            Check.Equal(DragDropEffects.Move, handled.Effects);
            Check.Sequence(["Break", "PowerPoint slides", "Whiteboard"], Names(main), "while the mouse is over the first tile");
            window.UpdateLayout();
            Check.Equal(DragDropEffects.Move, Drag(DragDrop.DropEvent, "Break", "Break").Effects);
            // A file from Explorer is nothing for the tiles.
            Check.Equal(DragDropEffects.None, Raise(DragDrop.DragOverEvent, new DataObject(DataFormats.FileDrop, new[] { "x.txt" }), "Whiteboard").Effects);
            Check.Sequence(["Break", "PowerPoint slides", "Whiteboard"], Names(main));

            // The tiles have their menu, also for the keyboard.
            var tile = Pictures.Below<System.Windows.Controls.Button>(window).Where(b => b.Name == "More").ToList();
            Check.Equal(3, tile.Count);
            Check.Sequence(["Change Break", "Change PowerPoint slides", "Change Whiteboard"], tile.Select(System.Windows.Automation.AutomationProperties.GetName));
        }
        finally { window.Close(); }

        DragEventArgs Drag(RoutedEvent what, string tile, string over) =>
            Raise(what, new DataObject(typeof(PanelTileViewModel), main.Tiles.OfType<PanelTileViewModel>().Single(t => t.Name == tile)), over);

        DragEventArgs Raise(RoutedEvent what, IDataObject data, string over)
        {
            var target = Pictures.Below<System.Windows.Controls.Grid>(window).Single(g => g.AllowDrop && g.DataContext is PanelTileViewModel t && t.Name == over);
            // Only Windows makes these otherwise, from the real mouse.
            var made = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
                [data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, target, new Point(5, 5)], null)!;
            made.RoutedEvent = what;
            target.RaiseEvent(made);
            Check.That(made.Handled, "the tile does not answer");
            return made;
        }
    });

    [Test]
    public static void ASceneGetsAnotherNameAndHotkey() => PanelTests.InPanel(null, async (main, _) =>
    {
        foreach (var title in new[] { "PowerPoint slides", "Clean browser" }) await AddAsync(main, title);
        var scene = main.Studio.Config.PanelScenes().First();
        var edit = new AddSceneViewModel(main, scene) { Name = "Clean browser", Hotkey = "Ctrl+Alt+F2" };
        Check.That(edit.IsFixed && !edit.OffersWindows, "the slides have a window to choose");
        edit.ConfirmCommand.Execute(null);
        await Until(() => edit.Problem is not null, "two scenes have the same hotkey");
        Check.That(edit.Problem!.Contains("Clean browser"), edit.Problem);
        edit.Hotkey = "Ctrl+Alt+Shift+F1";
        await DoneAsync(edit);
        Check.Sequence(["Clean browser 2", "Clean browser"], Names(main));
        Check.Equal("Ctrl+Alt+Shift+F1", main.Scenes[0].Scene.Hotkey);
    });

    [Test]
    public static void TheCleanBrowserStartsWhenItIsShown() => PanelTests.InPanel(null, async (main, _) =>
    {
        await AddAsync(main, "Clean browser");
        var started = 0;
        main.StartBrowser = () => $"started {++started}";
        await main.SyncAsync();
        if (main.Studio.WindowNow(StudioDefaults.Browser) is not null) return; // one is open on this computer
        await ShowAsync(main, "Clean browser");
        await Until(() => started == 1, "nobody started the browser");
    });

    /// <summary>What the camera step of the setup guide does, without switching a camera on.</summary>
    [Test]
    public static void TheGuideFindsAPlaceForTheCameraOnAnEmptyPanel() => PanelTests.InPanel(null, async (main, folder) =>
    {
        var studio = main.Studio;
        var scene = studio.SceneShowingLargest(StudioDefaults.Camera) ?? studio.SceneWithCorner(StudioDefaults.Camera);
        Check.Equal(StudioDefaults.ShareScene, scene?.Key);
        await studio.PutOnAirAsync(scene!);
        Check.Equal(scene!.ObsName, studio.CurrentProgramScene);
        studio.TakeOffAir();
        await Until(() => main.LiveName == "Nothing is live", "something stays live after the guide");
        Check.That(new StudioConfigStore(folder).LoadOrCreate().LiveScene is null, "it is live at the next start");
        Check.That(main.HasNoTiles, "the guide put something on the panel");
    });

    [Test]
    public static void AnOpenWindowNoticesThatItsSceneIsGone() => PanelTests.InPanel(null, async (main, _) =>
    {
        // As when an AI assistant takes a scene off while the user has it open.
        await AddAsync(main, "PowerPoint slides");
        var config = main.Studio.Config;
        var scene = config.Scenes.Single(s => s.Type == SceneType.Slides);
        var closed = false;
        var window = new AddSceneWindow(main, new AddSceneViewModel(main, scene)) { ShowActivated = false };
        window.Closed += (_, _) => closed = true;
        window.Show();
        config.Sources.Add(new SourceDefinition { Id = "mine", ObsName = "Mine", Kind = SourceKind.Color, Color = "#FF0000" });
        var sources = new SourceManagerViewModel(main);
        Check.Sequence(["Mine"], sources.Sources.Where(s => s.Id == "mine").Select(s => s.Name));
        await main.RemoveTileAsync(scene.Key);
        Check.That(closed, "a scene that is gone can still be changed");
        Check.That(sources.Sources.All(s => s.Id != StudioDefaults.Slides), "Sources still shows what is gone");

        // Gone while the question is open whether to remove it.
        sources.Selected = sources.Sources.Single(s => s.Id == "mine");
        sources.AskToRemove = _ =>
        {
            config.Sources.RemoveAll(s => s.Id == "mine");
            main.Studio.SaveConfig();
            return true;
        };
        sources.RemoveCommand.Execute(null);
        await Task.Delay(100);
        Check.That(main.ErrorText is null && sources.Sources.All(s => s.Id != "mine"), "an answer that comes too late is an error: " + main.ErrorText);
        sources.Close();
    });

    [Test]
    public static void OnlyWhatViewersCouldSeeIsLookedFor() => PanelTests.InPanel(null, async (main, _) =>
    {
        await AddAsync(main, "PowerPoint slides");
        await main.SyncAsync();
        Check.Sequence(["background", "share", "camera", "annotations", "slides"], main.Studio.LastStatuses.Select(s => s.SourceId));
        Check.Sequence(["Background", "Free share window", "Camera", "Pen", "PowerPoint"], new SourceManagerViewModel(main).Sources.Select(s => s.Name).Select(n => n switch
        {
            _ when n.Contains("PowerPoint", StringComparison.Ordinal) => "PowerPoint",
            _ when n.Contains("share", StringComparison.OrdinalIgnoreCase) => "Free share window",
            _ when n.Contains("Camera", StringComparison.Ordinal) => "Camera",
            _ when n.Contains("Background", StringComparison.Ordinal) => "Background",
            _ => "Pen",
        }));
    });

    [Test]
    public static void OldPanelsAreEmptiedAndCanBeBroughtBack()
    {
        var folder = Directory.CreateTempSubdirectory("ts-scenes").FullName;
        try
        {
            StudioConfig Upgraded(Action<StudioConfig> change)
            {
                var store = new StudioConfigStore(folder);
                var old = StudioDefaults.CreateReady();
                (old.Version, old.Tiles, old.LiveScene) = (15, [], "coding");
                old.Scenes[1].CameraOn = true;
                change(old);
                File.WriteAllText(store.ConfigPath, JsonSerializer.Serialize(old));
                return store.LoadOrCreate();
            }
            var now = Upgraded(_ => { });
            Check.Equal(0, now.PanelKeys().Count, "the ready-made scenes are still there");
            Check.That(now.LiveScene is null, "a scene that is gone is live");
            Check.Sequence([StudioDefaults.ShareScene], now.Scenes.Select(s => s.Key), "Free share works without a tile");
            Check.That(File.Exists(Path.Combine(folder, "studio.json.v15.bak")), "no copy of the old settings");
            StudioDefaults.BringBackEarlier(now);
            Check.Sequence(["presentation", "coding", "database", "browser", "split", "fullscreen", "share", "whiteboard", "break"], now.PanelKeys());
            Check.That(now.FindScene("coding")!.CameraOn && now.FindScene("coding")!.Hotkey == "Ctrl+Alt+F2", "it came back changed");
            Check.That(now.Earlier is null, "it can be brought back twice");

            // What the user made their own stays.
            now = Upgraded(c =>
            {
                c.Lessons.Add(new LessonPlan { Name = "SQL", Parts = [new LessonPart { Show = "database" }, new LessonPart { Show = LessonPlan.Break }] });
                c.Scenes[0].DisplayName = "My slides";
                c.FindSource(StudioDefaults.App)!.Match = new WindowMatchRule { Executables = ["game.exe"] };
            });
            Check.Sequence(["presentation", "database", "fullscreen", "break"], now.PanelKeys());
            // Something new has a hotkey of an old scene by now, and keeps it.
            now.Scenes.Add(new SceneDefinition { Key = "new", ObsName = "New", DisplayName = "New", Hotkey = "Ctrl+Alt+F2" });
            StudioDefaults.BringBackEarlier(now);
            Check.Equal(("Ctrl+Alt+F2", ""), (now.FindScene("new")!.Hotkey, now.FindScene("coding")!.Hotkey));
            Check.Equal(10, now.PanelKeys().Distinct().Count());

            now = Upgraded(c => c.Engine = OutputEngine.Obs);
            Check.Equal(7, now.PanelKeys().Count, "OBS has all these scenes, so they stay");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public static void TheOldScenesComeBackWithOneClick()
    {
        var old = StudioDefaults.CreateReady();
        old.Version = 15;
        PanelTests.InPanel(old, async (main, _) =>
        {
            Check.That(main.HasNoTiles && main.HasEarlierScenes, "nothing to bring back");
            main.BringBackCommand.Execute(null);
            await Until(() => main.Tiles.Count == 10, "the scenes don't come back");
            Check.Equal("Presentation", Names(main).First());
            Check.That(!main.HasEarlierScenes && main.LiveName == "Nothing is live", "something is live by itself");
        });
    }

    // ------------------------------------------------------------------

    internal static IEnumerable<string> Names(MainViewModel main) => main.Tiles.OfType<PanelTileViewModel>().Select(t => t.Name);

    /// <summary>One of the kinds that need no choice.</summary>
    private static async Task AddAsync(MainViewModel main, string title)
    {
        var before = main.Tiles.Count;
        var add = new AddSceneViewModel(main, open: () => []);
        var done = false;
        add.Done += () => done = true;
        add.Kinds.Single(k => k.Title == title).Command.Execute(null);
        await Until(() => done, $"“{title}” is not added");
        add.Close();
        Check.That(main.Tiles.Count > before, $"“{title}” has no tile");
    }

    internal static async Task AddWindowAsync(MainViewModel main, string name, TestWindow window)
    {
        var add = new AddSceneViewModel(main, open: Open(main, window));
        add.Enter(SceneType.Window);
        add.PickCommand.Execute(add.Choices.Single());
        add.Name = name;
        await DoneAsync(add);
    }

    internal static async Task DoneAsync(AddSceneViewModel add)
    {
        var done = false;
        add.Done += () => done = true;
        Check.That(add.ConfirmCommand.CanExecute(null), "it can't be added: " + add.Hint);
        add.ConfirmCommand.Execute(null);
        await Until(() => done || add.Problem is not null, "it is not added");
        Check.That(add.Problem is null, add.Problem ?? "");
        add.Close();
    }

    /// <summary>Clicks a tile, and waits until its picture is there.</summary>
    internal static async Task ShowAsync(MainViewModel main, string name)
    {
        var tile = main.Scenes.Single(s => s.DisplayName == name);
        tile.SwitchCommand.Execute(tile.Key);
        await Until(() => main.LiveName == name, $"“{name}” does not go live");
        await Until(() => main.Studio.PartsOf(tile.Scene).All(id => main.Studio.WindowNow(id) is null || main.Studio.Live.WindowOf(id)?.Frames.Sequence > 0), $"no picture of “{name}”");
        await Task.Delay(700); // it fades in
    }

    internal static Func<IReadOnlyList<WindowInfo>> Open(MainViewModel main, params TestWindow[] windows) =>
        () => [.. windows.Select(w => main.Studio.Windows.Describe(w.Handle)).OfType<WindowInfo>()];

    internal static async Task<Color> ColorAsync(MainViewModel main, string folder, int x, int y)
    {
        var picture = await PanelTests.SnapshotAsync(main, folder);
        var (bytes, at) = (PanelTests.Bytes(picture), (y * picture.PixelWidth + x) * 4);
        // Capturing may change a colour by a step.
        byte Whole(byte value) => value > 240 ? (byte)255 : value < 15 ? (byte)0 : value;
        return Color.FromRgb(Whole(bytes[at + 2]), Whole(bytes[at + 1]), Whole(bytes[at]));
    }

    internal static async Task Until(Func<bool> isSo, string otherwise, int seconds = 5)
    {
        for (var i = 0; i < seconds * 20 && !isSo(); i++) await Task.Delay(50);
        Check.That(isSo(), otherwise);
    }

    internal static void SavePicture(string file, Color color, int width, int height)
    {
        var picture = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        picture.WritePixels(new Int32Rect(0, 0, width, height), Enumerable.Repeat(color.R << 16 | color.G << 8 | color.B, width * height).ToArray(), width * 4, 0);
        using var stream = File.Create(file);
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(stream);
    }
}

/// <summary>A window of one colour behind all others, standing in for a program.</summary>
internal sealed class TestWindow : IDisposable
{
    private readonly Window _window;

    public TestWindow(string title, Color color, bool frame = false)
    {
        _window = new Window
        {
            Title = title, WindowStyle = frame ? WindowStyle.SingleBorderWindow : WindowStyle.None, ResizeMode = frame ? ResizeMode.CanResize : ResizeMode.NoResize, Width = 960, Height = 540, Left = 0, Top = 0,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, Background = new SolidColorBrush(color),
        };
        _window.SourceInitialized += (_, _) => ToTheBack();
        _window.Show();
        ToTheBack();
        _ = PaintAgainAsync();
    }

    /// <summary>
    /// When the graphics card is very busy, Windows can keep a new window black, on the screen too, until it is painted
    /// again. A program that is used does that by itself; this still window has to be told.
    /// </summary>
    private async Task PaintAgainAsync()
    {
        foreach (var wait in new[] { 150, 350 })
        {
            await Task.Delay(wait);
            if (PresentationSource.FromVisual(_window) is not null) InvalidateRect(Handle, IntPtr.Zero, false);
        }
    }

    public IntPtr Handle => new WindowInteropHelper(_window).Handle;
    public void Dispose() => _window.Close();
    private void ToTheBack() => SetWindowPos(Handle, 1, 0, 0, 0, 0, 0x13);

    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr window, IntPtr area, bool erase);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
