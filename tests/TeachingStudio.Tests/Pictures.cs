using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Engine;

namespace TeachingStudio.Tests;

/// <summary>
/// Draws the windows of the panel into PNG files: <c>TeachingStudio.Tests --pictures folder dark|light [part of a name]</c>. For looking at a change
/// in every size and both themes, and for the documentation. It has settings of its own and shows no real window titles.
/// </summary>
internal static class Pictures
{
    public static void Run(string folder, PanelTheme theme, string? only)
    {
        // Not the program's own App: that one would start the program.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ShowBright;component/Themes/Dark.xaml") });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ShowBright;component/Themes/Studio.xaml") });
        app.Startup += async (_, _) =>
        {
            try { await DrawAsync(folder, theme, only); }
            catch (Exception e) { Console.WriteLine(e); }
            finally { app.Shutdown(); }
        };
        app.Run();
    }

    /// <summary>AI programs that are not really there: one connected, one just now, one not, and one whose settings are broken.</summary>
    private static async Task ConnectAssistantsAsync(SettingsViewModel settings)
    {
        var root = Directory.CreateTempSubdirectory("ts-pictures-ai").FullName;
        try
        {
            void Put(string text, params string[] path)
            {
                var file = Path.Combine([root, .. path]);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text);
            }
            Put("", "ShowBright.Cli.exe");
            Put("{}", "roaming", "Claude", "claude_desktop_config.json");
            Put("{}", "home", ".cursor", "mcp.json");
            Put("{ // mine\n}", "roaming", "Code", "User", "mcp.json");
            Put("", "home", ".codex", "config.toml");
            var places = new TeachingStudio.Core.Assistants.AssistantPlaces(Path.Combine(root, "home"), Path.Combine(root, "roaming"), Path.Combine(root, "local"));
            settings.Assistants = new AssistantsViewModel(settings.Assistants.Main, () => places, Path.Combine(root, "ShowBright.Cli.exe"));
            await settings.Assistants.RefreshAsync();
            foreach (var name in new[] { "Claude", "Visual Studio Code" })
            {
                settings.Assistants.Rows.Single(r => r.Name == name).Command.Execute(null);
                await Task.Delay(400);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task DrawAsync(string folder, PanelTheme theme, string? only)
    {
        Directory.CreateDirectory(folder);
        if (only is null || only.StartsWith("empty", StringComparison.Ordinal) || only.StartsWith("add", StringComparison.Ordinal)) await DrawEmptyAsync(folder, theme, only);
        if (only?.StartsWith("empty", StringComparison.Ordinal) == true || only?.StartsWith("add", StringComparison.Ordinal) == true) return;
        var data = Directory.CreateTempSubdirectory("ts-pictures");
        try
        {
            new StudioConfigStore(data.FullName).Save(PanelTests.ReadyStudio());
            var controller = new StudioController(new StudioConfigStore(data.FullName));
            controller.Config.SetupCompleted = true;
            Fill(controller.Config);
            CaptureGuard.Enabled = false;
            var main = new MainViewModel(controller, new StudioLog(data.FullName));
            main.ShowInFolder = _ => { };
            {
                PanelThemes.Apply(theme);
                controller.Config.Panel.Theme = theme;
                var window = new MainWindow { DataContext = main, ShowActivated = false };
                Application.Current.MainWindow = window;
                window.Show();
                await main.StartAsync();
                var name = theme.ToString().ToLowerInvariant();
                foreach (var (w, h) in new[] { (1480, 920), (1100, 720), (1920, 1040), (2560, 1400) })
                    await Draw(window, $"main-{name}-{w}x{h}", w, h);
                window.Width = 1480; window.Height = 920;

                main.ShowTabCommand.Execute("On screen");
                await Draw(window, $"cards-{name}");
                main.ShowTabCommand.Execute("Sources");
                await Draw(window, $"sources-{name}");
                main.ShowTabCommand.Execute("Activity");
                main.Corner.IsOpen = true;
                await Draw(window, $"activity-corner-{name}");
                main.Corner.IsOpen = false;
                main.ShowTabCommand.Execute("Lesson");
                await main.Lesson.StartAsync();
                await main.Lesson.GoToAsync(1);
                await Draw(window, $"lesson-{name}");
                await Draw(window, $"lesson-low-{name}", 1100, 720);
                main.Search.Open();
                main.Search.Query = "t";
                await Draw(window, $"search-{name}", 1480, 920);
                main.Search.Close();
                main.Lesson.End();

                foreach (var (part, wish) in new[] { ("work", null), ("show", "It would put this message on the picture: “Open task 3. We go on in ten minutes.”") })
                {
                    var question = main.AskAboutAssistant("Claude", wish);
                    var asks = Application.Current.Windows.OfType<AssistantQuestionWindow>().Single();
                    await Draw(asks, $"asks-{part}-{name}");
                    if (part == "work" && (only is null || $"asks-{part}-{name}".Contains(only)))
                        Console.WriteLine($"  over the panel: {asks.Left - window.Left:0} from the left, {asks.Top - window.Top:0} from the top of {window.ActualWidth:0}x{window.ActualHeight:0}; takes the keyboard: {asks.IsActive}");
                    question.Withdraw();
                }

                var settings = new SettingsWindow(main) { ShowActivated = false };
                settings.Show();
                foreach (var page in new[] { "General", "Viewers' picture", "Hotkeys", "Recording", "Clean browser", "AI assistants", "Engine", "About" })
                {
                    settings.ShowPage(page);
                    if (page == "AI assistants") await ConnectAssistantsAsync((SettingsViewModel)settings.DataContext);
                    await Draw(settings, $"settings-{page.ToLowerInvariant().Replace(" ", "-").Replace("'", "")}-{name}");
                }
                settings.Close();

                var lessons = new LessonWindow(new LessonEditorViewModel(main)) { ShowActivated = false };
                lessons.Show();
                await Draw(lessons, $"lessons-{name}");
                ((LessonEditorViewModel)lessons.DataContext).PasteCommand.Execute(null);
                await Draw(lessons, $"lessons-text-{name}");
                lessons.Close();

                var ready = new ReadyCheckWindow(new ReadyCheckViewModel(main)) { ShowActivated = false };
                ready.Show();
                await Task.Delay(1500);
                await Draw(ready, $"ready-{name}");
                ready.Close();

                var live = new GoLiveWindow(main.Live) { ShowActivated = false };
                live.Show();
                await Draw(live, $"live-off-{name}");
                foreach (var service in main.Live.Services) service.IsOn = true;
                main.Live.Services[0].TypedKey = "live_123456789_example";
                main.Live.KeepTypedKeys();
                main.Live.Services[1].TypedKey = "live_123456789_example";
                main.Live.KeepTypedKeys();
                await Draw(live, $"live-key-{name}");
                main.Live.Services[1].TypedKey = "abcd-efgh-ijkl-mnop-qrst";
                main.Live.KeepTypedKeys();
                await Draw(live, $"live-ready-{name}");
                main.Live.Services[1].Size = main.Live.Services[1].Sizes[1];
                (main.Live.UseComputerSound, main.Live.Sound.OnlyChosen) = (true, true);
                main.Live.Sound.Look([new("chrome.exe", true), new("Discord.exe", false), new("Spotify.exe", true)]);
                foreach (var program in main.Live.Sound.Programs) program.IsChosen = program.Name is "Spotify";
                await Draw(live, $"live-chosen-{name}");
                (main.Live.UseComputerSound, main.Live.Sound.OnlyChosen) = (false, false);
                if (only is null || only.StartsWith("live")) await DrawAlertsAsync();
                if (only is null || only.StartsWith("live")) await DrawLive();
                live.Close();
                if (only is null || only.StartsWith("arrange")) await DrawArrangeAsync();

                async Task DrawAlertsAsync()
                {
                    await using var twitch = new TwitchServer { YesAfter = 1 };
                    await using var streamlabs = new StreamlabsServer();
                    var alerts = main.Live.Alerts;
                    alerts.StreamlabsAddress = streamlabs.Address;
                    alerts.ConnectCommand.Execute(null);
                    await Draw(live, $"live-alerts-token-{name}");
                    await alerts.TryTokenAsync("wrong");
                    await Draw(live, $"live-alerts-refused-{name}");
                    var high = live.MaxHeight;
                    live.MaxHeight = 620;
                    await Draw(live, $"live-small-{name}");
                    live.MaxHeight = high;
                    await alerts.TryTokenAsync(streamlabs.Good);
                    await Draw(live, $"live-alerts-connected-{name}");
                    alerts.SignOutCommand.Execute(null);
                    alerts.Use(twitch.Addresses, "test");
                    await Draw(live, $"live-alerts-{name}");
                    var opened = new TaskCompletionSource();
                    alerts.OpenPage = _ => opened.SetResult();
                    var signing = alerts.SignInAsync();
                    await opened.Task;
                    await Draw(live, $"live-alerts-code-{name}");
                    await signing;
                    await Draw(live, $"live-alerts-in-{name}");
                }

                async Task DrawArrangeAsync()
                {
                    using var program = new TestWindow("Editor", System.Windows.Media.Color.FromRgb(0x24, 0x3B, 0x53));
                    using var chat = new TestWindow("Stream chat", System.Windows.Media.Color.FromRgb(0xF2, 0xEE, 0xE6));
                    await SceneTests.AddWindowAsync(main, "Coding", program);
                    var scene = controller.Config.PanelScenes().Last();
                    await SceneTests.ShowAsync(main, "Coding");
                    var logo = System.IO.Path.Combine(data.FullName, "ShowBright logo.png");
                    var picture = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create((System.Windows.Media.Imaging.BitmapSource)Application.Current.FindResource("Logo")) } };
                    using (var file = System.IO.File.Create(logo)) picture.Save(file);
                    var vm = new ArrangeViewModel(main, scene) { AskForPicture = () => logo, FindWindows = SceneTests.Open(main, program, chat) };
                    var arrange = new ArrangeWindow(vm) { ShowActivated = false };
                    arrange.Show();
                    await Draw(arrange, $"arrange-new-{name}");
                    vm.Selected = vm.Parts[^1];
                    await vm.PutDownAsync(vm.Selected, new Core.Obs.Box(420, 60, 1440, 810));
                    vm.AddPictureCommand.Execute(null);
                    await vm.AddWindowAsync(vm.FindWindows()[1]);
                    await vm.PutDownAsync(vm.Selected!, new Core.Obs.Box(40, 60, 340, 191));
                    vm.AddTextCommand.Execute(null);
                    vm.Text = "Building a game in C#";
                    vm.OnCard = true;
                    await Draw(arrange, $"arrange-{name}");
                    await Draw(arrange, $"arrange-small-{name}", 860, 560);
                    arrange.Close();
                    var alerts = new ArrangeViewModel(main, scene, alerts: true);
                    arrange = new ArrangeWindow(alerts) { ShowActivated = false };
                    arrange.Show();
                    await Task.Delay(800);
                    await Draw(arrange, $"arrange-alerts-{name}");
                    arrange.Close();
                }

                // While live: to a service on this computer, and one that does not take the key.
                async Task DrawLive()
                {
                    await using var server = new LiveServer();
                    await using var refuses = new LiveServer { Behaves = LiveServer.Manner.SaysNo };
                    using var moving = new MovingWindow();
                    var streaming = new LiveViewModel(main, _ => Task.FromResult<PictureSource>(moving.Handle));
                    (streaming.Services[0].Address, streaming.Services[1].Address) = (server.Address, refuses.Address);
                    live.DataContext = streaming;
                    await streaming.StartAsync();
                    await Task.Delay(300);
                    await Draw(live, $"live-connecting-{name}");
                    await Task.Delay(4000);
                    await Draw(live, $"live-on-{name}");
                    server.BreakConnections();
                    await Task.Delay(700);
                    await Draw(live, $"live-lost-{name}");
                    await streaming.StopAsync();
                    await Draw(live, $"live-refused-{name}");
                }

                var guide = new SetupGuideWindow(new SetupGuideViewModel(main)) { ShowActivated = false };
                guide.Show();
                await Draw(guide, $"guide-{name}");
                guide.Close();

                var sources = new SourceManagerWindow { DataContext = new SourceManagerViewModel(main), ShowActivated = false };
                sources.Show();
                await Draw(sources, $"manage-{name}");
                sources.Close();

                var share = new SharePickerWindow(new SharePickerViewModel(main)) { ShowActivated = false };
                share.Show();
                await Draw(share, $"share-{name}");
                share.Close();
                var split = new SplitPickerWindow(new SplitPickerViewModel(main)) { ShowActivated = false };
                split.Show();
                await Draw(split, $"split-{name}");
                split.Close();

                var bar = new CompactWindow { DataContext = main };
                bar.Show();
                await Draw(bar, $"bar-{name}");
                bar.Close();
            }
            await main.DisposeAsync();
        }
        finally
        {
            data.Delete(recursive: true);
        }

        Task Draw(Window window, string name, int width = 0, int height = 0)
        {
            if (width > 0) (window.Width, window.Height) = (width, height);
            return only is not null && !name.Contains(only) ? Task.CompletedTask : SaveAsync(window, folder, name);
        }
    }

    /// <summary>A new panel: empty, the window that fills it, and the panel with tiles of every kind.</summary>
    private static async Task DrawEmptyAsync(string folder, PanelTheme theme, string? only)
    {
        var data = Directory.CreateTempSubdirectory("ts-pictures");
        var name = theme.ToString().ToLowerInvariant();
        try
        {
            CaptureGuard.Enabled = false;
            var earlier = StudioDefaults.CreateReady();
            earlier.Version = 15;
            foreach (var before in new[] { false, true })
            {
                var home = data.CreateSubdirectory(before ? "before" : "new").FullName;
                if (before) File.WriteAllText(new StudioConfigStore(home).ConfigPath, System.Text.Json.JsonSerializer.Serialize(earlier));
                var controller = new StudioController(new StudioConfigStore(home));
                (controller.Config.SetupCompleted, controller.Config.Panel.Theme) = (true, theme);
                PanelThemes.Apply(theme);
                var main = new MainViewModel(controller, new StudioLog(home)) { ShowInFolder = _ => { }, StartBrowser = () => "" };
                var window = new MainWindow { DataContext = main, ShowActivated = false, Width = 1480, Height = 920 };
                Application.Current.MainWindow = window;
                window.Show();
                await main.StartAsync();
                await Draw(window, $"empty{(before ? "-before" : "")}-{name}");
                if (!before) await DrawFillingAsync(main, window);
                window.Close();
                await main.DisposeAsync();
            }
        }
        finally { data.Delete(recursive: true); }

        async Task DrawFillingAsync(MainViewModel main, MainWindow window)
        {
            await Draw(window, $"empty-low-{name}", 1100, 720);
            foreach (var (other, page) in new (Window, string)[]
            {
                (new ReadyCheckWindow(new ReadyCheckViewModel(main)), "ready"),
                (new SourceManagerWindow { DataContext = new SourceManagerViewModel(main) }, "manage"),
                (new LessonWindow(new LessonEditorViewModel(main)), "lessons"),
                (new SetupGuideWindow(new SetupGuideViewModel(main)), "guide"),
            })
            {
                other.ShowActivated = false;
                other.Show();
                await Task.Delay(1200);
                await Draw(other, $"empty-{page}-{name}");
                other.Close();
            }
            var settings = new SettingsWindow(main) { ShowActivated = false };
            settings.Show();
            settings.ShowPage("Hotkeys");
            await Draw(settings, $"empty-hotkeys-{name}");
            settings.Close();
            using var game = new TestWindow("Level 3, the old harbour", Colors.SteelBlue);
            using var chat = new TestWindow("Notes for tonight", Colors.DarkSeaGreen);
            using var map = new TestWindow("Map of the city with all the stations and a very long title", Colors.IndianRed);
            IReadOnlyList<TeachingStudio.Core.Windowing.WindowInfo> Open() =>
                [.. new[] { game, chat, map }.Select(w => main.Studio.Windows.Describe(w.Handle)).OfType<TeachingStudio.Core.Windowing.WindowInfo>()];

            async Task Page(SceneType? type, string page, Action<AddSceneViewModel>? choose = null, SceneDefinition? edit = null, bool add = true)
            {
                var vm = new AddSceneViewModel(main, edit, Open);
                var dialog = new AddSceneWindow(main, vm) { ShowActivated = false };
                dialog.Show();
                if (type is { } kind) vm.Enter(kind);
                await Task.Delay(900);
                choose?.Invoke(vm);
                await Draw(dialog, $"add-{page}-{name}");
                if (add)
                {
                    vm.ConfirmCommand.Execute(null);
                    for (var i = 0; i < 60 && dialog.IsLoaded; i++) await Task.Delay(50);
                    if (vm.Problem is not null) Console.WriteLine($"{page}: {vm.Problem}");
                }
                dialog.Close();
            }

            await Page(null, "kinds", add: false);
            await Page(SceneType.Window, "window-none", add: false);
            await Page(SceneType.Window, "window", vm => { vm.PickCommand.Execute(vm.Choices[0]); vm.Name = "Game"; });
            await Draw(window, $"empty-one-{name}", 1480, 920);
            await Page(SceneType.Split, "split", vm => { vm.PickCommand.Execute(vm.Choices[0]); vm.PickCommand.Execute(vm.Choices.First(c => !c.IsChosen)); vm.Name = "Game and notes"; });
            // Programs that are not open, by their files. None of them is started.
            var edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
            var paint = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe");
            await Page(SceneType.Window, "program-wrong", vm => vm.ProgramPath = @"C:\Program Files\Player\player.exe", add: false);
            await Page(SceneType.Window, "program", vm => vm.ProgramPath = $"\"{edge}\"");
            await Page(SceneType.Split, "program-split", vm => { vm.ProgramPath = paint; vm.PickCommand.Execute(vm.Choices.First(c => c.Window is not null)); vm.Name = "Two of them"; }, add: false);
            await Page(null, "change-program", edit: main.Studio.Config.PanelScenes().Last(), add: false);
            var file = Path.Combine(folder, "for-the-picture-page.png");
            using (var stream = File.Create(file))
                new PngBitmapEncoder { Frames = { BitmapFrame.Create(BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr32, null, new[] { 0x5B3CC4, 0xF2B84B, 0x16A394, 0xE0567A }, 8)) } }.Save(stream);
            await Page(null, "picture", vm =>
            {
                vm.AskForPicture = () => file;
                vm.Kinds.Single(k => k.Title == "Picture").Command.Execute(null);
                vm.Name = "Welcome";
            });
            File.Delete(file);
            foreach (var title in new[] { "PowerPoint slides", "Camera", "Whiteboard", "Break" })
            {
                var vm = new AddSceneViewModel(main, open: Open);
                var before = main.Tiles.Count;
                vm.Kinds.Single(k => k.Title == title).Command.Execute(null);
                for (var i = 0; i < 60 && main.Tiles.Count == before; i++) await Task.Delay(50);
                vm.Close();
            }
            await Page(null, "kinds-added", add: false);
            var scenes = main.Studio.Config.PanelScenes().ToList();
            await Page(null, "change-window", edit: scenes[0], add: false);
            await Page(null, "change-slides", edit: scenes.Single(s => s.Type == SceneType.Slides), add: false);
            main.Scenes[0].SwitchCommand.Execute(main.Scenes[0].Key);
            await Task.Delay(2500);
            main.Studio.StartProgram = _ => null;
            var program = main.Scenes.Single(s => s.ProgramIcon is not null);
            if (!main.Studio.Windows.GetWindows().Any(w => w.ExeName == "msedge.exe"))
            {
                program.SwitchCommand.Execute(program.Key);
                await Draw(window, $"empty-opening-{name}");
                main.Scenes[0].SwitchCommand.Execute(main.Scenes[0].Key);
                await Task.Delay(1500);
            }
            await Draw(window, $"empty-filled-{name}");
            await Draw(window, $"empty-filled-low-{name}", 1100, 720);
            // With the mouse over them, the tiles have a button for their menu.
            window.Width = 1480; window.Height = 920;
            window.UpdateLayout();
            var more = Below<Button>(window).Where(b => b.Name == "More").ToList();
            foreach (var button in more) button.Opacity = 1;
            await Draw(window, $"empty-hover-{name}");
            more[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Task.Delay(400);
            var menu = ((Grid)more[1].Parent).ContextMenu!;
            if (only is null || $"empty-menu-{name}".Contains(only)) Save(menu, (Brush)window.FindResource("BgBrush"), folder, $"empty-menu-{name}");
            menu.IsOpen = false;
            await main.RemoveTileAsync(scenes.Single(s => s.Type == SceneType.Slides).Key);
            await Draw(window, $"empty-removed-{name}", 1480, 920);
            var bar = new CompactWindow { DataContext = main };
            bar.Show();
            await Draw(bar, $"empty-bar-{name}");
            bar.Close();
        }

        Task Draw(Window window, string name, int width = 0, int height = 0)
        {
            if (width > 0) (window.Width, window.Height) = (width, height);
            return only is not null && !name.Contains(only) ? Task.CompletedTask : SaveAsync(window, folder, name);
        }
    }

    private static async Task SaveAsync(Window window, string folder, string name)
    {
        await Task.Delay(120);
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        Save(window, window.Background, folder, name);
    }

    internal static IEnumerable<T> Below<T>(DependencyObject top) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(top); i++)
        {
            var child = VisualTreeHelper.GetChild(top, i);
            if (child is T found) yield return found;
            foreach (var deeper in Below<T>(child)) yield return deeper;
        }
    }

    private static void Save(FrameworkElement element, Brush? behind, string folder, string name)
    {
        var picture = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var ground = new DrawingVisual();
        using (var dc = ground.RenderOpen()) dc.DrawRectangle(behind, null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        picture.Render(ground);
        picture.Render((Visual)VisualTreeHelper.GetChild(element, 0));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(file);
        Console.WriteLine($"{name}  {picture.PixelWidth}x{picture.PixelHeight}");
    }

    private static void Fill(StudioConfig config)
    {
        config.Cards.Names = ["Ana", "Giorgi", "Luka", "Mariam", "Nino", "Sandro"];
        config.Cards.Link = "https://example.com/homework";
        config.Cards.Message = "Open the shared document and do task 3.";
        config.Lessons =
        [
            new LessonPlan
            {
                Name = "SQL joins",
                Parts =
                [
                    new LessonPart { Title = "Homework review", Minutes = 10, Show = config.Scenes[0].Key },
                    new LessonPart { Title = "Inner and outer joins", Minutes = 25, Show = LessonPlan.Whiteboard, Notes = "Draw the two tables first. Ask which rows disappear before running the query." },
                    new LessonPart { Title = "Break", Minutes = 10, Show = LessonPlan.Break },
                    new LessonPart { Title = "Exercise in pairs", Minutes = 20, Show = config.Scenes[1].Key },
                    new LessonPart { Title = "Questions", Minutes = 10 },
                ],
            },
            new LessonPlan { Name = "Indexes", Parts = [new LessonPart { Title = "Why a query is slow", Minutes = 20 }] },
        ];
    }
}
