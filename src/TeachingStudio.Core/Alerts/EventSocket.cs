using System.Net.WebSockets;
using System.Text;

namespace TeachingStudio.Core.Alerts;

/// <summary>The web socket that Twitch and Streamlabs send their news through.</summary>
internal static class EventSocket
{
    public static async Task<ClientWebSocket> OpenAsync(string address, CancellationToken cancel)
    {
        var socket = new ClientWebSocket();
        try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            patience.CancelAfter(TimeSpan.FromSeconds(20));
            await socket.ConnectAsync(new Uri(address), patience.Token);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>The next message; null when the other side has closed.</summary>
    public static async Task<string?> ReadAsync(ClientWebSocket socket, TimeSpan silence, CancellationToken cancel)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(silence);
        var (buffer, whole) = (new byte[8192], new MemoryStream());
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer, patience.Token);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            whole.Write(buffer, 0, part.Count);
            if (whole.Length > 1 << 20) throw new IOException("Too long.");
            if (part.EndOfMessage) return Encoding.UTF8.GetString(whole.GetBuffer(), 0, (int)whole.Length);
        }
    }

    public static async Task CloseAsync(ClientWebSocket socket)
    {
        using (socket)
        {
            if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, patience.Token); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException) { }
        }
    }
}
