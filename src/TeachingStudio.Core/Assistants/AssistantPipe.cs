using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeachingStudio.Core.Assistants;

/// <summary>What an assistant asks for.</summary>
/// <param name="Tool">One of <see cref="AssistantTools.Names"/>.</param>
/// <param name="Arguments">As the assistant wrote them.</param>
/// <param name="Client">What the assistant calls itself.</param>
public sealed record AssistantCall(string Tool, JsonObject Arguments, string Client);

/// <summary>What the assistant reads: a result, or why it was not done.</summary>
public sealed record AssistantAnswer(string Text, bool IsError = false);

/// <summary>
/// The way from the command line, which the assistant starts, to the panel that runs. It stays on this computer, and
/// Windows lets only programs of the same Windows account use it.
/// </summary>
public static class AssistantPipe
{
    private const int MaxLength = 1_000_000;

    /// <param name="ownData">The panel that was started with settings of its own (--data).</param>
    public static string NameFor(bool ownData = false)
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return $"ShowBright.Assistant.{me.SessionId}{(ownData ? ".Data" : "")}";
    }

    /// <summary>Asks the panel. Null when no panel is open.</summary>
    /// <param name="wait">How long to wait for a panel that is just being opened.</param>
    public static async Task<AssistantAnswer?> AskAsync(string pipe, AssistantCall call, TimeSpan wait, CancellationToken cancel = default)
    {
        await using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(wait, cancel);
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return new AssistantAnswer("ShowBright runs as an administrator or for another Windows account, so it can't be reached. Ask the user to open it normally.", true);
        }
        try
        {
            await WriteAsync(client, call, cancel);
            return await ReadAsync<AssistantAnswer>(client, cancel) ?? throw new IOException();
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return new AssistantAnswer("ShowBright was closed before it answered.", true);
        }
    }

    internal static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancel)
    {
        var text = JsonSerializer.SerializeToUtf8Bytes(message);
        var all = new byte[4 + text.Length];
        BinaryPrimitives.WriteInt32LittleEndian(all, text.Length);
        text.CopyTo(all, 4);
        await stream.WriteAsync(all, cancel);
        await stream.FlushAsync(cancel);
    }

    internal static async Task<T?> ReadAsync<T>(Stream stream, CancellationToken cancel)
    {
        var length = new byte[4];
        await stream.ReadExactlyAsync(length, cancel);
        var size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size is < 0 or > MaxLength) throw new IOException("The message is too long.");
        var text = new byte[size];
        await stream.ReadExactlyAsync(text, cancel);
        return JsonSerializer.Deserialize<T>(text);
    }
}

/// <summary>The panel's end: answers one question per connection.</summary>
/// <param name="pipe">From <see cref="AssistantPipe.NameFor"/>.</param>
/// <param name="run">Does what is asked.</param>
/// <param name="problem">Told once when assistants can't reach the panel.</param>
public sealed class AssistantListener(string pipe, Func<AssistantCall, Task<AssistantAnswer>> run, Action<string> problem) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private bool _told;

    public void Start() => _ = Task.Run(ListenAsync);

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token);
                _ = AnswerAsync(server);
                server = null;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!_told) problem(e.Message);
                _told = true;
                try { await Task.Delay(TimeSpan.FromSeconds(5), _stop.Token); }
                catch (OperationCanceledException) { return; }
            }
            finally
            {
                if (server is not null) await server.DisposeAsync();
            }
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream server)
    {
        await using var _ = server;
        try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            patience.CancelAfter(TimeSpan.FromSeconds(10));
            if (await AssistantPipe.ReadAsync<AssistantCall>(server, patience.Token) is not { } call) return;
            await AssistantPipe.WriteAsync(server, await run(call), _stop.Token);
        }
        catch (Exception e) when (e is IOException or JsonException or OperationCanceledException or ObjectDisposedException)
        {
            // The assistant went away, or something else wrote into the pipe.
        }
    }

    public void Dispose() => _stop.Cancel();
}
