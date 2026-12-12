using System.IO;
using System.Text;
using System.Windows;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Studio;
using TeachingStudio.Engine;

namespace TeachingStudio.Tests;

/// <summary>The Go live window without the window: from a pasted key to a running stream, on this computer only.</summary>
public static class LiveTests
{
    private const string TwitchKey = "live_123456789_abcdefghijklmnopqrstuvwxyz", YouTubeKey = "ab12-cd34-ef56-gh78-ij90";

    [Test]
    public static void KeysAreCleanedAndMixedUpOnesNoticed()
    {
        Check.Equal(YouTubeKey, StreamKeys.Clean($"  {YouTubeKey}\r\n"));
        Check.Equal(YouTubeKey, StreamKeys.Clean("rtmp://a.rtmp.youtube.com/live2/" + YouTubeKey));
        Check.Equal(null, StreamKeys.ProblemOf("Twitch", TwitchKey));
        Check.Equal(null, StreamKeys.ProblemOf("YouTube", YouTubeKey));
        Check.That(StreamKeys.ProblemOf("Twitch", YouTubeKey)!.Contains("YouTube"), "a YouTube key for Twitch is not noticed");
        Check.That(StreamKeys.ProblemOf("YouTube", TwitchKey)!.Contains("Twitch"), "a Twitch key for YouTube is not noticed");
        foreach (var wrong in new[] { "hello", "my stream key is secret", "••••••••••••••••" })
            Check.That(StreamKeys.ProblemOf("Twitch", wrong) is not null, wrong + " is taken for a key");
    }

    [Test]
    public static void TheVideoIsAsLargeAsChosen()
    {
        Check.Equal((1920, 1080), SizeOf(1920, 1080, 1080));
        Check.Equal((1280, 720), SizeOf(1280, 720, 1080), "a small canvas is not enlarged unasked");
        Check.Equal((1920, 1080), SizeOf(3840, 2160, 1080));
        Check.Equal((1728, 1080), SizeOf(2560, 1600, 1080));
        Check.Equal((2560, 1440), SizeOf(1920, 1080, 1440));
        Check.Equal((3840, 2160), SizeOf(1920, 1080, 2160));
        Check.Equal((3840, 2160), SizeOf(1280, 720, 2160));

        static (int, int) SizeOf(int width, int height, int chosen) => PictureSize.Of(new CanvasSettings { Width = width, Height = height }, chosen);
    }

    [Test]
    public static void APictureLargerThanTheScreenIsDrawnInParts()
    {
        Check.Equal(1, LargePicture.Split(2560, 1440, 5120, 1440).Count);
        Check.Sequence(["0,0 3840x1080", "0,1080 3840x1080"], Split(3840, 2160, 5120, 1440));
        Check.Sequence(["0,0 1280x720", "1280,0 1280x720", "0,720 1280x720", "1280,720 1280x720"], Split(2560, 1440, 1920, 1080));
        foreach (var (w, h) in new[] { (1366, 768), (1080, 1920), (3440, 1440), (1920, 1200) })
        {
            var parts = LargePicture.Split(3840, 2160, w, h);
            Check.Equal(3840 * 2160, parts.Sum(p => p.Width * p.Height), $"{w}x{h}: all of it");
            Check.That(parts.All(p => p.Width <= w && p.Height <= h && p.X % 2 == 0 && p.Y % 2 == 0), $"{w}x{h}: a part does not fit");
        }

        static IEnumerable<string> Split(int width, int height, int screenWidth, int screenHeight) =>
            LargePicture.Split(width, height, screenWidth, screenHeight).Select(p => $"{p.X},{p.Y} {p.Width}x{p.Height}");
    }

