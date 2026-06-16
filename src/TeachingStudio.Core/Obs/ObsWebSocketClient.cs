using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TeachingStudio.Core.Obs;

/// <summary>Raised when OBS rejects a request (requestStatus.result == false).</summary>
public sealed class ObsRequestException(string requestType, int code, string? comment)
    : Exception($"OBS rejected {requestType} (code {code}){(string.IsNullOrWhiteSpace(comment) ? "" : ": " + comment)}")
{
    public string RequestType { get; } = requestType;
    public int Code { get; } = code;
    public string? Comment { get; } = comment;
}

/// <summary>Raised when the WebSocket connection or authentication fails.</summary>
public sealed class ObsConnectionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>An event pushed by OBS (op 5).</summary>
public sealed record ObsEvent(string EventType, JsonElement Data);

/// <summary>
/// Minimal, dependency-free client for the native obs-websocket v5 protocol (bundled with OBS 28+).
/// Handles Hello/Identify with challenge-response authentication, request/response
/// correlation and event dispatch. Thread-safe for concurrent requests.
/// </summary>
public sealed class ObsWebSocketClient : IAsyncDisposable
{
    // Event subscription flags (obs-websocket EventSubscription enum).
    private const int SubGeneral = 1, SubConfig = 2, SubScenes = 4, SubInputs = 8, SubSceneItems = 128, SubUi = 1024;
    private const int EventSubscriptions = SubGeneral | SubConfig | SubScenes | SubInputs | SubSceneItems | SubUi;

    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _loopCts;
    private Task? _receiveLoop;
    private volatile bool _identified;

    public event Action<ObsEvent>? EventReceived;
    public event Action<string>? Disconnected;

    public bool IsConnected => _identified && _socket?.State == WebSocketState.Open;
    public string? ObsVersion { get; private set; }
    public string? WebSocketVersion { get; private set; }
    public IReadOnlySet<string> AvailableRequests { get; private set; } = new HashSet<string>();

    public async Task ConnectAsync(string host, int port, string? password, CancellationToken ct = default)
    {
        await DisconnectAsync().ConfigureAwait(false);

        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("obswebsocket.json");
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await socket.ConnectAsync(new Uri($"ws://{host}:{port}"), connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            socket.Dispose();
            throw new ObsConnectionException(
                $"Cannot reach OBS WebSocket at {host}:{port}. Is OBS running with the WebSocket server enabled?", ex);
        }

        try
        {
            using var hello = await ReceiveDocumentAsync(socket, connectCts.Token).ConfigureAwait(false);
            if (hello.RootElement.GetProperty("op").GetInt32() != 0)
                throw new ObsConnectionException("Unexpected handshake from OBS (expected Hello).");

            var helloData = hello.RootElement.GetProperty("d");
            string? authentication = null;
            if (helloData.TryGetProperty("authentication", out var auth))
            {
                if (string.IsNullOrEmpty(password))
                    throw new ObsConnectionException("OBS requires a WebSocket password. Enter it in Settings.");
                authentication = ComputeAuthentication(password,
                    auth.GetProperty("salt").GetString()!, auth.GetProperty("challenge").GetString()!);
            }

            var identify = new Dictionary<string, object?>
            {
                ["op"] = 1,
                ["d"] = new Dictionary<string, object?>
                {
                    ["rpcVersion"] = 1,
                    ["authentication"] = authentication,
                    ["eventSubscriptions"] = EventSubscriptions,
                },
            };
            await SendRawAsync(socket, identify, connectCts.Token).ConfigureAwait(false);

            using var identified = await ReceiveDocumentAsync(socket, connectCts.Token).ConfigureAwait(false);
            if (identified.RootElement.GetProperty("op").GetInt32() != 2)
                throw new ObsConnectionException("OBS did not accept the identification.");
        }
        catch (ObsConnectionException)
        {
            socket.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            var reason = socket.CloseStatus == (WebSocketCloseStatus)4009
                ? "Authentication failed: the OBS WebSocket password is wrong."
                : $"Handshake with OBS failed: {socket.CloseStatusDescription ?? ex.Message}";
            socket.Dispose();
            throw new ObsConnectionException(reason, ex);
        }

        _socket = socket;
        _identified = true;
        _loopCts = new CancellationTokenSource();
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(socket, _loopCts.Token));

