using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace TeachingStudio.Core.Alerts;

/// <summary>Where Twitch is; tests put a server of their own here.</summary>
public sealed record TwitchAddresses(string Id, string Api, string Events)
{
    public static readonly TwitchAddresses Real = new("https://id.twitch.tv/oauth2", "https://api.twitch.tv/helix", "wss://eventsub.wss.twitch.tv/ws");
}

/// <summary>What the user is asked to do on Twitch's page: compare the code and say yes.</summary>
public sealed record TwitchCode(string Code, string Page, string Device, TimeSpan Every, TimeSpan Lasts);

/// <summary>The permission is gone (withdrawn on Twitch, or older than 30 days): the user has to sign in again.</summary>
public sealed class TwitchSignedOutException() : Exception("Twitch has ended the sign-in. Sign in again.");

/// <summary>
/// The permission to read what happens on the user's own channel. The user signs in on Twitch's page in the browser and
/// ShowBright never sees the password. What it gets can read followers, subscriptions and bits, and change nothing.
/// </summary>
public sealed class TwitchAccount(string clientId, TwitchAddresses addresses, Func<string?> load, Action<string?> save) : IDisposable
{
    /// <summary>
    /// ShowBright's own number at Twitch. It is no secret: every program that lets people sign in to Twitch shows it. Without
    /// it nobody can sign in, so the window does not offer it.
    /// </summary>
    public const string ShowBright = "";

    public const string Scopes = "moderator:read:followers channel:read:subscriptions bits:read";

    private sealed record Saved(string Access, string Refresh, string UserId, string Name);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim _renewing = new(1, 1);
    private Saved? _now = Read(load());

    public TwitchAddresses Addresses => addresses;
    public bool IsSignedIn => _now is not null;
    /// <summary>The channel.</summary>
    public string? Name => _now?.Name;
    public string? UserId => _now?.UserId;

    public async Task<TwitchCode> AskAsync(CancellationToken cancel)
    {
        using var answer = await PostAsync("/device", [new("client_id", clientId), new("scopes", Scopes)], cancel);
        using var body = await BodyAsync(answer, cancel);
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException($"Twitch did not answer as expected ({MessageOf(body) ?? ((int)answer.StatusCode).ToString()}). Try again later.");
        var code = body.RootElement;
        return new TwitchCode(code.GetProperty("user_code").GetString()!, code.GetProperty("verification_uri").GetString()!, code.GetProperty("device_code").GetString()!,
            TimeSpan.FromSeconds(Math.Max(1, code.GetProperty("interval").GetInt32())), TimeSpan.FromSeconds(code.GetProperty("expires_in").GetInt32()));
    }

