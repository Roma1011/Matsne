using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace TeachingStudio.Core.Alerts;

/// <summary>
/// Hears from Twitch, over its official EventSub connection, when somebody follows, subscribes, cheers or comes over with
/// a raid. A lost connection is made again by itself.
/// </summary>
public sealed class TwitchEvents(TwitchAccount account, Action<ChannelEvent> happened, Action<string?> trouble)
{
    /// <summary>The wait after the first failed attempt; it doubles up to a minute.</summary>
    public TimeSpan FirstWait { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>What was heard already: Twitch says some things twice.</summary>
    private readonly Queue<string> _heard = [];

    /// <summary>Listens until it is cancelled, or the permission is gone (<see cref="TwitchSignedOutException"/>).</summary>
    public async Task ListenAsync(CancellationToken cancel)
    {
        var wait = FirstWait;
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                await account.CheckAsync(cancel);
                await ConnectAsync(() => wait = FirstWait, cancel);
            }
            catch (TwitchSignedOutException) { throw; }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Exception e) when (e is WebSocketException or HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                trouble(e is InvalidOperationException ? e.Message : "Alerts wait for the connection to Twitch.");
            }
            try { await Task.Delay(wait, cancel); }
            catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromSeconds(Math.Min(60, wait.TotalSeconds * 2));
        }
    }

    private async Task ConnectAsync(Action connected, CancellationToken cancel)
    {
        var socket = await EventSocket.OpenAsync(account.Addresses.Events, cancel);
        try
        {
            var silence = TimeSpan.FromSeconds(30);
            var asked = false;
            var checkedAt = DateTime.UtcNow;
            while (true)
            {
                var message = await EventSocket.ReadAsync(socket, silence, cancel);
                if (message is null) throw new WebSocketException("Closed.");
                using var json = JsonDocument.Parse(message);
                var (about, payload) = (json.RootElement.GetProperty("metadata"), json.RootElement.GetProperty("payload"));
                switch (about.GetProperty("message_type").GetString())
                {
                    case "session_welcome":
                        var session = payload.GetProperty("session");
                        // Twitch says something at least this often; after that the connection is dead.
                        if (session.TryGetProperty("keepalive_timeout_seconds", out var seconds) && seconds.ValueKind == JsonValueKind.Number) silence = TimeSpan.FromSeconds(seconds.GetInt32() + 10);
                        if (!asked) await SubscribeAsync(session.GetProperty("id").GetString()!, cancel);
                        asked = true;
                        trouble(null);
                        connected();
                        break;
                    case "session_reconnect":
                        // Twitch moves us to another server; what we asked for moves along.
                        var next = await EventSocket.OpenAsync(payload.GetProperty("session").GetProperty("reconnect_url").GetString()!, cancel);
                        var old = socket;
                        socket = next;
                        await EventSocket.CloseAsync(old);
                        break;
                    case "notification":
                        if (IsNew(about) && Read(payload) is { } what) happened(what);
                        break;
                    case "revocation":
                        throw new TwitchSignedOutException();
                }
                // Twitch wants the permission to be looked at every hour.
                if (DateTime.UtcNow - checkedAt > TimeSpan.FromMinutes(55))
                {
                    await account.CheckAsync(cancel);
                    checkedAt = DateTime.UtcNow;
                }
            }
        }
        finally { await EventSocket.CloseAsync(socket); }
    }

    private bool IsNew(JsonElement about)
    {
        var id = about.GetProperty("message_id").GetString()!;
        if (_heard.Contains(id)) return false;
        _heard.Enqueue(id);
        if (_heard.Count > 200) _heard.Dequeue();
        // Something from long ago is no news.
        return !about.TryGetProperty("message_timestamp", out var at) || !DateTimeOffset.TryParse(at.GetString(), out var time) || DateTimeOffset.UtcNow - time < TimeSpan.FromMinutes(10);
    }

    /// <summary>Asks to hear of everything; a channel without subscriptions of its own still gets the rest.</summary>
    private async Task SubscribeAsync(string session, CancellationToken cancel)
    {
        var me = account.UserId!;
        var wanted = new (string Type, string Version, object Condition)[]
        {
            ("channel.follow", "2", new { broadcaster_user_id = me, moderator_user_id = me }),
            ("channel.subscribe", "1", new { broadcaster_user_id = me }),
            ("channel.subscription.message", "1", new { broadcaster_user_id = me }),
            ("channel.subscription.gift", "1", new { broadcaster_user_id = me }),
            ("channel.cheer", "1", new { broadcaster_user_id = me }),
            ("channel.raid", "1", new { to_broadcaster_user_id = me }),
        };
        var answers = await Task.WhenAll(wanted.Select(async one =>
        {
            var body = JsonSerializer.Serialize(new { type = one.Type, version = one.Version, condition = one.Condition, transport = new { method = "websocket", session_id = session } });
            using var answer = await account.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, account.Addresses.Api + "/eventsub/subscriptions") { Content = new StringContent(body, Encoding.UTF8, "application/json") }, cancel);
            return ((int)answer.StatusCode, answer.IsSuccessStatusCode);
        }));
        if (answers.All(a => !a.IsSuccessStatusCode)) throw new InvalidOperationException($"Twitch does not send alerts just now ({answers[0].Item1}).");
    }

    /// <summary>What a message tells; null for what is no alert of its own.</summary>
    internal static ChannelEvent? Read(JsonElement payload)
    {
        var e = payload.GetProperty("event");
        return payload.GetProperty("subscription").GetProperty("type").GetString() switch
        {
            "channel.follow" => new ChannelEvent(ChannelEventKind.Follow, Text("user_name")),
            // Whoever got a subscription as a gift is told with the one who gave it.
            "channel.subscribe" => e.TryGetProperty("is_gift", out var gift) && gift.ValueKind == JsonValueKind.True ? null : new ChannelEvent(ChannelEventKind.Subscribe, Text("user_name")),
            "channel.subscription.message" => new ChannelEvent(ChannelEventKind.StillSubscribed, Text("user_name"), Number("cumulative_months"),
                e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("text", out var said) ? OneLine(said.GetString()) : ""),
            "channel.subscription.gift" => new ChannelEvent(ChannelEventKind.Gift, Named(), Number("total")),
            "channel.cheer" => new ChannelEvent(ChannelEventKind.Cheer, Named(), Number("bits"), OneLine(Text("message"))),
            "channel.raid" => new ChannelEvent(ChannelEventKind.Raid, Text("from_broadcaster_user_name"), Number("viewers")),
            _ => null,
        };

        string? Text(string name) => e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        int Number(string name) => e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;
        string? Named() => e.TryGetProperty("is_anonymous", out var hidden) && hidden.ValueKind == JsonValueKind.True ? null : Text("user_name");
        static string OneLine(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
