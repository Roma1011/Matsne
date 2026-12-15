using System.IO;
using System.Windows;
using System.Windows.Media;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.Tests;

/// <summary>Arranging a scene with the mouse: its windows, the camera, and a logo, a text or one more window over them.</summary>
public static class ArrangeTests
{
    [Test]
    public static void ThingsHoldAtTheEdgesAndTheMiddleOfOthers()
    {
        var (box, x, y) = ArrangeViewModel.Snap(new Box(5, 300, 200, 100), [], 8, 1920, 1080);
        Check.Equal(new Box(0, 300, 200, 100), box);
        Check.That(x == 0 && y is null, "a line at the wrong place");
        (box, x, y) = ArrangeViewModel.Snap(new Box(863, 494, 200, 100), [], 8, 1920, 1080);
        Check.Equal(new Box(860, 490, 200, 100), box, "not in the middle");
        Check.That(x == 960 && y == 540, "no lines in the middle");
        (box, _, _) = ArrangeViewModel.Snap(new Box(604, 700, 200, 100), [new Box(400, 200, 200, 300)], 8, 1920, 1080);
        Check.Equal(600.0, box.X, "not beside the other one");
        (box, x, y) = ArrangeViewModel.Snap(new Box(300, 300, 200, 100), [], 8, 1920, 1080);
        Check.That(box == new Box(300, 300, 200, 100) && x is null && y is null, "it is held where nothing is");
        // The nearest one wins.
        (box, _, _) = ArrangeViewModel.Snap(new Box(604, 700, 200, 100), [new Box(400, 200, 198, 300), new Box(603, 0, 50, 50)], 8, 1920, 1080);
        Check.Equal(603.0, box.X);
    }

    [Test]
    public static void ALogoAndATextLieOverTheScene() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var red = new TestWindow("Red window", Colors.Red);
        await SceneTests.AddWindowAsync(main, "Game", red);
        await SceneTests.ShowAsync(main, "Game");
        var scene = main.Studio.LiveScene!;
        var logo = Path.Combine(folder, "logo.png");
        SceneTests.SavePicture(logo, Colors.Blue, 400, 200);

        var vm = new ArrangeViewModel(main, scene) { AskForPicture = () => logo };
        vm.Stage.Start();
        Check.That(vm.IsLive && vm.Note.StartsWith("Viewers see", StringComparison.Ordinal), vm.Note);
        var game = main.Studio.Config.FindSource(main.Studio.PartsOf(scene).Single())!.DisplayName;
        Check.Sequence([game], vm.Parts.Select(p => p.Name));
        vm.AddPictureCommand.Execute(null);
        Check.That(vm.Problem is null && vm.Selected is { IsExtra: true }, vm.Problem ?? "the new picture is not chosen");
        Check.Sequence(["logo", game], vm.Parts.Select(p => p.Name), "the front one is not first");
        var part = vm.Selected!;
        Check.Equal(new Box(1920 - 48 - 384, 48, 384, 192), part.Item!.Box);
        await Task.Delay(100);
        Check.Equal(Colors.Blue, await SceneTests.ColorAsync(main, folder, 1700, 150));
        Check.Equal(Colors.Red, await SceneTests.ColorAsync(main, folder, 960, 540));

        // The file may go: ShowBright has its own.
        File.Delete(logo);
        await vm.PutDownAsync(part, new Box(100, 800, 200, 100));
        await Task.Delay(100);
        Check.Equal(Colors.Red, await SceneTests.ColorAsync(main, folder, 1700, 150), "it is still at the old place");
        Check.Equal(Colors.Blue, await SceneTests.ColorAsync(main, folder, 200, 850));
        // It is in the settings, too.
        var again = new StudioConfigStore(folder).LoadOrCreate();
        Check.Equal(new Box(100, 800, 200, 100), again.FindScene(scene.Key)!.Items.Single(i => i.Extra).Box);

