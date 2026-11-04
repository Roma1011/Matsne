using System.IO;
using System.Text;
using TeachingStudio.App.ViewModels;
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
    public static void TheVideoIsNeverLargerThanFullHd()
    {
        Check.Equal((1920, 1080), LiveViewModel.VideoSize(1920, 1080));
        Check.Equal((1280, 720), LiveViewModel.VideoSize(1280, 720));
        Check.Equal((1920, 1080), LiveViewModel.VideoSize(3840, 2160));
        Check.Equal((1728, 1080), LiveViewModel.VideoSize(2560, 1600));
    }

    [Test]
    public static void PasteTheKeyOnceAndGoLive() => PanelTests.InPanel(async (main, folder) =>
    {
        await using var server = new LiveServer();
        using var window = new MovingWindow();
        var live = new LiveViewModel(main, () => Task.FromResult(window.Handle)) { UseMicrophone = false };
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
        var again = new LiveViewModel(main, () => Task.FromResult(window.Handle));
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
        var live = new LiveViewModel(main, () => Task.FromResult(window.Handle)) { UseMicrophone = false };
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
        var live = new LiveViewModel(main, () => Task.FromResult(window.Handle)) { UseMicrophone = false };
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
}
