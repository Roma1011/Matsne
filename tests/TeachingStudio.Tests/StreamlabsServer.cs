using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace TeachingStudio.Tests;

/// <summary>Stands in for Streamlabs' Socket API. It answers the way the real one was seen to: "0{…}", then "40" or "44"Authentication error"", and "3" to each "2".</summary>
internal sealed class StreamlabsServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly ConcurrentQueue<WebSocket> _sockets = [];
    private readonly string _host;

    public StreamlabsServer()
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

    public string Address => $"ws://{_host}";
    /// <summary>The token that is good.</summary>
    public string Good { get; set; } = "eyJ0b2tlbiI6IkZJUkVGTFkifQ.good";
    public int Welcomed { get; private set; }
    public int Refused { get; private set; }
    public int Calls { get; private set; }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            _ = Task.Run(() => TalkAsync(context));
        }
    }

    private async Task TalkAsync(HttpListenerContext context)
    {
        var asked = context.Request.QueryString;
        if (!context.Request.IsWebSocketRequest || context.Request.Url!.AbsolutePath != "/socket.io/" || asked["EIO"] != "3" || asked["transport"] != "websocket")
        {
            context.Response.StatusCode = 400;
            context.Response.Close();
            return;
        }
        var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
        await SendAsync(socket, """0{"sid":"abc","upgrades":[],"pingInterval":1000,"pingTimeout":20000,"maxPayload":1000000}""");
        if (asked["token"] != Good)
        {
            Refused++;
            await SendAsync(socket, "44\"Authentication error\"");
        }
        else
        {
            _sockets.Enqueue(socket);
            await SendAsync(socket, "40");
            Welcomed++;
        }
        var buffer = new byte[1000];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var got = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (got.MessageType != WebSocketMessageType.Text || Encoding.UTF8.GetString(buffer, 0, got.Count) != "2") continue;
                Calls++;
                await SendAsync(socket, "3");
            }
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or OperationCanceledException) { }
    }

    /// <summary>Tells something, as JSON.</summary>
    public Task HappensAsync(string json) => SendAsync(_sockets.Last(), $"42[\"event\",{json}]");

    /// <summary>The internet is gone for a moment.</summary>
    public void Cut() => _sockets.Last().Abort();

    private static Task SendAsync(WebSocket socket, string text) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    public ValueTask DisposeAsync()
    {
        foreach (var socket in _sockets) socket.Abort();
        _listener.Close();
        return ValueTask.CompletedTask;
    }
}