    [Test]
    public static void YouTubeGetsALargerPictureThanTwitch() => PanelTests.InPanel(async (main, _) =>
    {
        await using var small = new LiveServer();
        await using var large = new LiveServer();
        var live = main.Live;
        (live.UseMicrophone, live.UseComputerSound) = (false, false);
        var (twitch, youTube) = (live.Services[0], live.Services[1]);
        (twitch.Address, twitch.IsOn, twitch.TypedKey) = (small.Address, true, TwitchKey);
        (youTube.Address, youTube.IsOn, youTube.TypedKey) = (large.Address, true, YouTubeKey);
        Check.That(!twitch.HasSizes && youTube.HasSizes, "Twitch takes Full HD only");
        Check.Equal("Full HD", youTube.Size.Name);
        youTube.Size = youTube.Sizes.Single(s => s.Name == "1440p");
        Check.Equal(1440, main.Studio.Config.Live.YouTubeHeight);

        await live.StartAsync();
        await StreamTests.Until(() => large.Pieces.Count(p => p.IsPicture) > 60 && small.Pieces.Count(p => p.IsPicture) > 60, 20, "a second of both streams");
        Check.Equal("2560×1440", $"{large.Description!["width"]}×{large.Description["height"]}");
        Check.Equal("1920×1080", $"{small.Description!["width"]}×{small.Description["height"]}");
        Check.That(!live.UsesAudienceView && !main.IsStudentViewOpen, "a larger picture does not need the audience view");
        Check.Equal(1, Application.Current.Windows.OfType<Window>().Count(w => w.Title.Contains("picture for the video")), "windows for the large picture on this screen");

        await live.StopAsync();
        Check.Equal(null, live.Problem);
        Check.Equal(0, Application.Current.Windows.OfType<Window>().Count(w => w.Title.Contains("picture for the video")), "windows left behind");
    });

    [Test]
    public static void OnlyChosenProgramsAreInTheList() => PanelTests.InPanel((main, _) =>
    {
        var sound = main.Live.Sound;
        Check.That(!sound.OnlyChosen && sound.Wanted is null, "everything is heard at first");
        sound.OnlyChosen = true;
        sound.Look([new("spotify.exe", true), new("Discord.exe", false)]);
        Check.Sequence(["Discord", "spotify"], sound.Programs.Select(p => p.Name).Where(n => n is "Discord" or "spotify"));
        var spotify = sound.Programs.Single(p => p.File == "spotify.exe");
        Check.That(spotify.IsPlaying, "it plays");
        spotify.IsChosen = true;
        Check.Sequence(["spotify.exe"], sound.Wanted!);
        sound.Look([new("Discord.exe", true)]);
        Check.That(sound.Programs.Contains(spotify) && !spotify.IsPlaying, "a chosen program that is closed stays in the list");
        spotify.IsChosen = false;
        sound.Look([new("Discord.exe", true)]);
        Check.That(!sound.Programs.Contains(spotify), "one that is neither chosen nor open leaves it");
        Check.Equal(0, sound.Wanted!.Count, "nothing is chosen, nothing is heard");
        return Task.CompletedTask;
    });

