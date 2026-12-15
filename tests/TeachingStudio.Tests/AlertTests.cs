using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Alerts;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Obs;

namespace TeachingStudio.Tests;

/// <summary>Alerts: connecting Streamlabs or signing in to Twitch, hearing what happens on the channel, and telling viewers.</summary>
public static class AlertTests
{
    [Test]
    public static void AlertsSpeakTheLanguageOfTheViewers()
    {
        var english = StudentTexts.For("en").Alerts;
        Check.Equal("is following now", english.Of(new ChannelEvent(ChannelEventKind.Follow, "a")));
        Check.Equal("gave a subscription", english.Of(new ChannelEvent(ChannelEventKind.Gift, "a", 1)));
        Check.Equal("gave 5 subscriptions", english.Of(new ChannelEvent(ChannelEventKind.Gift, "a", 5)));
        Check.Equal("cheered 10\u202F000 bits", english.Of(new ChannelEvent(ChannelEventKind.Cheer, "a", 10000)));
        foreach (var texts in StudentTexts.All)
            foreach (var kind in Enum.GetValues<ChannelEventKind>())
                foreach (var n in new[] { 1, 7 })
                {
                    var text = texts.Alerts.Of(new ChannelEvent(kind, "a", n) { Money = "$5.00" });
                    Check.Equal(kind == ChannelEventKind.Send, text.Contains("$5.00"), $"{texts.Code} {kind}: {text}");
                    Check.That(text.Length > 0 && !text.Contains('{') && !text.Contains('|'), $"{texts.Code} {kind}: {text}");
                    Check.That(texts.Code == "en" || text != english.Of(new ChannelEvent(kind, "a", n) { Money = "$5.00" }), $"{texts.Code} {kind} is English");
                }
    }

    [Test]
    public static void WhatStreamlabsTellsIsUnderstood()
    {
        // The examples of https://dev.streamlabs.com/docs/socket-api, shortened.
        Is("follow", "twitch_account", """{"created_at":"2017-08-22 00:14:35","id":"1","name":"Mia","_id":"a"}""", new(ChannelEventKind.Follow, "Mia"));
        Is("subscription", "twitch_account", """{"name":"Sam","months":10,"message":"still\nhere","emotes":null,"sub_plan":"1000","sub_type":"resub","_id":"a"}""", new(ChannelEventKind.StillSubscribed, "Sam", 10, "still here"));
        Is("subscription", "twitch_account", """{"name":"Sam","months":1,"message":"","sub_plan":"Prime"}""", new(ChannelEventKind.Subscribe, "Sam"));
        Is("subscription", "twitch_account", """{"name":"Lucky","gifter":"kim","gifter_display_name":"Kim","months":1}""", new(ChannelEventKind.Gift, "Kim", 1));
        Is("bits", "twitch_account", """{"id":"1","name":"Kim","amount":"100","emotes":null,"message":"gg"}""", new(ChannelEventKind.Cheer, "Kim", 100, "gg"));
        Is("raid", "twitch_account", """{"name":"Nova","raiders":138}""", new(ChannelEventKind.Raid, "Nova", 138));
        Is("raids", "twitch_account", """{"name":"Nova","raiders":"138"}""", new(ChannelEventKind.Raid, "Nova", 138));
        // On YouTube following is called subscribing, and who pays is a member.
        Is("follow", "youtube_account", """{"publishedAt":"2017-08-17T19:59:48.000Z","id":"UC","name":"Leo"}""", new(ChannelEventKind.Subscribe, "Leo"));
        Is("subscription", "youtube_account", """{"sponsorSince":"2017","id":"UC","name":"Leo","channelUrl":"http","months":1}""", new(ChannelEventKind.Member, "Leo"));
        Is("subscription", "youtube_account", """{"name":"Leo","months":3}""", new(ChannelEventKind.StillMember, "Leo", 3));
        Is("subscription", "youtube_account", """{"name":"Leo","gifter":"Ana"}""", new(ChannelEventKind.GiftMember, "Ana", 1));
        Is("superchat", "youtube_account", """{"name":"Ana","comment":"Great stream!","amount":"2000000","currency":"USD","displayString":"$2.00","messageType":2}""", new(ChannelEventKind.Send, "Ana", 0, "Great stream!") { Money = "$2.00" });
        Is("donation", "", """{"id":1,"name":"Ana","amount":"13.37","formatted_amount":"$13.37","formattedAmount":"$13.37","message":"for coffee","currency":"USD","to":{"name":"me"},"from":"Ana"}""", new(ChannelEventKind.Send, "Ana", 0, "for coffee") { Money = "$13.37" });
        // Neither the previews of Streamlabs' own editor nor what is unknown is an alert.
        Is("follow", "twitch_account", """{"name":"Mia","isPreview":true}""", null);
        Is("streamlabels", "", """{"name":"Mia"}""", null);
        Is("donation", "", """{"name":"Mia","amount":{}}""", null);
        Check.Equal("abc", StreamlabsEvents.Clean(" \"a bc\"\r\n"));

        static void Is(string type, string from, string json, ChannelEvent? expected)
        {
            using var one = System.Text.Json.JsonDocument.Parse(json);
            Check.Equal(expected, StreamlabsEvents.Read(type, from, one.RootElement), $"{type} of {from}");
        }
    }

