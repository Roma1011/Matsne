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

    private static async Task DrawAsync(string folder, PanelTheme theme, string? only)
    {
        Directory.CreateDirectory(folder);
        var data = Directory.CreateTempSubdirectory("ts-pictures");
        try
        {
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

                var settings = new SettingsWindow(main) { ShowActivated = false };
                settings.Show();
                foreach (var page in new[] { "General", "Viewers' picture", "Hotkeys", "Recording", "Demo browser", "Engine", "About" })
                {
                    settings.ShowPage(page);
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
                if (only is null || only.StartsWith("live")) await DrawLive();
                live.Close();

                // While live: to a service on this computer, and one that does not take the key.
                async Task DrawLive()
                {
                    await using var server = new LiveServer();
                    await using var refuses = new LiveServer { Behaves = LiveServer.Manner.SaysNo };
                    using var moving = new MovingWindow();
                    var streaming = new LiveViewModel(main, () => Task.FromResult(moving.Handle));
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

        async Task Draw(Window window, string name, int width = 0, int height = 0)
        {
            if (width > 0) (window.Width, window.Height) = (width, height);
            if (only is not null && !name.Contains(only)) return;
            await Task.Delay(120);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var picture = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var ground = new DrawingVisual();
            using (var dc = ground.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
            picture.Render(ground);
            picture.Render((Visual)VisualTreeHelper.GetChild(window, 0));
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } }.Save(file);
            Console.WriteLine($"{name}  {picture.PixelWidth}x{picture.PixelHeight}");
        }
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