    [Test]
    public static void PasteTheKeyOnceAndGoLive() => PanelTests.InPanel(async (main, folder) =>
    {
        await using var server = new LiveServer();
        using var window = new MovingWindow();
        var live = new LiveViewModel(main, _ => Task.FromResult<PictureSource>(window.Handle)) { UseMicrophone = false };
        var twitch = live.Services[0];
        twitch.Address = server.Address;
        Check.That(!live.StartCommand.CanExecute(null), "Go live without a service");
        Check.Equal("Go live", live.ButtonText);

        twitch.IsOn = true;
        Check.That(twitch.AsksForKey && !twitch.HasSavedKey, "the key is not asked for");
        await live.StartAsync();
        Check.Equal("Paste the stream key first.", twitch.Problem);
        Check.That(!live.IsRunning, "it runs without a key");

        twitch.TypedKey = TwitchKey + "\n";
        await live.StartAsync();
        Check.Equal(null, twitch.Problem);
        Check.That(live.IsRunning && !twitch.CanChoose && !twitch.AsksForKey, "it does not run");
        await StreamTests.Until(() => live.IsLive, 10, "going live");
        await StreamTests.Until(() => twitch.StateText == "Live" && live.HealthState != "Info", 5, "it is said");
        Check.Equal(TwitchKey, server.Key);
        Check.That(live.ButtonText.StartsWith("00:00:"), "the time on the button: " + live.ButtonText);
        Check.That(live.Health.Contains("no sound"), "a stream without sound is not noticed: " + live.Health);
        await live.StopAsync();
        Check.That(!live.IsRunning && live.Problem is null && twitch.Problem is null && twitch.CanChoose, "it did not end properly: " + live.Problem);
        Check.Sequence([], server.Problems, "problems of the receiver");

        // The next time everything is there already.
        var again = new LiveViewModel(main, _ => Task.FromResult<PictureSource>(window.Handle));
        Check.That(again.Services[0] is { IsOn: true, HasSavedKey: true, AsksForKey: false } && !again.UseMicrophone, "it is not remembered");
        Check.That(again.StartCommand.CanExecute(null), "Go live can't be pressed");

        // The key is in no file that can be read.
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            Check.That(!reader.ReadToEnd().Contains(TwitchKey), "the key can be read in " + Path.GetFileName(file));
        }
    });

    [Test]
    public static void AWrongKeyIsAskedForAgain() => PanelTests.InPanel(async (main, _) =>
    {
        await using var server = new LiveServer { Behaves = LiveServer.Manner.SaysNo };
        using var window = new MovingWindow();
        var live = new LiveViewModel(main, _ => Task.FromResult<PictureSource>(window.Handle)) { UseMicrophone = false };
        var youTube = live.Services[1];
        (youTube.Address, youTube.IsOn, youTube.TypedKey) = (server.Address, true, YouTubeKey);
        await live.StartAsync();
        await StreamTests.Until(() => !live.IsRunning, 10, "the stream ends when nobody takes it");
        Check.Equal("YouTube did not accept the stream key. Copy it again and paste it here.", youTube.Problem);
        Check.That(youTube.AsksForKey && live.Problem is null, "the key is not asked for again");

        server.Behaves = LiveServer.Manner.Takes;
        youTube.TypedKey = "zz99-cd34-ef56-gh78-ij90";
        await live.StartAsync();
        await StreamTests.Until(() => live.IsLive, 10, "going live with the right key");
        Check.Equal("zz99-cd34-ef56-gh78-ij90", server.Key);
        await live.StopAsync();
    });

    [Test]
    public static void SoundIsSwitchedWhileLive() => PanelTests.InPanel(async (main, _) =>
    {
        await using var server = new LiveServer();
        using var window = new MovingWindow();
        var live = new LiveViewModel(main, _ => Task.FromResult<PictureSource>(window.Handle)) { UseMicrophone = false };
        (live.Services[0].Address, live.Services[0].IsOn, live.Services[0].TypedKey) = (server.Address, true, TwitchKey);
        await live.StartAsync();
        await StreamTests.Until(() => live.IsLive, 10, "going live");
        await Task.Delay(500);
        live.UseComputerSound = true;
        await StreamTests.Until(() => live.HealthState == "Good" || live.Health.StartsWith("Viewers don't hear the computer"), 5, "the change is seen: " + live.Health);
        await Task.Delay(500);
        live.UseComputerSound = false;
        await StreamTests.Until(() => live.Health.Contains("no sound"), 5, "the change back is seen");
        await live.StopAsync();
        var sounds = server.Pieces.Where(p => p.IsSound).ToList();
        Check.That(sounds.Zip(sounds.Skip(1)).All(p => p.Second.Time - p.First.Time is 21 or 22), "the sound has gaps");
    });

    [Test]
    public static void TheGoLiveButtonIsAlwaysInSight() => PanelTests.InPanel(async (main, _) =>
    {
        var work = System.Windows.SystemParameters.WorkArea;
        var window = new GoLiveWindow(main.Live) { ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = work.Left + 80, Top = work.Top + 80 };
        window.Show();
        try
        {
            Check.Equal(work.Height, window.MaxHeight, "it can be higher than the screen");
            // Near the lower edge something opens in it: it goes up as far as it has grown.
            window.Top = work.Bottom - window.ActualHeight - 4;
            var (top, height) = (window.Top, window.ActualHeight);
            main.Live.Alerts.ConnectCommand.Execute(null);
            await SceneTests.Until(() => window.ActualHeight > height + 20, "nothing opens");
            await SceneTests.Until(() => window.Top < top && window.Top + window.ActualHeight <= work.Bottom + 1, "it goes beyond the lower edge");

            // On a small screen the middle scrolls, and the button stays below it.
            window.MaxHeight = 420;
            await SceneTests.Until(() => window.ActualHeight <= 420 && window.Middle.ScrollableHeight > 50, "the middle does not scroll");
            var button = Find(window).Single(b => b.IsDefault);
            var at = button.TransformToAncestor(window).Transform(new System.Windows.Point(0, button.ActualHeight));
            Check.That(button.IsVisible && at.Y < window.ActualHeight, $"the button ends at {at.Y} of {window.ActualHeight}");
        }
        finally { window.Close(); }

        static IEnumerable<System.Windows.Controls.Button> Find(System.Windows.DependencyObject parent)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is System.Windows.Controls.Button button) yield return button;
                foreach (var below in Find(child)) yield return below;
            }
        }
    });
}