    [Test]
    public static void OnePastedTokenBringsAlertsOfTwitchAndYouTube() => PanelTests.InPanel(async (main, _) =>
    {
        await using var streamlabs = new StreamlabsServer();
        main.Studio.Config.Tools.StudentLanguage = "en";
        var alerts = main.Live.Alerts;
        (alerts.StreamlabsAddress, alerts.TypingPause, alerts.FirstWait) = (streamlabs.Address, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100));
        Check.That(alerts is { AsksToConnect: true, IsConnected: false, IsConnecting: false }, "it is not offered");
        string? page = null;
        alerts.OpenPage = p => page = p;
        alerts.ConnectCommand.Execute(null);
        alerts.GetTokenCommand.Execute(null);
        Check.That(alerts is { IsConnecting: true, AsksToConnect: false, CanCancel: true } && page?.StartsWith("https://streamlabs.com/", StringComparison.Ordinal) == true, "the field or the page does not open");

        // A wrong token is said at once, not in the middle of a stream.
        await alerts.TryTokenAsync("something else");
        Check.That(alerts is { IsConnecting: true, IsConnected: false } && alerts.Problem?.Contains("does not accept") == true, alerts.Problem ?? "nothing is said");
        await alerts.TryTokenAsync($" {streamlabs.Good}\r\n");
        Check.That(alerts is { IsConnected: true, IsConnecting: false, AsksToConnect: false, CanCancel: false, Problem: null }, alerts.Problem ?? "not connected");
        Check.Equal(streamlabs.Good, main.Studio.Secrets.LoadStreamlabs());
        foreach (var file in System.IO.Directory.EnumerateFiles(main.Studio.Store.Folder, "*", System.IO.SearchOption.AllDirectories))
            Check.That(!System.Text.Encoding.UTF8.GetString(await ReadAsync(file)).Contains(streamlabs.Good), $"the token can be read in {file}");

        // Nothing is heard outside a live stream.
        Check.Equal(1, streamlabs.Welcomed);
        await Task.Delay(150);
        Check.Equal(1, streamlabs.Welcomed);
        var stays = AlertsLayer.Stays;
        AlertsLayer.Stays = TimeSpan.FromMilliseconds(400);
        try
        {
            alerts.Follow(live: true);
            await SceneTests.Until(() => streamlabs.Welcomed == 2, "it does not listen");
            await streamlabs.HappensAsync("""{"type":"follow","for":"twitch_account","message":[{"name":"Mia","_id":"one"}]}""");
            await Shown("Mia", "is following now");
            // The same once more is no news; shown again on purpose it is.
            await streamlabs.HappensAsync("""{"type":"follow","for":"twitch_account","message":[{"name":"Mia","_id":"one"}]}""");
            await streamlabs.HappensAsync("""{"type":"follow","for":"youtube_account","message":[{"name":"Leo","_id":"two"}]}""");
            await Shown("Leo", "subscribed");
            await streamlabs.HappensAsync("""{"type":"follow","for":"twitch_account","message":[{"name":"Mia","_id":"one","repeat":true}]}""");
            await Shown("Mia", "is following now");
            await streamlabs.HappensAsync("""{"type":"superchat","for":"youtube_account","message":[{"name":"Ana","comment":"Great stream!","amount":"2000000","displayString":"$2.00","_id":"three"}]}""");
            await Shown("Ana", "sent $2.00", "Great stream!");
            // Three presents of one person are one alert.
            for (var i = 0; i < 3; i++) await streamlabs.HappensAsync($$"""{"type":"subscription","for":"twitch_account","message":[{"name":"Lucky{{i}}","gifter":"Kim","_id":"gift{{i}}"}]}""");
            await Shown("Kim", "gave 3 subscriptions");
            Check.That(streamlabs.Calls > 0, "it does not call, and Streamlabs would hang up");

            streamlabs.Cut();
            await SceneTests.Until(() => streamlabs.Welcomed == 3, "it does not come back");
            await streamlabs.HappensAsync("""{"type":"donation","message":[{"name":"Sam","formatted_amount":"$5.00","message":"for coffee","_id":"four"}]}""");
            await Shown("Sam", "sent $5.00", "for coffee");
            Check.That(alerts.Problem is null, alerts.Problem ?? "");

            // The token was made new at Streamlabs: after some attempts it is asked for again.
            streamlabs.Good = "new";
            var before = streamlabs.Refused;
            streamlabs.Cut();
            await SceneTests.Until(() => alerts is { IsConnected: false, IsConnecting: true }, "it still counts as connected");
            Check.Equal(before + 3, streamlabs.Refused);
            Check.That(alerts.Problem?.Contains("does not accept") == true && main.Studio.Secrets.LoadStreamlabs() is null, alerts.Problem ?? "nothing is said");
            // Pasted while live, it goes on at once.
            await alerts.TryTokenAsync("new");
            await SceneTests.Until(() => streamlabs.Welcomed == 5, "it does not go on");
            alerts.SignOutCommand.Execute(null);
            await SceneTests.Until(() => alerts is { IsConnected: false, AsksToConnect: true, Problem: null } && main.Studio.Secrets.LoadStreamlabs() is null, "it is not disconnected");
        }
        finally { AlertsLayer.Stays = stays; }

        static async Task<byte[]> ReadAsync(string file)
        {
            await using var open = new System.IO.FileStream(file, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
            var all = new System.IO.MemoryStream();
            await open.CopyToAsync(all);
            return all.ToArray();
        }

        async Task Shown(string name, string what, string message = "")
        {
            await SceneTests.Until(() => main.Compositor.AlertShown?.Name == name, $"viewers don't see {name}, but {main.Compositor.AlertShown}");
            Check.Equal((what, message), (main.Compositor.AlertShown!.What, main.Compositor.AlertShown.Message));
        }
    });

