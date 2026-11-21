using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeachingStudio.Core.Assistants;

/// <summary>
/// Speaks the Model Context Protocol with an AI assistant: one JSON message per line on standard input and output. It
/// knows both ways to begin: with "initialize" (versions up to 2025-11-25) and without it (2026-07-28), so it works with
/// older and newer assistants. What is asked for is passed on to the panel.
/// </summary>
/// <param name="version">ShowBright's version.</param>
/// <param name="ask">Does what was asked for, in the panel.</param>
public sealed class McpServer(string version, Func<AssistantCall, CancellationToken, Task<AssistantAnswer>> ask)
{
    internal const string Newest = "2026-07-28";
    /// <summary>Versions that begin with "initialize", newest first.</summary>
    internal static readonly string[] WithInitialize = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    private const string VersionKey = "io.modelcontextprotocol/protocolVersion";
    private const string ClientKey = "io.modelcontextprotocol/clientInfo";
    private const string ServerKey = "io.modelcontextprotocol/serverInfo";
    private const int ParseError = -32700, InvalidRequest = -32600, UnknownMethod = -32601, InvalidParams = -32602, InternalError = -32603, UnsupportedVersion = -32022;

    /// <summary>Georgian and other letters are written as they are, not as \u codes.</summary>
    internal static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
    /// <summary>What an assistant asks for at once is done in its order: the scenes come onto the panel as they were listed.</summary>
    private readonly SemaphoreSlim _turn = new(1, 1);
    private string _client = "";

    private sealed class Refused(int code, string message, JsonNode? data = null) : Exception(message)
    {
        public int Code { get; } = code;
        public JsonNode? Details { get; } = data;
    }