        // Over every scene, also one that comes later; and the scene is not "missing something" because of it.
        vm.InEveryScene = true;
        using var green = new TestWindow("Green window", Color.FromRgb(0, 255, 0));
        main.Tools.ToggleWhiteboardCommand.Execute(null);
        await Task.Delay(100);
        Check.Equal(Colors.Blue, await SceneTests.ColorAsync(main, folder, 200, 850), "it is not over the whiteboard");
        vm.InEveryScene = false;
        await Task.Delay(100);
        Check.That(await SceneTests.ColorAsync(main, folder, 200, 850) != Colors.Blue, "what belongs to the scene lies over the whiteboard");
        vm.InEveryScene = true;
        main.Tools.ToggleWhiteboardCommand.Execute(null);
        await SceneTests.AddWindowAsync(main, "Editor", green);
        await SceneTests.ShowAsync(main, "Editor");
        Check.Equal(Colors.Blue, await SceneTests.ColorAsync(main, folder, 200, 850), "it is not over the other scene");
        Check.Equal(Color.FromRgb(0, 255, 0), await SceneTests.ColorAsync(main, folder, 960, 540));
        Check.That(!vm.IsLive, "the first scene is still live");
        Check.Sequence(["logo", game], vm.Parts.Select(p => p.Name));
        vm.InEveryScene = false;
        await Task.Delay(100);
        Check.Equal(Color.FromRgb(0, 255, 0), await SceneTests.ColorAsync(main, folder, 200, 850), "it is over the other scene still");

        vm.AddTextCommand.Execute(null);
        Check.That(vm.IsText && vm.Text == ArrangeViewModel.NewText, "no text to write");
        vm.Text = "Hello";
        vm.OnCard = true;
        vm.Colors.Single(c => c.Name == "Amber").Command.Execute(null);
        Check.Sequence(["Hello", "logo", game], vm.Parts.Select(p => p.Name));
        Check.Equal("Amber", vm.Colors.Single(c => c.IsChosen).Name);
        await SceneTests.ShowAsync(main, "Game");
        var text = vm.Selected!.Item!.Box;
        var card = await SceneTests.ColorAsync(main, folder, (int)(text.X + text.W / 2), (int)(text.Y + 6));
        Check.That(card.R < 40 && card.G < 40 && card.B < 60, $"no card behind the text but {card}");

