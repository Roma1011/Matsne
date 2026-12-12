using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using TeachingStudio.Core.Alerts;

namespace TeachingStudio.Tests;

/// <summary>Stands in for Twitch: signing in with a code, renewing the permission, and the connection that brings what happens.</summary>
internal sealed class TwitchServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly ConcurrentQueue<WebSocket> _sockets = [];
    private readonly string _host;
    private int _asked, _session, _token;

    public TwitchServer()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _host = $"localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }
        _listener.Prefixes.Add($"http://{_host}/");
        _listener.Start();
        _ = ServeAsync();
    }

    public TwitchAddresses Addresses => new($"http://{_host}/oauth2", $"http://{_host}/helix", $"ws://{_host}/ws");

    /// <summary>The user says yes on the page after this many questions of the program.</summary>
    public int YesAfter { get; set; } = 1;
    /// <summary>The permission that is good now; the others are refused.</summary>
    public string Good => $"access{_token}";
    public bool RefusesToRenew { get; set; }
    public ConcurrentQueue<string> Wanted { get; } = [];
    public List<string> Refused { get; } = [];
    public int Connections => _session;
    public int Renewed { get; private set; }

    /// <summary>The permission gets old, as Twitch's does after four hours.</summary>
    public void Expire() => _token++;

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            _ = Task.Run(() => AnswerAsync(context));
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        var request = context.Request;
        if (request.IsWebSocketRequest)
        {
            var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            _sockets.Enqueue(socket);
            await SayAsync(socket, "session_welcome", new { session = new { id = $"session{Interlocked.Increment(ref _session)}", status = "connected", keepalive_timeout_seconds = 10 } });
            return;
        }
        using var reader = new StreamReader(request.InputStream);
        var body = await reader.ReadToEndAsync();
        var form = System.Web.HttpUtility.ParseQueryString(request.ContentType?.Contains("form") == true ? body : "");
        var (status, answer) = request.Url!.AbsolutePath switch
        {
            "/oauth2/device" when form["client_id"] == "test" && form["scopes"] == TwitchAccount.Scopes =>
                (200, (object)new { device_code = "device", user_code = "ABCDEFGH", verification_uri = "https://www.twitch.tv/activate?device-code=ABCDEFGH", interval = 1, expires_in = 30 }),
            "/oauth2/token" when form["grant_type"] == "refresh_token" => Renew(form["refresh_token"]),
            "/oauth2/token" when form["device_code"] == "device" => ++_asked > YesAfter
                ? (200, new { access_token = Good, refresh_token = $"refresh{_token}", expires_in = 14000, token_type = "bearer" })
                : (400, new { status = 400, message = "authorization_pending" }),
            "/oauth2/validate" => request.Headers["Authorization"] == "OAuth " + Good ? (200, new { client_id = "test", login = "firefly", user_id = "42", expires_in = 100 }) : (401, new { message = "invalid access token" }),
            "/helix/eventsub/subscriptions" => Subscribe(request, body),
            "/oauth2/revoke" => (200, new { }),
            _ => (404, new { message = "not found" }),
        };
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(answer));
        context.Response.Close();
    }

    private (int, object) Renew(string? with)
    {
        // Each can be used only once.
        if (RefusesToRenew || with != $"refresh{_token - 1}") return (400, new { status = 400, message = "Invalid refresh token" });
        Renewed++;
        return (200, new { access_token = Good, refresh_token = $"refresh{_token}" });
    }

    private (int, object) Subscribe(HttpListenerRequest request, string body)
    {
        if (request.Headers["Authorization"] != "Bearer " + Good || request.Headers["Client-Id"] != "test") return (401, new { message = "no" });
        using var json = JsonDocument.Parse(body);
        var type = json.RootElement.GetProperty("type").GetString()!;
        if (Refused.Contains(type)) return (403, new { message = "subscription missing proper authorization" });
        Wanted.Enqueue($"{type} {json.RootElement.GetProperty("version").GetString()} {json.RootElement.GetProperty("transport").GetProperty("session_id").GetString()}");
        return (202, new { });
    }

    /// <summary>Something happened on the channel.</summary>
    public Task HappensAsync(string type, object what, string? id = null) =>
        SayAsync(_sockets.Last(), "notification", new { subscription = new { type }, @event = what }, id);

    public Task MoveAsync() => SayAsync(_sockets.Last(), "session_reconnect", new { session = new { id = "session", reconnect_url = Addresses.Events + "?again" } });

    /// <summary>The internet is gone for a moment.</summary>
    public void Cut() => _sockets.Last().Abort();

    private static async Task SayAsync(WebSocket socket, string type, object payload, string? id = null)
    {
        var message = new { metadata = new { message_id = id ?? Guid.NewGuid().ToString(), message_type = type, message_timestamp = DateTime.UtcNow.ToString("o") }, payload };
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    public ValueTask DisposeAsync()
    {
        foreach (var socket in _sockets) socket.Abort();
        _listener.Close();
        return ValueTask.CompletedTask;
    }
}
