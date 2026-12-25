using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Engine;
using TeachingStudio.Core.Windowing;
using WindowInfo = TeachingStudio.Core.Windowing.WindowInfo;

namespace TeachingStudio.Tests;

/// <summary>
/// The pictures of the web page: <c>TeachingStudio.Tests --showcase [folder with the demo pictures] [folder for the results]</c>. The real panel with
/// demo windows on it, and what viewers see of them. Nothing of this computer is in them: no real window, no camera, no name of a device.
/// </summary>
internal static class Showcase
{
    public static void Run(string content, string folder)
    {
        Directory.CreateDirectory(folder);
        PanelTests.InPanel(null, (main, _) => DrawAsync(main, content, folder));
    }

    private static async Task DrawAsync(MainViewModel main, string content, string folder)
    {
        CaptureGuard.Enabled = false;
        PanelThemes.Apply(PanelTheme.Dark);
        main.ShowInFolder = _ => { };
        var config = main.Studio.Config;
        config.SetupCompleted = true;
        string Demo(string name) => Path.Combine(content, name + ".png");

        StudioDefaults.SetStudentLanguage(config, StudentTexts.For("en"));

        using var slide = new DemoWindow("How swallows find home", Demo("slide"));
        using var code = new DemoWindow("flock.js", Demo("code"));
        using var game = new DemoWindow("Lantern walk", Demo("game"));
        using var slideHalf = new DemoWindow("Slides", Demo("slidehalf"));
        using var codeHalf = new DemoWindow("Editor", Demo("codehalf"));
        IReadOnlyList<WindowInfo> Open(params DemoWindow[] windows) => [.. windows.Select(w => main.Studio.Windows.Describe(w.Handle)).OfType<WindowInfo>()];

        async Task Add(SceneType type, string name, params DemoWindow[] windows)
        {
            var vm = new AddSceneViewModel(main, open: () => Open(windows));
            vm.Enter(type);
            foreach (var window in windows)
                vm.PickCommand.Execute(vm.Choices.Single(c => c.Title == window.Title));
            vm.Name = name;
            await SceneTests.DoneAsync(vm);
        }
        var add = new AddSceneWindow(main, new AddSceneViewModel(main)) { ShowActivated = false };
        add.Show();
        await Save(add, "add");
        add.Close();
        await Add(SceneType.Window, "My talk", slide);
        await Add(SceneType.Window, "Editor", code);
        await Add(SceneType.Split, "Talk and editor", slideHalf, codeHalf);
        await Add(SceneType.Window, "Game", game);
        var picture = new AddSceneViewModel(main) { AskForPicture = () => Demo("title") };
        picture.Kinds.Single(k => k.Title == "Picture").Command.Execute(null);
        picture.Name = "Starting soon";
        await SceneTests.DoneAsync(picture);
        foreach (var title in new[] { "Camera", "Whiteboard", "Break" })
        {
            var (vm, before) = (new AddSceneViewModel(main), main.Tiles.Count);
            vm.Kinds.Single(k => k.Title == title).Command.Execute(null);
            await SceneTests.Until(() => main.Tiles.Count > before, title + " is not added");
            vm.Close();
        }

        // Whoever sits at this computer moves the mouse; the pictures leave it out.
        foreach (var source in config.Sources) source.CaptureCursor = false;

        // A picture stands in for the camera, so that no camera is switched on.
        var camera = config.FindSource(StudioDefaults.Camera)!;
        (camera.Kind, camera.PictureFile) = (SourceKind.Picture, Demo("cam"));

        var plan = new LessonPlan
        {
            Name = "Swallows",
            Parts =
            [
                new LessonPart { Title = "Welcome", Minutes = 5, Show = Key("Starting soon") },
                new LessonPart { Title = "How they find home", Minutes = 20, Show = Key("My talk"), Notes = "Show the map before the video. Ask who has a nest at home." },
                new LessonPart { Title = "Break", Minutes = 10, Show = LessonPlan.Break },
                new LessonPart { Title = "Draw them in code", Minutes = 15, Show = Key("Editor") },
                new LessonPart { Title = "Questions", Minutes = 10 },
            ],
        };
        config.Lessons = [plan];
        main.Lesson.Reload();
        string Key(string name) => main.Scenes.Single(s => s.DisplayName == name).Key;

        var window = new MainWindow { DataContext = main, ShowActivated = false, Width = 1180, Height = 760, Left = 0, Top = 0 };
        Application.Current.MainWindow = window;
        window.SourceInitialized += (_, _) => DemoWindow.ToTheBack(new WindowInteropHelper(window).Handle);
        window.Show();
        DemoWindow.ToTheBack(new WindowInteropHelper(window).Handle);
        await main.OpenStudentViewAsync();
        DemoWindow.ToTheBack(new WindowInteropHelper(Application.Current.Windows.OfType<StudentOutputWindow>().Single()).Handle);

        // Every scene once, so that each tile has its small picture.
        foreach (var name in new[] { "Starting soon", "Game", "Talk and editor", "Editor", "My talk" })
        {
            await Show(name);
            await Task.Delay(1400);
        }
        await main.Lesson.StartAsync();
        await main.Lesson.GoToAsync(1);
        // As if the session had begun a while ago.
        var run = new LessonRun(plan, DateTime.Now.AddMinutes(-13).AddSeconds(-12));
        run.GoTo(1, DateTime.Now.AddMinutes(-7).AddSeconds(-48));
        typeof(LessonViewModel).GetField("_run", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(main.Lesson, run);
        await Task.Delay(1300);
        main.ToggleLiveCameraCommand.Execute(null);
        await Task.Delay(900);
        await Both("talk");
        await Show("Editor"); await Both("editor");
        await Show("Talk and editor"); await Both("both");
        await Show("Game");
        main.ToggleLiveCameraCommand.Execute(null);
        await Task.Delay(900);
        await Both("game");
        await Show("Starting soon"); await Both("soon");

        // The tools, on the editor and the slide.
        (int X, int Y) mouse = (0, 0);
        DemoWindow under = code;
        main.Compositor.MouseAt = () => (under.Left + mouse.X, under.Top + mouse.Y);
        main.Compositor.WindowAt = (_, _) => under.Handle;
        await Show("Editor");
        await Viewers("tool-none");
        mouse = (640, 470);
        main.Compositor.Zoom = 2;
        await Task.Delay(1200);
        await Viewers("tool-zoom");
        main.Compositor.Zoom = 1;
        await Task.Delay(1200);
        mouse = (840, 474);
        main.Compositor.Spotlight = true;
        await Task.Delay(300);
        await Viewers("tool-spotlight");
        main.Compositor.Spotlight = false;
        main.Compositor.ShowPointer = true;
        main.Compositor.ShowKeys(["Ctrl", "S"]);
        await Task.Delay(250);
        await Viewers("tool-keys");
        main.Compositor.ShowPointer = false;
        await Task.Delay(2400);
        var strokes = ((InkCanvas)typeof(InkOverlayWindow).GetField("_canvas", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main.InkLayer)!).Strokes;
        void Draw(Color colour, double width, IEnumerable<Point> points)
        {
            var area = main.InkLayer.ScreenToInk(new ScreenRect(under.Left, under.Top, under.Width, under.Height))!.Value;
            strokes.Add(new Stroke(new StylusPointCollection(points.Select(p => new StylusPoint(area.X + p.X * area.Width / under.Width, area.Y + p.Y * area.Height / under.Height))))
            {
                DrawingAttributes = new DrawingAttributes { Color = colour, Width = width, Height = width, FitToCurve = true },
            });
        }
        static IEnumerable<Point> Round(double x, double y, double rx, double ry) => Enumerable.Range(0, 41).Select(i =>
        {
            var a = -2.2 + i * 6.9 / 40;
            var wobble = 1 + 0.035 * Math.Sin(i * 0.9) + i * 0.0012;
            return new Point(x + rx * wobble * Math.Cos(a), y + ry * wobble * Math.Sin(a));
        });
        static IEnumerable<Point> Line(params (double X, double Y)[] by) => by.Select(p => new Point(p.X, p.Y));
        Draw(Color.FromRgb(0xFF, 0x3B, 0x30), 7, Round(868, 508, 300, 42));
        Draw(Color.FromRgb(0xFF, 0x3B, 0x30), 7, Line((1450, 330), (1370, 356), (1290, 402), (1212, 474)));
        Draw(Color.FromRgb(0xFF, 0x3B, 0x30), 7, Line((1222, 418), (1210, 476), (1270, 472)));
        await Task.Delay(200);
        await Viewers("tool-pen");
        await Both("pen");
        main.InkLayer.Clear();

        // The same tools on a game, the camera alone, and the game without the camera.
        under = game;
        await Show("Game");
        Draw(Color.FromRgb(0xFF, 0x3B, 0x30), 10, Round(713, 318, 78, 74));
        Draw(Color.FromRgb(0xFF, 0x3B, 0x30), 10, Line((1130, 236), (1040, 214), (930, 240), (826, 300)));
        Draw(Color.FromRgb(0xFF, 0x3B, 0x30), 10, Line((858, 236), (822, 302), (896, 318)));
        await Task.Delay(200);
        await Viewers("game-pen");
        main.InkLayer.Clear();
        main.ToggleLiveCameraCommand.Execute(null);
        await Task.Delay(900);
        await Viewers("game-alone");
        main.ToggleLiveCameraCommand.Execute(null);
        await Task.Delay(900);
        await Show("Camera");
        await Viewers("viewers-camera");

        // The cards.
        await Show("Starting soon");
        var cards = main.Cards;
        config.Cards.Names = ["Ana", "Ben", "Clara", "David", "Elene", "Felix", "Nino", "Sam"];
        cards.TimerMinutes = "5";
        cards.ToggleTimer();
        await Task.Delay(1800);
        await Viewers("card-timer");
        cards.StopTimer();
        await Show("Game");
        cards.Message = "Questions go in the chat. I read them in the break.";
        cards.ShowMessageCommand.Execute(null);
        await Task.Delay(700);
        await Viewers("card-message");
        cards.HideAll();
        await Show("My talk");
        cards.Link = "https://example.com/swallows";
        var code2 = Core.Text.QrCode.TryMake(cards.Link)!;
        File.WriteAllLines(Path.Combine(folder, "qr.txt"), Enumerable.Range(0, code2.Size).Select(y => string.Concat(Enumerable.Range(0, code2.Size).Select(x => code2[x, y] ? '1' : '0'))));
        cards.ShowLinkCommand.Execute(null);
        await Task.Delay(700);
        await Viewers("card-link");
        cards.HideAll();
        cards.PickCommand.Execute(null);
        await Task.Delay(4200);
        await Viewers("card-name");
        cards.HideAll();
        await Task.Delay(600);
        main.Tools.StartBreak(10);
        await Task.Delay(2600);
        await Viewers("break");
        main.Tools.IsBreak = false;

        // The windows around the panel.
        window.Width = 1180;
        var question = main.AskAboutAssistant("Claude", null);
        await Save(Application.Current.Windows.OfType<AssistantQuestionWindow>().Single(), "assistant");
        question.Withdraw();
        var bar = new CompactWindow { DataContext = main };
        bar.Show();
        await Save(bar, "bar");
        await Show("Game");
        main.Lesson.End();
        await Save(bar, "bar-game");
        bar.Close();

        await using (var twitch = new LiveServer())
        await using (var youTube = new LiveServer())
        using (var moving = new MovingWindow())
        {
            var live = new LiveViewModel(main, _ => Task.FromResult<PictureSource>(moving.Handle));
            foreach (var service in live.Services) service.IsOn = true;
            live.Services[0].TypedKey = "live_123456789_example";
            live.Services[1].TypedKey = "abcd-efgh-ijkl-mnop-qrst";
            live.KeepTypedKeys();
            (live.Services[0].Address, live.Services[1].Address) = (twitch.Address, youTube.Address);
            var dialog = new GoLiveWindow(live) { ShowActivated = false };
            dialog.Show();
            await live.StartAsync();
            await Task.Delay(6000);
            foreach (var text in Pictures.Below<TextBlock>(dialog).Where(t => t.Text.StartsWith("Microphone (", StringComparison.Ordinal))) text.Text = "Microphone (USB)";
            await Save(dialog, "live");
            await live.StopAsync();
            dialog.Close();
        }
        window.Close();

        async Task Show(string name)
        {
            var tile = main.Scenes.Single(s => s.DisplayName == name);
            tile.SwitchCommand.Execute(tile.Key);
            await SceneTests.Until(() => main.LiveName == name, name + " does not go live");
            await Task.Delay(1100);
        }
        async Task Both(string name)
        {
            await Save(window, "panel-" + name);
            await Viewers("viewers-" + name);
        }
        Task Viewers(string name)
        {
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(main.Compositor.Snapshot()) } }.Save(file);
            Console.WriteLine(name);
            return Task.CompletedTask;
        }
        async Task Save(Window what, string name)
        {
            await Task.Delay(250);
            await what.Dispatcher.InvokeAsync(what.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var (width, height) = (what.ActualWidth, what.ActualHeight);
            var result = new RenderTargetBitmap((int)Math.Ceiling(width * 2), (int)Math.Ceiling(height * 2), 192, 192, PixelFormats.Pbgra32);
            var ground = new DrawingVisual();
            using (var dc = ground.RenderOpen()) dc.DrawRectangle(what.Background, null, new Rect(0, 0, width, height));
            result.Render(ground);
            result.Render((Visual)VisualTreeHelper.GetChild(what, 0));
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(result) } }.Save(file);
            Console.WriteLine($"{name}  {result.PixelWidth}x{result.PixelHeight}");
        }
    }

    /// <summary>A window behind all others that shows one picture in its own size.</summary>
    private sealed class DemoWindow : IDisposable
    {
        private readonly Window _window;

        public DemoWindow(string title, string file)
        {
            var picture = new BitmapImage(new Uri(file));
            (Width, Height) = (picture.PixelWidth, picture.PixelHeight);
            var image = new Image { Source = picture, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            _window = new Window
            {
                Title = title, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Left = 0, Top = 0, Width = Width, Height = Height,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, Content = image,
            };
            _window.SourceInitialized += (_, _) => ToTheBack(Handle);
            _window.Show();
            ToTheBack(Handle);
            // In pixels of the screen, whatever its scale is.
            SetWindowPos(Handle, 1, 0, 0, Width, Height, 0x10);
            GetWindowRect(Handle, out var at);
            (Left, Top) = (at.Left, at.Top);
            _ = PaintAgainAsync();
        }

        public string Title => _window.Title;
        public int Left { get; }
        public int Top { get; }
        public int Width { get; }
        public int Height { get; }
        public IntPtr Handle => new WindowInteropHelper(_window).Handle;
        public void Dispose() => _window.Close();
        public static void ToTheBack(IntPtr window) => SetWindowPos(window, 1, 0, 0, 0, 0, 0x13);

        private async Task PaintAgainAsync()
        {
            foreach (var wait in new[] { 150, 350, 600 })
            {
                await Task.Delay(wait);
                if (PresentationSource.FromVisual(_window) is not null) InvalidateRect(Handle, IntPtr.Zero, false);
            }
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT at);
        [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr window, IntPtr area, bool erase);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