        var version = await RequestAsync("GetVersion", ct: ct).ConfigureAwait(false);
        ObsVersion = version.GetProperty("obsVersion").GetString();
        WebSocketVersion = version.GetProperty("obsWebSocketVersion").GetString();
        AvailableRequests = version.GetProperty("availableRequests").EnumerateArray()
            .Select(e => e.GetString()!).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Sends a request and returns its responseData (an empty object when OBS returns none).</summary>
    public async Task<JsonElement> RequestAsync(string requestType, object? requestData = null,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var socket = _socket;
        if (socket is null || !IsConnected)
            throw new ObsConnectionException("Not connected to OBS.");

        var requestId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = tcs;

        var message = new Dictionary<string, object?>
        {
            ["op"] = 6,
            ["d"] = new Dictionary<string, object?>
            {
                ["requestType"] = requestType,
                ["requestId"] = requestId,
                ["requestData"] = requestData,
            },
        };

        try
        {
            await SendRawAsync(socket, message, ct).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
            using (timeoutCts.Token.Register(() => tcs.TrySetCanceled()))
            {
                var response = await tcs.Task.ConfigureAwait(false);
                var status = response.GetProperty("requestStatus");
                if (!status.GetProperty("result").GetBoolean())
                {
                    throw new ObsRequestException(requestType,
                        status.GetProperty("code").GetInt32(),
                        status.TryGetProperty("comment", out var c) ? c.GetString() : null);
                }

                return response.TryGetProperty("responseData", out var data)
                    ? data
                    : JsonDocument.Parse("{}").RootElement.Clone();
            }
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ObsConnectionException($"OBS did not answer {requestType} in time.");
        }
        finally
        {
            _pending.TryRemove(requestId, out _);
        }
    }

    public async Task DisconnectAsync()
    {
        _identified = false;
        var socket = _socket;
        _socket = null;
        _loopCts?.Cancel();
        if (socket is not null)
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Closing is best effort.
            }
            socket.Dispose();
        }

        FailPending(new ObsConnectionException("Disconnected from OBS."));
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);

    internal static string ComputeAuthentication(string password, string salt, string challenge)
    {
        var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        string reason = "Connection closed.";
        try
        {
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var doc = await ReceiveDocumentAsync(socket, ct).ConfigureAwait(false);
                var root = doc.RootElement;
                var op = root.GetProperty("op").GetInt32();
                var d = root.GetProperty("d");

                if (op == 7)
                {
                    var id = d.GetProperty("requestId").GetString();
                    if (id is not null && _pending.TryRemove(id, out var tcs))
                        tcs.TrySetResult(d.Clone());
                }
                else if (op == 5)
                {
                    var evt = new ObsEvent(d.GetProperty("eventType").GetString() ?? "",
                        d.TryGetProperty("eventData", out var data) ? data.Clone() : default);
                    try { EventReceived?.Invoke(evt); } catch { /* subscriber errors must not kill the loop */ }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return; // Intentional disconnect.
        }
        catch (Exception ex)
        {
            reason = socket.CloseStatusDescription is { Length: > 0 } desc ? desc : ex.Message;
        }

        if (ct.IsCancellationRequested) return;
        _identified = false;
        FailPending(new ObsConnectionException("Lost connection to OBS: " + reason));
        Disconnected?.Invoke(reason);
    }

    private void FailPending(Exception ex)
    {
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var tcs))
                tcs.TrySetException(ex);
        }
    }

    private async Task SendRawAsync(ClientWebSocket socket, object message, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static async Task<JsonDocument> ReceiveDocumentAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new WebSocketException($"OBS closed the connection ({(int?)socket.CloseStatus}: {socket.CloseStatusDescription}).");
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) break;
        }

        ms.Position = 0;
        return await JsonDocument.ParseAsync(ms, cancellationToken: ct).ConfigureAwait(false);
    }
}