        // Taken off, it is gone from the picture; when the window closes, from the settings too.
        vm.RemoveCommand.Execute(null);
        vm.Selected = vm.Parts.Single(p => p.Name == "logo");
        vm.RemoveCommand.Execute(null);
        Check.Sequence([game], vm.Parts.Select(p => p.Name));
        vm.Selected = vm.Parts.Single();
        Check.That(!vm.RemoveCommand.CanExecute(null), "what the scene is there for can be taken off");
        vm.Close();
        Check.That(!main.Studio.Config.Sources.Any(s => s.Kind is SourceKind.Text or SourceKind.Picture), "the settings keep what nobody sees");
    });

    [Test]
    public static void TheMouseMovesThingsAndChangesTheirSize() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var red = new TestWindow("Red window", Colors.Red);
        await SceneTests.AddWindowAsync(main, "Game", red);
        await SceneTests.ShowAsync(main, "Game");
        var scene = main.Studio.LiveScene!;
        var vm = new ArrangeViewModel(main, scene);
        vm.Stage.Start();
        vm.Stage.Refresh();
        var surface = new ArrangeSurface { DataContext = vm };
        surface.Measure(new Size(988, 568));
        surface.Arrange(new Rect(0, 0, 988, 568)); // the picture is 960 wide, half of its size, 14 from the edges
        Point At(double x, double y) => new(14 + x / 2, 14 + y / 2);

        // The window fills the picture. Its corner is pulled: it keeps its proportions.
        Check.That(surface.Take(At(1920, 1080)), "the corner can't be taken");
        Check.That(ReferenceEquals(vm.Selected, vm.Parts.Single()), "it is not chosen");
        surface.MoveTo(At(1919, 1080));
        Check.That(!vm.UndoCommand.CanExecute(null), "a shaking hand changes something");
        surface.MoveTo(At(960, 540));
        await surface.PutDownAsync();
        var main1 = scene.Items.Single(i => i.PlacedByHand);
        Check.Equal(new Box(0, 0, 960, 540), main1.Box);
        await Task.Delay(100);
        Check.Equal(Colors.Red, await SceneTests.ColorAsync(main, folder, 480, 270));
        Check.That(await SceneTests.ColorAsync(main, folder, 1500, 800) != Colors.Red, "it is as large as before");

        // Moved near the right edge, it holds there; with a free hand it does not.
        Check.That(surface.Take(At(480, 270)), "it can't be taken in the middle");
        surface.MoveTo(At(480 + 950, 270 + 300));
        await surface.PutDownAsync();
        Check.Equal(new Box(960, 300, 960, 540), main1.Box);
        surface.Take(At(1400, 600));
        surface.MoveTo(At(1390, 600), hold: false);
        await surface.PutDownAsync();
        Check.Equal(new Box(950, 300, 960, 540), main1.Box);
        // Never out of the picture.
        surface.Take(At(1400, 600));
        surface.MoveTo(At(5000, 5000));
        await surface.PutDownAsync();
        Check.Equal(new Box(960, 540, 960, 540), main1.Box);
        Check.That(!surface.Take(At(200, 200)) && vm.Selected is null, "a click beside everything chooses something");

        // The pen's ink goes with its window.
        Check.That(scene.Items.Single(i => i.OverlayOf is not null).OverlayOf == main1.SourceId, "the ink belongs to nothing");

        // One step back at a time, to the very beginning.
        vm.UndoCommand.Execute(null);
        Check.Equal(new Box(950, 300, 960, 540), scene.Items.Single(i => i.PlacedByHand).Box);
        vm.UndoCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        Check.That(!vm.UndoCommand.CanExecute(null) && !scene.Items.Any(i => i.PlacedByHand), "not everything is taken back");
        await Task.Delay(100);
        Check.Equal(Colors.Red, await SceneTests.ColorAsync(main, folder, 1500, 800));

        // The arrow keys, and Reset.
        vm.Selected = vm.Parts.Single();
        await vm.PutDownAsync(vm.Selected, new Box(100, 100, 960, 540));
        vm.Nudge(2, 0, first: true);
        vm.Nudge(2, 0, first: false);
        Check.Equal(new Box(104, 100, 960, 540), scene.Items.Single(i => i.PlacedByHand).Box);
        vm.UndoCommand.Execute(null);
        Check.Equal(new Box(100, 100, 960, 540), scene.Items.Single(i => i.PlacedByHand).Box, "a held key is more than one step");
        vm.ResetCommand.Execute(null);
        Check.That(!vm.ResetCommand.CanExecute(null) && !scene.Items.Any(i => i.PlacedByHand), "Reset leaves something");
        vm.Close();
    });

    [Test]
    public static void OneMoreWindowLiesOverTheScene() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var red = new TestWindow("Red window", Colors.Red);
        await SceneTests.AddWindowAsync(main, "Game", red);
        await SceneTests.ShowAsync(main, "Game");
        var scene = main.Studio.LiveScene!;
        var blue = new TestWindow("Chat", Colors.Blue);
        try
        {
            var vm = new ArrangeViewModel(main, scene) { FindWindows = SceneTests.Open(main, red, blue) };
            vm.Stage.Start();
            Check.Sequence(["Red window", "Chat"], vm.OpenWindows().Select(w => w.Title));
            vm.OpenWindows()[0].Command.Execute(null);
            await SceneTests.Until(() => vm.Problem is not null, "the same window can be there twice");
            Check.That(!vm.UndoCommand.CanExecute(null), "there is something to take back");
            vm.OpenWindows()[1].Command.Execute(null);
            await SceneTests.Until(() => vm.Parts.Count == 2, "the chat is not in the picture: " + vm.Problem);
            var chat = vm.Selected!;
            Check.That(chat is { IsExtra: true }, "the new window is not chosen");
            Check.Equal(new Box(48, 48, 640, 360), chat.Item!.Box);
            await SceneTests.Until(() => main.Studio.Live.WindowOf(chat.Source!.Id)?.Frames.Sequence > 0, "the chat has no picture");
            await Task.Delay(300);
            Check.Equal(Colors.Blue, await SceneTests.ColorAsync(main, folder, 300, 200));
            Check.Equal(Colors.Red, await SceneTests.ColorAsync(main, folder, 960, 800));

            // Another program in the scene: the place it was given and what lies over it stay.
            await vm.PutDownAsync(vm.Parts[1], new Box(0, 0, 1600, 900));
            using var green = new TestWindow("Green window", Color.FromRgb(0, 255, 0));
            var change = new AddSceneViewModel(main, scene, SceneTests.Open(main, green));
            change.PickCommand.Execute(change.Choices.Single(c => c.Title == "Green window"));
            await SceneTests.DoneAsync(change);
            await SceneTests.Until(() => main.Studio.Live.WindowOf(main.Studio.PartsOf(scene).Single())?.Frames.Sequence > 0, "no picture of the other program");
            await Task.Delay(300);
            Check.Equal(Colors.Blue, await SceneTests.ColorAsync(main, folder, 300, 200), "the chat went with the old program");
            Check.Equal(Color.FromRgb(0, 255, 0), await SceneTests.ColorAsync(main, folder, 1500, 800));
            Check.That(await SceneTests.ColorAsync(main, folder, 1800, 1000) != Color.FromRgb(0, 255, 0), "the place of the program is forgotten");
            Check.Equal(1, main.Studio.PartsOf(scene).Count, "the chat counts as the scene's program");

            // The chat is closed: the scene itself is still whole.
            blue.Dispose();
            await main.SyncAsync(force: true);
            Check.That(main.LiveName == "Game" && main.ErrorText is null, "the scene suffers from a closed chat");
            vm.Close();
        }
        finally { blue.Dispose(); }
    });

    [Test]
    public static void TheCameraIsPlacedForEveryScene() => PanelTests.InPanel(async (main, _) =>
    {
        var config = main.Studio.Config;
        var camera = config.FindSource(StudioDefaults.Camera)!;
        (camera.Kind, camera.Color) = (SourceKind.Color, "#FF0000");
        var scene = config.PanelScenes().First(s => s != main.Studio.LiveScene && s.HasCameraSwitch);
        scene.CameraOn = true;
        main.Studio.SaveConfig();
        var vm = new ArrangeViewModel(main, scene);
        vm.Stage.Start();
        var part = vm.Parts.Single(p => p.IsCamera);
        vm.Selected = part;
        Check.Equal("The camera has this place in every scene.", vm.SelectedHint);
        var before = config.Scenes.SelectMany(s => s.Items).Where(i => i.CameraCorner).Select(i => i.Box).Distinct().Single();
        vm.Remember();
        await vm.PutDownAsync(part, new Box(100, 500, 480, 270));
        Check.Equal(new Box(100, 500, 480, 270), config.Scenes.SelectMany(s => s.Items).Where(i => i.CameraCorner).Select(i => i.Box).Distinct().Single(), "the scenes don't agree");
        Check.Equal(new Box(100, 500, 480, 270), scene.PlacementOf(part.Item!));
        vm.UndoCommand.Execute(null);
        Check.Equal(before, config.Scenes.SelectMany(s => s.Items).Where(i => i.CameraCorner).Select(i => i.Box).Distinct().Single(), "Undo forgets the other scenes");
        vm.Close();
    });

    [Test]
    public static void ATextKeepsTheSizeOfItsLetters() => PanelTests.InPanel(async (main, _) =>
    {
        await Task.Yield();
        var vm = new ArrangeViewModel(main, main.Studio.LiveScene!);
        var (small, large) = (new Size(100, 50), new Size(300, 50));
        Check.Equal(new Box(48, 900, 600, 100), vm.Regrown(new Box(48, 900, 200, 100), small, large), "left");
        Check.Equal(new Box(1272, 900, 600, 100), vm.Regrown(new Box(1672, 900, 200, 100), small, large), "right");
        Check.Equal(new Box(660, 900, 600, 100), vm.Regrown(new Box(860, 900, 200, 100), small, large), "middle");
        Check.Equal(new Box(48, 800, 200, 200), vm.Regrown(new Box(48, 900, 200, 100), small, new Size(100, 100)), "a second line goes up from the bottom");
        var wide = vm.Regrown(new Box(48, 900, 200, 100), small, new Size(5000, 50));
        Check.That(wide.W <= 1920 && wide.X >= 0, "a long text leaves the picture");
        vm.AddTextCommand.Execute(null);
        vm.Text = "a";
        vm.Text = "ab";
        vm.Text = "abc";
        vm.UndoCommand.Execute(null);
        Check.Equal(ArrangeViewModel.NewText, vm.Text, "typing is more than one step");
        vm.UndoCommand.Execute(null);
        Check.That(!vm.Parts.Any(p => p.IsText), "the text itself is not taken back");
        vm.Close();
    });
}