    /// <summary>Answers until the assistant closes its side.</summary>
    public async Task RunAsync(Stream input, Stream output, CancellationToken stop = default)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false));
        var writing = new SemaphoreSlim(1, 1);
        var open = new ConcurrentDictionary<Task, bool>();
        try
        {
            while (await reader.ReadLineAsync(stop) is { } line)
            {
                if (line.Trim().Length == 0) continue;
                // Not waited for: while something is being done, it can be cancelled.
                var task = AnswerAsync(line);
                open[task] = true;
                _ = task.ContinueWith(t => open.TryRemove(t, out _), TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        // What is still being done gets a moment to finish; the assistant is gone and waits for nothing.
        await Task.WhenAny(Task.WhenAll(open.Keys), Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None));
        foreach (var call in _running.Values) call.Cancel();

        async Task AnswerAsync(string line)
        {
            if (await HandleAsync(line) is not { } answer) return;
            await writing.WaitAsync(CancellationToken.None);
            try
            {
                await output.WriteAsync(Encoding.UTF8.GetBytes(answer + "\n"), CancellationToken.None);
                await output.FlushAsync(CancellationToken.None);
            }
            catch (IOException)
            {
                // The assistant has closed its side.
            }
            finally
            {
                writing.Release();
            }
        }
    }

    /// <summary>The answer to one line, also one line; null when it needs none.</summary>
    internal async Task<string?> HandleAsync(string line)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return Text(Failure(null, new Refused(ParseError, "This is not JSON.")));
        }
        if (message is not JsonArray several) return await HandleOneAsync(message) is { } one ? Text(one) : null;
        // Version 2025-03-26 may send several messages at once.
        if (several.Count == 0) return Text(Failure(null, new Refused(InvalidRequest, "There is nothing in it.")));
        var answers = (await Task.WhenAll(several.ToList().Select(HandleOneAsync))).OfType<JsonObject>().ToArray();
        return answers.Length == 0 ? null : Text(new JsonArray(answers));

        static string Text(JsonNode node) => node.ToJsonString(Plain);
    }

    private async Task<JsonObject?> HandleOneAsync(JsonNode? node)
    {
        if (node is not JsonObject message) return Failure(null, new Refused(InvalidRequest, "A message is a JSON object."));
        var id = message["id"];
        if (TextOf(message["method"]) is not { } method)
            return message.ContainsKey("result") || message.ContainsKey("error") ? null : Failure(id, new Refused(InvalidRequest, "There is no method."));
        var parameters = message["params"] as JsonObject ?? [];
        if (id is null)
        {
            if (method == "notifications/cancelled" && KeyOf(parameters["requestId"]) is { } gone && _running.TryGetValue(gone, out var running)) running.Cancel();
            return null;
        }
        if (id is not JsonValue || id.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number)) return Failure(null, new Refused(InvalidRequest, "The id is a text or a number."));

        var key = KeyOf(id)!;
        using var cancel = new CancellationTokenSource();
        _running[key] = cancel;
        try
        {
            var result = await ResultAsync(method, parameters, cancel.Token);
            return cancel.IsCancellationRequested ? null : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return null; // nobody waits for the answer
        }
        catch (Refused refused)
        {
            return Failure(id, refused);
        }
        catch (Exception e)
        {
            return Failure(id, new Refused(InternalError, e.Message));
        }
        finally
        {
            _running.TryRemove(key, out _);
        }
    }

    private async Task<JsonObject> ResultAsync(string method, JsonObject parameters, CancellationToken cancel)
    {
        // From 2026-07-28 on, every request says by itself which version it speaks and who asks.
        var about = parameters["_meta"] as JsonObject;
        var asked = TextOf(about?[VersionKey]);
        var isNew = asked is not null && method != "initialize";
        if (isNew && asked != Newest)
            throw new Refused(UnsupportedVersion, "Unsupported protocol version", new JsonObject
            {
                ["supported"] = new JsonArray([Newest, .. WithInitialize.Select(v => (JsonNode)v)]), ["requested"] = asked,
            });

        switch (method)
        {
            case "initialize":
                var wanted = TextOf(parameters["protocolVersion"]);
                _client = NameOf(parameters["clientInfo"]);
                return new JsonObject
                {
                    ["protocolVersion"] = WithInitialize.Contains(wanted) ? wanted : WithInitialize[0],
                    ["capabilities"] = Capabilities(), ["serverInfo"] = Server(), ["instructions"] = AssistantTools.Instructions,
                };

            case "server/discover":
                return Kept(new JsonObject
                {
                    ["supportedVersions"] = new JsonArray([Newest, .. WithInitialize.Select(v => (JsonNode)v)]),
                    ["capabilities"] = Capabilities(), ["instructions"] = AssistantTools.Instructions, ["_meta"] = new JsonObject { [ServerKey] = Server() },
                });

            case "ping" when !isNew:
                return [];

            case "tools/list":
                if (TextOf(parameters["cursor"]) is { Length: > 0 }) throw new Refused(InvalidParams, "There are no more tools.");
                var list = new JsonObject { ["tools"] = AssistantTools.List() };
                return isNew ? Kept(list) : list;

            case "tools/call":
                var tool = TextOf(parameters["name"]) ?? "";
                if (!AssistantTools.Names.Contains(tool)) throw new Refused(InvalidParams, $"Unknown tool: {tool}");
                if (parameters["arguments"] is not (null or JsonObject)) throw new Refused(InvalidParams, "The arguments are a JSON object.");
                var arguments = parameters["arguments"]?.DeepClone() as JsonObject ?? [];
                AssistantAnswer answer;
                await _turn.WaitAsync(cancel);
                try { answer = await ask(new AssistantCall(tool, arguments, isNew ? NameOf(about?[ClientKey]) : _client), cancel); }
                finally { _turn.Release(); }
                var result = new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = answer.Text }), ["isError"] = answer.IsError,
                };
                if (isNew) result["resultType"] = "complete";
                return result;

            default:
                throw new Refused(UnknownMethod, $"Unknown method: {method}");
        }
    }

    /// <summary>The tools change only with ShowBright's version, and say nothing about the user.</summary>
    private static JsonObject Kept(JsonObject result)
    {
        (result["resultType"], result["ttlMs"], result["cacheScope"]) = ("complete", 3_600_000, "public");
        return result;
    }

    private static JsonObject Capabilities() => new() { ["tools"] = new JsonObject() };
    private JsonObject Server() => new() { ["name"] = "showbright", ["title"] = "ShowBright", ["version"] = version };

    private static JsonObject Failure(JsonNode? id, Refused why)
    {
        var error = new JsonObject { ["code"] = why.Code, ["message"] = why.Message };
        if (why.Details is not null) error["data"] = why.Details;
        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = error };
    }

    private static string NameOf(JsonNode? info) => TextOf((info as JsonObject)?["name"]) ?? "";
    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    /// <summary>1 and "1" are different ids.</summary>
    private static string? KeyOf(JsonNode? id) => id?.ToJsonString();
}
