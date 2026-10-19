using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.Tests;

/// <summary>The panel without its windows: what its buttons do, and what then is in the students' picture.</summary>
public static class PanelTests
{
    [Test]
    public static void LinksGetWhatPeopleLeaveOut()
    {
        Check.Equal("https://meet.google.com/abc-defg", CardsViewModel.AsAddress(" meet.google.com/abc-defg "));
        Check.Equal("http://localhost:5000", CardsViewModel.AsAddress("http://localhost:5000"));
        foreach (var text in new[] { "page 12", "teacher@example.com", "homework", "", ".net" })
            Check.Equal(text, CardsViewModel.AsAddress(text));
    }

    [Test]
    public static void TheCameraStaysInsideThePictureInEveryCorner()
    {
        foreach (var shape in Enum.GetValues<CameraShape>())
        for (var size = 0; size < 3; size++)
        for (var corner = 0; corner < 4; corner++)
        {
            var box = CameraCornerViewModel.BoxOf(corner, size, shape, 1920, 1080);
            Check.That(box.X >= 0 && box.Y >= 0 && box.X + box.W <= 1920 && box.Y + box.H <= 1080, $"{shape}, size {size}, corner {corner} is outside: {box}");
            Check.Equal(corner % 2 == 1, box.X + box.W / 2 > 960, "left or right");
            Check.Equal(corner >= 2, box.Y + box.H / 2 > 540, "top or bottom");
            if (shape == CameraShape.Circle) Check.Equal(box.W, box.H, "a circle is as wide as high");
        }
    }