    [Test]
    public static void ViewersSeeWhoFollowsWhileTheStreamRuns() => PanelTests.InPanel(async (main, _) =>
    {
        await using var twitch = new TwitchServer();
        main.Studio.Config.Tools.StudentLanguage = "en";
        var alerts = main.Live.Alerts;
        Check.That(TwitchAccount.ShowBright.Length > 0 || !alerts.AsksToSignIn, "a sign-in is offered that can't work");
        alerts.FirstWait = TimeSpan.FromMilliseconds(100);
        alerts.Use(twitch.Addresses, "test");
        Check.That(alerts is { AsksToSignIn: true, IsSignedIn: false }, "it is not offered");
        string? page = null, code = null;
        alerts.OpenPage = p => (page, code) = (p, alerts.Code);
        await alerts.SignInAsync();
        Check.That(alerts is { IsSignedIn: true, IsAsking: false, Code: null, Problem: null }, alerts.Problem ?? "not signed in");
        Check.Equal("ABCDEFGH", code, "the code is not shown");
        Check.That(page?.Contains("twitch.tv/activate") == true, "the page does not open");
        Check.That(alerts.Hint.Contains("firefly"), alerts.Hint);
        Check.That(!System.IO.File.ReadAllText(main.Studio.Store.ConfigPath).Contains("access0"), "the permission is in studio.json");

        // Nothing is heard outside a live stream.
        Check.Equal(0, twitch.Connections);
        alerts.Follow(live: true);
        await SceneTests.Until(() => twitch.Wanted.Count == 6, "it does not ask for everything");
        Check.Sequence(["channel.cheer 1 session1", "channel.follow 2 session1", "channel.raid 1 session1", "channel.subscribe 1 session1", "channel.subscription.gift 1 session1", "channel.subscription.message 1 session1"], twitch.Wanted.Order(StringComparer.Ordinal));

        var stays = AlertsLayer.Stays;
        AlertsLayer.Stays = TimeSpan.FromMilliseconds(500);
        try
        {
            await twitch.HappensAsync("channel.follow", new { user_name = "Mia" }, "one");
            await Shown("Mia", "is following now");
            // Said twice by Twitch: shown once. Two at once: one after the other.
            await twitch.HappensAsync("channel.follow", new { user_name = "Mia" }, "one");
            await twitch.HappensAsync("channel.subscribe", new { user_name = "Lucky", tier = "1000", is_gift = true });
            await twitch.HappensAsync("channel.subscription.gift", new { user_name = (string?)null, total = 3, is_anonymous = true });
            await twitch.HappensAsync("channel.subscription.message", new { user_name = "Sam", cumulative_months = 12, message = new { text = "still\nhere" } });
            await Shown("Somebody", "gave 3 subscriptions");
            await Shown("Sam", "subscribed for 12 months", "still here");
            await SceneTests.Until(() => main.Compositor.AlertShown is null, "the last one stays");

            // Twitch moves the connection to another server: nothing is asked again and nothing is lost.
            await twitch.MoveAsync();
            await SceneTests.Until(() => twitch.Connections == 2, "it does not move");
            await Task.Delay(200);
            Check.Equal(6, twitch.Wanted.Count);
            await twitch.HappensAsync("channel.raid", new { from_broadcaster_user_name = "Nova", viewers = 20 });
            await Shown("Nova", "came over with 20 viewers");

            // The connection breaks and the permission is old by then: both are made new, without the user.
            twitch.Expire();
            twitch.Cut();
            await SceneTests.Until(() => twitch.Wanted.Count == 12, "it does not come back");
            Check.Equal(1, twitch.Renewed);
            await twitch.HappensAsync("channel.cheer", new { user_name = "Kim", is_anonymous = false, bits = 100, message = "gg" });
            await Shown("Kim", "cheered 100 bits", "gg");
            Check.That(alerts.Problem is null, alerts.Problem ?? "");

            // The stream ends, and with it the alerts.
            alerts.Follow(live: false);
            await Task.Delay(100);
            alerts.Follow(live: true);
            await SceneTests.Until(() => twitch.Wanted.Count == 18, "it does not listen again");
            twitch.RefusesToRenew = true;
            twitch.Expire();
            twitch.Cut();
            await SceneTests.Until(() => !alerts.IsSignedIn, "it still counts as signed in");
            Check.That(alerts.Problem?.Contains("Sign in again") == true, alerts.Problem ?? "nothing is said");
        }
        finally { AlertsLayer.Stays = stays; }

        async Task Shown(string name, string what, string message = "")
        {
            await SceneTests.Until(() => main.Compositor.AlertShown?.Name == name, $"viewers don't see {name}, but {main.Compositor.AlertShown}");
            var card = main.Compositor.AlertShown!;
            Check.Equal(what, card.What);
            Check.Equal(message, card.Message);
        }
    });

