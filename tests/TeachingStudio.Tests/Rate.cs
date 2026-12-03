using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.Tests;

/// <summary>
/// How many pictures a second really reach the viewers: <c>TeachingStudio.Tests --rate [record] [pictures per second ...]</c>. A Full HD
/// window of another program that never stands still (like a game), on the real panel, in the real audience view, sent to a live service on this computer.
/// </summary>
internal static class Rate
{
    private const string Title = "ShowBright rate test";

    public static void Run(string[] args)
    {
        int[] rates = [.. args.Where(a => a != "record").Select(int.Parse)];
        PanelTests.InPanel(null, (main, _) => MeasureAsync(main, rates.Length > 0 ? rates : [60], args.Contains("record")));
    }

    private static async Task MeasureAsync(MainViewModel main, int[] rates, bool withRecording)
    {
        main.Studio.Config.SetupCompleted = true;
        using var game = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--rate-window") { UseShellExecute = false })!;
        try
        {
            WindowInfo? window = null;
            await SceneTests.Until(() => (window = main.Studio.Windows.Describe(FindWindow(null, Title))) is not null, "the window does not open");
            await Task.Delay(1000); // until it has its size
            window = main.Studio.Windows.Describe(window!.Handle);
            var add = new AddSceneViewModel(main, open: () => [window!]);
            add.Enter(SceneType.Window);
            add.PickCommand.Execute(add.Choices.Single());
            add.Name = "Game";
            await SceneTests.DoneAsync(add);
            await main.OpenStudentViewAsync();
            var view = new WindowInteropHelper(Application.Current.Windows.OfType<StudentOutputWindow>().Single()).Handle;
            SetWindowPos(view, 1, 0, 0, 0, 0, 0x13);
            var tile = main.Scenes.Single(s => s.DisplayName == "Game");
            tile.SwitchCommand.Execute(tile.Key);
            await SceneTests.Until(() => main.LiveName == "Game", "the game does not go live");
            await Task.Delay(1500);
            var source = main.Studio.Live.WindowOf(main.Studio.LiveScene!.Items.First(i => main.Studio.Live.WindowOf(i.SourceId) is not null).SourceId)!;

            long refreshes = 0;
            CompositionTarget.Rendering += (_, _) => refreshes++;
            foreach (var rate in rates)
            {
                await using var server = new LiveServer();
                using var stream = new LiveStreamer(view, new StreamOptions(1920, 1080, "", false, false) with { FramesPerSecond = rate }, [new StreamTarget("Service", server.Address, "live_test_1234")]);
                await stream.StartAsync();
                var file = Path.Combine(Path.GetTempPath(), $"ShowBright rate {Environment.ProcessId}.mp4");
                using var recorder = withRecording ? new LectureRecorder(view, file, 1920, 1080, null, rate) : null;
                if (recorder is not null) await recorder.StartAsync();
                await Task.Delay(2000);
                using var me = Process.GetCurrentProcess();
                var (clock, cpu) = (Stopwatch.StartNew(), me.TotalProcessorTime);
                var (refreshed, taken) = (refreshes, stream.PicturesRead);
                var (read, drawn, changed, dropped, arrived) = (source.Frames.Sequence, main.Compositor.PicturesDrawn, stream.PicturesChanged, stream.FramesDropped, server.Pieces.Count(p => p.IsPicture));
                await Task.Delay(8000);
                me.Refresh();
                var seconds = clock.Elapsed.TotalSeconds;
                double PerSecond(long now, long before) => (now - before) / seconds;
                Console.WriteLine($"{rate} wanted: {PerSecond(source.Frames.Sequence, read):0.0} read from the window, {PerSecond(main.Compositor.PicturesDrawn, drawn):0.0} drawn in {PerSecond(refreshes, refreshed):0.0} refreshes, {PerSecond(stream.PicturesRead, taken):0.0} read from the audience view, " +
                    $"{PerSecond(server.Pieces.Count(p => p.IsPicture), arrived):0.0} arrived, {PerSecond(stream.PicturesChanged, changed):0.0} of them new, {stream.FramesDropped - dropped} left out, pace {stream.PicturesPerSecond}; " +
                    $"{(me.TotalProcessorTime - cpu).TotalSeconds / seconds * 100:0} % of one core, {server.Pieces.Where(p => p.IsPicture).Sum(p => (long)p.Body.Length) * 8 / stream.Elapsed.TotalSeconds / 1e6:0.0} Mbit/s {stream.Error}");
                if (recorder is not null)
                {
                    await recorder.StopAsync();
                    Console.WriteLine($"   recorded at the same time: {recorder.FramesWritten / recorder.Elapsed.TotalSeconds:0.0} a second, {recorder.FramesDropped} left out, {new FileInfo(file).Length * 3600 / recorder.Elapsed.TotalSeconds / 1e9:0.0} GB an hour {recorder.Error}");
                    File.Delete(file);
                }
                await stream.StopAsync();
            }
        }
        finally
        {
            game.Kill();
        }
    }

    /// <summary>The window of the "game", in a program of its own.</summary>
    public static void RunWindow()
    {
        var turn = new RotateTransform { CenterX = 0.5, CenterY = 0.5 };
        var text = new TextBlock { FontSize = 120, Foreground = Brushes.White, Margin = new Thickness(80) };
        var window = new Window
        {
            Title = Title, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Left = 0, Top = 0, Width = 1920, Height = 1080,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false,
            Content = new Grid { Background = new LinearGradientBrush(Colors.DarkBlue, Colors.Orange, 0) { RelativeTransform = turn, SpreadMethod = GradientSpreadMethod.Repeat }, Children = { text } },
        };
        window.SourceInitialized += (_, _) => SetWindowPos(new WindowInteropHelper(window).Handle, 1, 0, 0, 1920, 1080, 0x10);
        var frames = 0;
        CompositionTarget.Rendering += (_, _) => (turn.Angle, text.Text) = (++frames * 0.7 % 360, "Picture " + frames);
        window.Show();
        Dispatcher.Run();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? type, string title);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