    [Test]
    public static void TheCameraIsDraggedToAnyPlace() => InPanel(async (main, folder) =>
    {
        // A red card stands in for the camera, so that no test switches a real one on.
        var config = main.Studio.Config;
        var camera = config.FindSource(StudioDefaults.Camera)!;
        (camera.Kind, camera.Color) = (SourceKind.Color, "#FF0000");
        var surface = new System.Windows.Controls.Border();
        surface.Measure(new Size(1000, 540)); // the picture is 960 wide on it, with a bar of 20 on both sides
        surface.Arrange(new Rect(0, 0, 1000, 540));
        var frame = new System.Windows.Controls.Border();
        var drag = new CameraDrag(surface, () => main.Corner, frame);
        Check.That(!drag.Hover(new Point(20 + 850, 80)), "a camera that is off can't be taken");

        var live = main.Studio.LiveScene!;
        live.CameraOn = true;
        main.Studio.SaveConfig();
        await Task.Delay(800); // the first scene fades in
        var start = main.Corner.Shown!;
        Check.Equal(StudioDefaults.CameraCornerBox, start);
        async Task<bool> RedAt(double x, double y)
        {
            var picture = await SnapshotAsync(main, folder);
            var at = ((int)y * picture.PixelWidth + (int)x) * 4;
            var bytes = Bytes(picture);
            return bytes[at + 2] > 200 && bytes[at + 1] < 60 && bytes[at] < 60;
        }
        Check.That(await RedAt(1760, 170), "the camera is not at the top right");

        Check.That(!drag.Take(new Point(100, 300)), "there is no camera there");
        Check.That(drag.Take(new Point(20 + 880, 85)), "the camera can't be taken");
        Check.Equal(Visibility.Visible, frame.Visibility);
        drag.MoveTo(new Point(20 + 881, 85));
        Check.That(!drag.IsDragging, "a shaking hand moves the camera");
        drag.MoveTo(new Point(20 + 480, 285)); // 400 to the left and 200 down: twice that in the picture
        Check.That(await RedAt(1760 - 800, 170 + 400) && !await RedAt(1760, 170), "viewers don't see the camera move along");
        Check.Equal(start, main.Studio.CameraCorner, "nothing is saved before it is put down");
        await drag.PutDownAsync();
        var place = new TeachingStudio.Core.Obs.Box(start.X - 800, start.Y + 400, start.W, start.H);
        Check.Equal(place, main.Corner.Shown);
        await Task.Delay(50); // a new layout is drawn with the next frame
        Check.That(await RedAt(1760 - 800, 170 + 400) && !await RedAt(1760, 170), "the camera is not where it was put down");
        Check.That(config.Scenes.SelectMany(s => s.Items).Where(i => i.CameraCorner).All(i => i.Box == place), "the scenes have different places");
        Check.That(main.Corner.Corners.All(c => !c.IsActive), "a corner is marked, but the camera is in none");
        Check.Equal(place, new StudioConfigStore(folder).LoadOrCreate().FindScene(live.Key)!.Items.First(i => i.CameraCorner).Box, "after a restart");

        // Another size keeps the place, and it can't be pushed out of the picture.
        main.Corner.SizeChoices[2].SelectCommand.Execute(null);
        var large = main.Corner.Shown!;
        Check.That(large.H > place.H && Math.Abs(large.X + large.W / 2 - place.X - place.W / 2) <= 1 && Math.Abs(large.Y + large.H / 2 - place.Y - place.H / 2) <= 1, $"the large camera jumped to {large}");
        Check.That(drag.Take(new Point(20 + 480, 285)), "the large camera can't be taken");
        drag.MoveTo(new Point(3000, 3000));
        await drag.PutDownAsync();
        Check.Equal((1920.0, 1080.0), (main.Corner.Shown!.X + large.W, main.Corner.Shown!.Y + large.H));

        main.Corner.Corners[1].SelectCommand.Execute(null);
        Check.Sequence([false, true, false, false], main.Corner.Corners.Select(c => c.IsActive));
        Check.Equal(CameraCornerViewModel.BoxOf(1, 2, config.CameraShape, 1920, 1080), main.Corner.Shown);
    });
    [Test]
    public static void ACameraPutDownByHandStaysOverASmallPicture()
    {
        var scene = new SceneDefinition { CameraOn = true };
        scene.Items.Add(new SceneItemDefinition { SourceId = "slides", Box = new(1500, 80, 400, 225) });
        var corner = new SceneItemDefinition { SourceId = "camera", CameraCorner = true, Box = new(1608, 90, 304, 171) };
        scene.Items.Add(corner);
        Check.Equal(80 + 225 + 16.0, scene.PlacementOf(corner).Y, "the camera makes room for the slides");
        corner.PlacedByHand = true;
        Check.Equal(corner.Box, scene.PlacementOf(corner));
    }

    [Test]
    public static void TheSearchPutsTitlesBeforeOtherWords()
    {
        PaletteItem Item(string title, string words = "") => new(title, "Tool", "", new App.Mvvm.RelayCommand(() => { }), null, "", words);
        int Rank(PaletteItem item, string query) => PaletteViewModel.Rank(item, query.Split(' '));
        var (timer, stop, other) = (Item("Timer"), Item("Start timer"), Item("Break", "timer pause"));
        Check.That(Rank(timer, "tim") < Rank(stop, "tim") && Rank(stop, "tim") < Rank(other, "tim"), "the order is wrong");
        Check.Equal(int.MaxValue, Rank(stop, "start zoom"), "every word must be found");
        Check.That(Rank(stop, "timer start") < int.MaxValue, "the words may come in any order");
    }