    /// <summary>Waits until the user said yes on Twitch's page. False when the code got too old.</summary>
    public async Task<bool> WaitAsync(TwitchCode code, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + code.Lasts;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(code.Every, cancel);
            using var answer = await PostAsync("/token",
                [new("client_id", clientId), new("scopes", Scopes), new("device_code", code.Device), new("grant_type", "urn:ietf:params:oauth:grant-type:device_code")], cancel);
            using var body = await BodyAsync(answer, cancel);
            if (answer.IsSuccessStatusCode)
            {
                await KeepAsync(body.RootElement, cancel);
                return true;
            }
            if (MessageOf(body) is not { } why || why.Contains("pending", StringComparison.OrdinalIgnoreCase)) continue;
            if (why.Contains("invalid device code", StringComparison.OrdinalIgnoreCase)) return false;
            throw new InvalidOperationException($"Twitch did not allow it: {why}.");
        }
        return false;
    }

    /// <summary>Asks Twitch about the permission, as it wants every program to do now and then, and renews it when it is old.</summary>
    public async Task CheckAsync(CancellationToken cancel)
    {
        if (_now is not { } now) throw new TwitchSignedOutException();
        if (await WhoAsync(now.Access, cancel) is null) await RenewAsync(now, cancel);
    }

    /// <summary>Asks Twitch for something; renews the permission first when it is old.</summary>
    public async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> request, CancellationToken cancel)
    {
        for (var again = false; ; again = true)
        {
            if (_now is not { } now) throw new TwitchSignedOutException();
            using var message = request();
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", now.Access);
            message.Headers.Add("Client-Id", clientId);
            var answer = await _http.SendAsync(message, cancel);
            if (answer.StatusCode != HttpStatusCode.Unauthorized || again) return answer;
            answer.Dispose();
            await RenewAsync(now, cancel);
        }
    }

    /// <summary>Gives the permission back and forgets it.</summary>
    public async Task SignOutAsync()
    {
        if (_now is not { } now) return;
        Forget();
        try { (await PostAsync("/revoke", [new("client_id", clientId), new("token", now.Access)], CancellationToken.None)).Dispose(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { } // it ends by itself after a few hours
    }

    private void Forget()
    {
        _now = null;
        save(null);
    }

    private async Task RenewAsync(Saved old, CancellationToken cancel)
    {
        await _renewing.WaitAsync(cancel);
        try
        {
            // Somebody else renewed it meanwhile. (It can be done only once with each.)
            if (_now is { } now && now.Refresh != old.Refresh) return;
            using var answer = await PostAsync("/token", [new("client_id", clientId), new("grant_type", "refresh_token"), new("refresh_token", old.Refresh)], cancel);
            using var body = await BodyAsync(answer, cancel);
            if (answer.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                Forget();
                throw new TwitchSignedOutException();
            }
            answer.EnsureSuccessStatusCode();
            Keep(new Saved(body.RootElement.GetProperty("access_token").GetString()!, body.RootElement.GetProperty("refresh_token").GetString()!, old.UserId, old.Name));
        }
        finally { _renewing.Release(); }
    }

    private async Task KeepAsync(JsonElement token, CancellationToken cancel)
    {
        var access = token.GetProperty("access_token").GetString()!;
        var (id, name) = await WhoAsync(access, cancel) ?? throw new InvalidOperationException("Twitch did not say which channel it is. Try again.");
        Keep(new Saved(access, token.GetProperty("refresh_token").GetString()!, id, name));
    }

    private void Keep(Saved now)
    {
        _now = now;
        save(JsonSerializer.Serialize(now));
    }

    private static Saved? Read(string? saved)
    {
        try { return saved is null ? null : JsonSerializer.Deserialize<Saved>(saved); }
        catch (JsonException) { return null; }
    }

    /// <summary>Whose permission it is; null when it is no longer good.</summary>
    private async Task<(string Id, string Name)?> WhoAsync(string access, CancellationToken cancel)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, addresses.Id + "/validate");
        message.Headers.Authorization = new AuthenticationHeaderValue("OAuth", access);
        using var answer = await _http.SendAsync(message, cancel);
        if (answer.StatusCode == HttpStatusCode.Unauthorized) return null;
        answer.EnsureSuccessStatusCode();
        using var body = await BodyAsync(answer, cancel);
        return (body.RootElement.GetProperty("user_id").GetString()!, body.RootElement.GetProperty("login").GetString()!);
    }

    private Task<HttpResponseMessage> PostAsync(string what, KeyValuePair<string, string>[] fields, CancellationToken cancel) =>
        _http.PostAsync(addresses.Id + what, new FormUrlEncodedContent(fields), cancel);

    private static async Task<JsonDocument> BodyAsync(HttpResponseMessage answer, CancellationToken cancel)
    {
        var text = await answer.Content.ReadAsStringAsync(cancel);
        try { return JsonDocument.Parse(text); }
        catch (JsonException) { return JsonDocument.Parse("{}"); }
    }

    private static string? MessageOf(JsonDocument body) =>
        body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;

    public void Dispose() => _http.Dispose();
}