    [Test]
    public static void AChannelWithoutSubscriptionsStillHasAlerts() => PanelTests.InPanel(async (main, _) =>
    {
        await using var twitch = new TwitchServer { YesAfter = 0 };
        twitch.Refused.AddRange(["channel.subscribe", "channel.subscription.gift", "channel.subscription.message", "channel.cheer"]);
        var alerts = main.Live.Alerts;
        alerts.Use(twitch.Addresses, "test");
        alerts.OpenPage = _ => { };
        await alerts.SignInAsync();
        alerts.Follow(live: true);
        await SceneTests.Until(() => twitch.Wanted.Count == 2, "it gives up");
        await twitch.HappensAsync("channel.follow", new { user_name = "Mia" });
        await SceneTests.Until(() => main.Compositor.AlertShown?.Name == "Mia", "viewers don't see it");
        Check.That(alerts.Problem is null, alerts.Problem ?? "");

        // Switched off, nothing more comes; the sign-in stays for the next start.
        alerts.IsOn = false;
        await Task.Delay(100);
        Check.That(alerts.IsSignedIn, "it is signed out");
        alerts.Use(twitch.Addresses, "test");
        Check.That(alerts.IsSignedIn, "the sign-in is forgotten");
        alerts.SignOutCommand.Execute(null);
        await SceneTests.Until(() => !alerts.IsSignedIn && main.Studio.Secrets.LoadTwitch() is null, "it is not signed out");
    });

    [Test]
    public static void AlertsAreWhereTheUserPutThem() => PanelTests.InPanel(async (main, _) =>
    {
        await Task.Yield();
        var asked = 0;
        main.ArrangeRequested += (_, alerts) => asked += alerts ? 1 : 0;
        main.Live.Alerts.PlaceCommand.Execute(null);
        Check.Equal(1, asked);
        var vm = new ArrangeViewModel(main, main.Studio.LiveScene!, alerts: true);
        vm.Stage.Start();
        Check.Equal("Alerts", vm.Selected?.Name);
        Check.That(vm.Stage.AlertShown is not null && main.Compositor.AlertShown is null, "viewers see the sample, or nobody does");
        Check.Equal(new Box(580, 48, 760, 190), vm.BoxOf(vm.Selected!));
        vm.Remember();
        await vm.PutDownAsync(vm.Selected!, new Box(40, 40, 380, 95));
        Check.Equal(new Box(40, 40, 380, 95), new Core.Studio.StudioConfigStore(main.Studio.Store.Folder).LoadOrCreate().Alerts.Box);
        vm.UndoCommand.Execute(null);
        Check.That(main.Studio.Config.Alerts.Box is null, "Undo does not put them back");
        vm.Close();
    });
}
