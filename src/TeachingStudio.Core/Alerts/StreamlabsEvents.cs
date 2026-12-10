using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace TeachingStudio.Core.Alerts;

/// <summary>Streamlabs does not accept the token: it was copied wrong, or made new there.</summary>
public sealed class StreamlabsRefusedException() : Exception("Streamlabs does not accept this token. Copy it there again and paste it here.");

/// <summary>
/// Hears from the user's Streamlabs account, over its official Socket API, what happens on their Twitch and YouTube
/// channels. ShowBright draws the alerts itself. A lost connection is made again by itself.
/// </summary>
/// <remarks>The connection speaks Socket.IO 2: "0…" opens, "40" welcomes, "44…" refuses, "42[name, data]" tells something, and "2" has to be sent now and then.</remarks>
public sealed class StreamlabsEvents(string token, Action<ChannelEvent> happened, Action<string?> trouble)
{
    public const string RealAddress = "wss://sockets.streamlabs.com";
    /// <summary>The page with the token, "Your Socket API Token" under API Tokens.</summary>
    public const string TokenPage = "https://streamlabs.com/dashboard#/settings/api-settings";

    /// <summary>Where Streamlabs is; tests have one of their own.</summary>
    public string Address { get; init; } = RealAddress;
    /// <summary>The wait after the first failed attempt; it doubles up to a minute.</summary>
    public TimeSpan FirstWait { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Somebody who gives five subscriptions is told once, not five times: this long the next one is waited for.</summary>
    public TimeSpan GiftsWithin { get; init; } = TimeSpan.FromSeconds(2.5);

    private readonly Queue<string> _heard = [];
    private readonly Dictionary<(ChannelEventKind Kind, string Name), int> _gifts = [];

    /// <summary>The pasted text without what is copied along by accident.</summary>
    public static string Clean(string typed) => string.Concat(typed.Where(c => !char.IsWhiteSpace(c) && c is not ('"' or '\'')));

    /// <summary>Asks Streamlabs whether the token is good; throws <see cref="StreamlabsRefusedException"/> when it is not.</summary>
    public async Task CheckAsync(CancellationToken cancel)
    {
        var (socket, _) = await ConnectAsync(cancel);
        await EventSocket.CloseAsync(socket);
    }

    /// <summary>Listens until it is cancelled, or the token is refused (<see cref="StreamlabsRefusedException"/>).</summary>
    public async Task ListenAsync(CancellationToken cancel)
    {
        var (wait, refused) = (FirstWait, 0);
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                var (socket, every) = await ConnectAsync(cancel);
                (wait, refused) = (FirstWait, 0);
                trouble(null);
                await HearAsync(socket, every, cancel);
            }
            // The token was good before: one refusal can be a hiccup of the server, three are none.
            catch (StreamlabsRefusedException) when (++refused < 3) { }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                trouble("Alerts wait for the connection to Streamlabs.");
            }
            try { await Task.Delay(wait, cancel); }
            catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromSeconds(Math.Min(60, wait.TotalSeconds * 2));
        }
    }

    /// <summary>Connects and waits for the welcome.</summary>
    /// <returns>The connection, and how often it wants to hear from us.</returns>
    private async Task<(ClientWebSocket Socket, TimeSpan Every)> ConnectAsync(CancellationToken cancel)
    {
        var socket = await EventSocket.OpenAsync($"{Address}/socket.io/?EIO=3&transport=websocket&token={Uri.EscapeDataString(token)}", cancel);
        try
        {
            var every = TimeSpan.FromSeconds(10);
            while (true)
            {
                var message = await EventSocket.ReadAsync(socket, TimeSpan.FromSeconds(15), cancel) ?? throw new WebSocketException("Closed.");
                if (message.StartsWith("44", StringComparison.Ordinal)) throw new StreamlabsRefusedException();
                if (message.StartsWith("40", StringComparison.Ordinal)) return (socket, every);
                if (!message.StartsWith('0')) continue;
                using var json = JsonDocument.Parse(message.AsMemory(1));
                if (json.RootElement.TryGetProperty("pingInterval", out var ms) && ms.TryGetInt32(out var often)) every = TimeSpan.FromMilliseconds(Math.Clamp(often, 1000, 60_000));
            }
        }
        catch
        {
            await EventSocket.CloseAsync(socket);
            throw;
        }
    }

    private async Task HearAsync(ClientWebSocket socket, TimeSpan every, CancellationToken cancel)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var calling = CallAsync(socket, every, ended.Token);
        try
        {
            while (true)
            {
                // Each call is answered: when nothing comes for so long, the connection is dead.
                var message = await EventSocket.ReadAsync(socket, every * 2 + TimeSpan.FromSeconds(10), cancel) ?? throw new WebSocketException("Closed.");
                if (message.StartsWith("41", StringComparison.Ordinal)) throw new WebSocketException("Closed.");
                if (!message.StartsWith("42", StringComparison.Ordinal)) continue;
                using var json = JsonDocument.Parse(message.AsMemory(2));
                if (json.RootElement is { ValueKind: JsonValueKind.Array } told && told.GetArrayLength() > 1 && told[0].ValueEquals("event")) Tell(told[1], cancel);
            }
        }
        finally
        {
            await ended.CancelAsync();
            await calling;
            await EventSocket.CloseAsync(socket);
        }
    }

    private static async Task CallAsync(ClientWebSocket socket, TimeSpan every, CancellationToken cancel)
    {
        try
        {
            while (true)
            {
                await Task.Delay(every, cancel);
                await socket.SendAsync("2"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException) { } // the one who reads notices it
    }

    private void Tell(JsonElement data, CancellationToken cancel)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("message", out var message)) return;
        var (type, from) = (Text(data, "type") ?? "", Text(data, "for") ?? "");
        foreach (var one in message.ValueKind == JsonValueKind.Array ? message.EnumerateArray().ToArray() : [message])
        {
            if (one.ValueKind != JsonValueKind.Object || Read(type, from, one) is not { } what) continue;
            // Someone who shows an alert again at Streamlabs wants to see it again.
            if (!Yes(one, "repeat") && Text(one, "_id") is { } id && !IsNew(id)) continue;
            if (what is { Kind: ChannelEventKind.Gift or ChannelEventKind.GiftMember, Name: { } giver }) Collect(what.Kind, giver, cancel);
            else happened(what);
        }
    }

    private bool IsNew(string id)
    {
        if (_heard.Contains(id)) return false;
        _heard.Enqueue(id);
        if (_heard.Count > 200) _heard.Dequeue();
        return true;
    }

    /// <summary>Each present is told by itself; those of one person belong together.</summary>
    private async void Collect(ChannelEventKind kind, string giver, CancellationToken cancel)
    {
        int count;
        lock (_gifts) _gifts[(kind, giver)] = count = _gifts.GetValueOrDefault((kind, giver)) + 1;
        try { await Task.Delay(GiftsWithin, cancel); }
        catch (OperationCanceledException) { return; }
        lock (_gifts)
        {
            if (_gifts.GetValueOrDefault((kind, giver)) != count) return; // another one came, and waits for the next
            _gifts.Remove((kind, giver));
        }
        happened(new ChannelEvent(kind, giver, count));
    }

    /// <summary>What an event tells; null for what is no alert.</summary>
    internal static ChannelEvent? Read(string type, string from, JsonElement e)
    {
        if (Yes(e, "isPreview")) return null;
        var youTube = from == "youtube_account";
        var name = Text(e, "display_name") ?? Text(e, "name") ?? Text(e, "from");
        var (months, said) = (Number(e, "months"), OneLine(Text(e, "message") ?? Text(e, "comment")));
        return type switch
        {
            // Whoever follows on YouTube has "subscribed" there, and whoever pays is a "member".
            "follow" => new ChannelEvent(youTube ? ChannelEventKind.Subscribe : ChannelEventKind.Follow, name),
            "subscription" when (Text(e, "gifter_display_name") ?? Text(e, "gifter")) is { } giver => new ChannelEvent(youTube ? ChannelEventKind.GiftMember : ChannelEventKind.Gift, giver, 1),
            "subscription" when months > 1 => new ChannelEvent(youTube ? ChannelEventKind.StillMember : ChannelEventKind.StillSubscribed, name, months, said),
            "subscription" => new ChannelEvent(youTube ? ChannelEventKind.Member : ChannelEventKind.Subscribe, name, 0, said),
            "bits" => new ChannelEvent(ChannelEventKind.Cheer, name, Number(e, "amount"), said),
            "raid" or "raids" => new ChannelEvent(ChannelEventKind.Raid, name, Number(e, "raiders")),
            "donation" or "superchat" when Money(e) is { } money => new ChannelEvent(ChannelEventKind.Send, name, 0, said) { Money = money },
            _ => null,
        };
    }

    /// <summary>The sum as people read it, "$5.00".</summary>
    private static string? Money(JsonElement e) => Text(e, "displayString") ?? Text(e, "formatted_amount") ?? Text(e, "formattedAmount");

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    /// <summary>Streamlabs writes some numbers as text.</summary>
    private static int Number(JsonElement e, string name) =>
        !e.TryGetProperty(name, out var value) ? 0
        : value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) || value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), CultureInfo.InvariantCulture, out number)
            ? (int)Math.Clamp(number, 0, int.MaxValue) : 0;

    private static bool Yes(JsonElement e, string name) => e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string OneLine(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