    [Test]
    public static void NewFilesNeverReplaceOldOnes()
    {
        var folder = Directory.CreateTempSubdirectory("ts-files").FullName;
        try
        {
            void NoLog(string text, LogLevel level) => throw new CheckFailed("an unexpected warning: " + text);
            var first = OutputFiles.New(folder, "SQL: joins / keys?", ".html", NoLog);
            Check.Equal("SQL joins keys.html", Path.GetFileName(first));
            Check.That(!File.Exists(first), "the check leaves a file behind");
            File.WriteAllText(first, "old");
            Check.Equal("SQL joins keys (2).html", Path.GetFileName(OutputFiles.New(folder, "SQL: joins / keys?", ".html", NoLog)));
            Check.Equal("Lesson", OutputFiles.SafeName(" ??? "));
            Check.Equal("გაკვეთილი 1", OutputFiles.SafeName("გაკვეთილი 1."));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public static void ALessonGoesThroughItsPartsAndLeavesASummary() => InPanel(async (main, folder) =>
    {
        main.Studio.Config.Lessons =
        [
            new LessonPlan
            {
                Name = "Joins",
                Parts =
                [
                    new LessonPart { Title = "Drawing", Minutes = 5, Show = LessonPlan.Whiteboard },
                    new LessonPart { Title = "Coffee", Minutes = 7, Show = LessonPlan.Break },
                    new LessonPart { Title = "Questions", Minutes = 3 },
                ],
            },
        ];
        main.Lesson.Reload();
        await main.Lesson.StartAsync();
        Check.That(main.Tools.IsWhiteboard, "the first part shows the whiteboard");
        Check.Sequence(["Now", "Later", "Later"], main.Lesson.Parts.Select(p => p.State));
        Check.Equal("Next: Coffee", main.Lesson.NextTitle);

        main.Lesson.MarkText = "Homework: task 4";
        main.Lesson.MarkCommand.Execute(null);
        Check.Equal("Homework: task 4", main.Journal.Entries[^1].Text);
        await main.TakeSnapshotAsync();

        await main.Lesson.GoToAsync(1);
        Check.That(main.Tools.IsBreak && !main.Tools.IsWhiteboard, "the second part is a break");
        await main.Lesson.GoToAsync(2);
        Check.That(!main.Tools.IsBreak, "the break ends with its part");
        Check.Sequence(["Done", "Done", "Now"], main.Lesson.Parts.Select(p => p.State));
        main.Lesson.End();
        Check.That(!main.Lesson.IsRunning && main.Lesson.HasRun, "the lesson is over, its summary is still there");

        var page = await File.ReadAllTextAsync(await main.Lesson.WriteSummaryAsync());
        foreach (var text in new[] { "Joins", "Drawing", "data:image/jpeg;base64," })
            Check.That(page.Contains(text), $"“{text}” is not in the summary");
        Check.That(!page.Contains("Homework"), "the teacher's own marks are only for the recording");
        Check.Equal(1, Directory.GetFiles(folder, "Joins*.png").Length, "one snapshot, named after the lesson");
    });

    [Test]
    public static void CardsAreInTheStudentsPictureUntilTheyAreHidden() => InPanel(async (main, folder) =>
    {
        await Task.Delay(800); // the first scene fades in
        var before = await SnapshotAsync(main, folder);
        var cards = main.Cards;
        cards.Message = "Open task 3";
        cards.Link = "example.com/task";
        cards.NamesInput = "Ana\r\nLuka";
        cards.TimerMinutes = "4";
        async Task Changes(string what, System.Windows.Input.ICommand show, Action hide)
        {
            Check.That(show.CanExecute(null), what + " can't be shown");
            show.Execute(null);
            Check.That(cards.AnyShown, what + " is not on");
            await Task.Delay(400); // it fades in
            Check.That(Differs(before, await SnapshotAsync(main, folder)), what + " is not in the students' picture");
            hide();
            Check.That(!cards.AnyShown, what + " is still on");
            await Task.Delay(500); // it fades out
            var after = await SnapshotAsync(main, folder);
            Check.That(!Differs(before, after), $"{what} leaves something in the picture: {WhereDifferent(before, after)}");
        }
        await Changes("the message", cards.ShowMessageCommand, cards.HideAll);
        await Changes("the link", cards.ShowLinkCommand, cards.HideAll);
        await Changes("the name", cards.PickCommand, cards.HideAll);
        await Changes("the timer", cards.ToggleTimerCommand, cards.StopTimer);
        var log = string.Concat(Directory.GetFiles(Path.Combine(folder, "logs")).Select(File.ReadAllText));
        Check.That(!log.Contains("Ana") && !log.Contains("Luka"), "a student's name is in the log");
    });

    [Test]
    public static void EveryPageOfTheWhiteboardKeepsItsInk() => InPanel(async (main, folder) =>
    {
        void Write(string text)
        {
            // In the middle of the board, wherever it opened.
            var board = Application.Current.Windows.OfType<App.Views.WhiteboardWindow>().Single(w => w.IsVisible);
            main.InkLayer.BeginText(main.InkLayer.PointFromScreen(board.PointToScreen(new Point(board.ActualWidth / 2, board.ActualHeight / 2))));
            main.InkLayer.TextEditor.Text = text;
            main.InkLayer.EndText();
        }
        main.Tools.IsWhiteboard = true;
        await Task.Delay(300);
        var empty = await SnapshotAsync(main, folder);
        Write("one");
        var one = await SnapshotAsync(main, folder);
        Check.That(Differs(empty, one), "the text is not on the students' board");

        main.Tools.TurnBoard(1);
        Check.That(!main.InkLayer.HasInk, "the second page is new");
        Check.That(!Differs(empty, await SnapshotAsync(main, folder)), "students see an empty second page");
        main.Tools.TurnBoard(2);
        Write("two");
        main.Tools.TurnBoard(0);
        Check.That(!Differs(one, await SnapshotAsync(main, folder)), "the first page is as it was");

        main.Tools.IsWhiteboard = false;
        Check.That(!main.InkLayer.HasInk, "the board's ink is not over the slides");
        main.Tools.IsWhiteboard = true;
        await Task.Delay(300);
        Check.That(!Differs(one, await SnapshotAsync(main, folder)), "the board comes back with its ink");
    });

    [Test]
    public static void TheTimerPausesAndGetsMoreTime() => InPanel(async (main, _) =>
    {
        var cards = main.Cards;
        cards.TimerMinutes = "abc";
        Check.Equal("5", cards.TimerMinutes, "what is no number is put right");
        cards.ToggleTimer();
        Check.Equal("05:00", cards.TimerTime);
        cards.PauseTimerCommand.Execute(null);
        await Task.Delay(1300);
        Check.Equal("05:00", cards.TimerTime, "paused");
        cards.AddMinuteCommand.Execute(null);
        Check.Equal("06:00", cards.TimerTime);
        cards.PauseTimerCommand.Execute(null);
        await Task.Delay(1300);
        Check.That(cards.TimerTime is "05:59" or "05:58", "it goes on: " + cards.TimerTime);
        cards.StopTimer();
        Check.Equal("", cards.TimerTime);
    });

    [Test]
    public static void LessonsArePreparedAndDeletedOnlyWhenAsked() => InPanel((main, _) =>
    {
        var editor = new LessonEditorViewModel(main);
        editor.NewCommand.Execute(null);
        editor.PasteCommand.Execute(null);
        editor.PasteText = "Joins 20\nPractice 25 min";
        editor.ApplyPasteCommand.Execute(null);
        var plan = editor.Selected!.Plan;
        Check.Sequence(["Joins 20", "Practice 25"], plan.Parts.Select(p => $"{p.Title} {p.Minutes}"));
        plan.Parts[0].Notes = "Slowly";

        editor.PasteCommand.Execute(null);
        editor.PasteText = "Practice 30\nJoins 15";
        editor.ApplyPasteCommand.Execute(null);
        Check.Equal("Slowly", plan.Parts[1].Notes, "a part that keeps its name keeps its notes");

        editor.CopyCommand.Execute(null);
        Check.Equal(2, main.Studio.Config.Lessons.Count);
        editor.DeleteCommand.Execute(null);
        Check.That(editor.AsksDelete && main.Studio.Config.Lessons.Count == 2, "it asks first");
        editor.KeepCommand.Execute(null);
        Check.That(!editor.AsksDelete && main.Studio.Config.Lessons.Count == 2, "and keeps it");
        editor.DeleteCommand.Execute(null);
        editor.ConfirmDeleteCommand.Execute(null);
        Check.Equal(1, main.Studio.Config.Lessons.Count);
        return Task.CompletedTask;
    });

    [Test]
    public static void TheSearchDoesWhatItFinds() => InPanel(async (main, _) =>
    {
        async Task Do(string words, Func<bool> done)
        {
            main.Search.Open();
            main.Search.Query = words;
            Check.That(main.Search.Selected is not null, $"“{words}” finds nothing");
            var title = main.Search.Selected!.Title;
            main.Search.Run();
            for (var i = 0; i < 20 && !done(); i++) await Task.Delay(50);
            Check.That(done(), $"“{words}” found “{title}”, which does something else");
        }
        await Do("whiteboard", () => main.Tools.IsWhiteboard);
        await Do("close white", () => !main.Tools.IsWhiteboard);
        await Do("spotlight", () => main.Tools.Spotlight);
        await Do("coffee", () => main.Tools.IsBreak);
        await Do("end break", () => !main.Tools.IsBreak);
        await Do("start timer", () => main.Cards.IsTimerOn);
        await Do("live coding", () => main.LiveName == "Live Coding");
    });

    // ------------------------------------------------------------------

    private static async Task<BitmapSource> SnapshotAsync(MainViewModel main, string folder)
    {
        BitmapSource? picture = null;
        main.CopyPicture = p => picture = p;
        await main.TakeSnapshotAsync();
        foreach (var file in Directory.GetFiles(folder, "Snapshot*.png")) File.Delete(file);
        return picture!;
    }

    private static byte[] Bytes(BitmapSource p)
    {
        var bytes = new byte[p.PixelWidth * p.PixelHeight * 4];
        new FormatConvertedBitmap(p, PixelFormats.Bgra32, null, 0).CopyPixels(bytes, p.PixelWidth * 4, 0);
        return bytes;
    }

    private static bool Differs(BitmapSource a, BitmapSource b) => !Bytes(a).AsSpan().SequenceEqual(Bytes(b));

    private static string WhereDifferent(BitmapSource a, BitmapSource b)
    {
        var (x, y) = (Bytes(a), Bytes(b));
        var at = Enumerable.Range(0, x.Length).Where(i => x[i] != y[i]).ToList();
        if (at.Count == 0) return "nowhere";
        var (columns, rows) = (at.Select(i => i / 4 % a.PixelWidth).ToList(), at.Select(i => i / 4 / a.PixelWidth).ToList());
        return $"{at.Count} values, x {columns.Min()}–{columns.Max()}, y {rows.Min()}–{rows.Max()}, by at most {at.Max(i => Math.Abs(x[i] - y[i]))}";
    }

    /// <summary>Runs a started panel with settings of its own, without any window, on this thread.</summary>
    private static void InPanel(Func<MainViewModel, string, Task> test)
    {
        if (Application.Current is null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (var name in new[] { "Dark", "Studio" })
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/ShowBright;component/Themes/{name}.xaml") });
        }
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var frame = new DispatcherFrame();
        Exception? problem = null;
        _ = RunAsync();
        Dispatcher.PushFrame(frame);
        if (problem is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(problem);

        async Task RunAsync()
        {
            var folder = Directory.CreateTempSubdirectory("ts-panel").FullName;
            MainViewModel? main = null;
            try
            {
                var controller = new StudioController(new StudioConfigStore(folder));
                controller.Config.SetupCompleted = true;
                controller.Config.Recording.Folder = folder;
                main = new MainViewModel(controller, new StudioLog(folder)) { ShowInFolder = _ => { }, CopyPicture = _ => { } };
                await main.StartAsync();
                await test(main, folder);
                Check.That(main.ErrorText is null, "the panel shows an error: " + main.ErrorText);
            }
            catch (Exception e) { problem = e; }
            finally
            {
                if (main is not null) await main.DisposeAsync();
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { /* a file is still being closed */ }
                frame.Continue = false;
            }
        }
    }
}
