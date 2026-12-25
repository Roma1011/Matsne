using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Assistants;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Tests;

/// <summary>
/// AI assistants: the protocol they speak, what they may do in the panel, and how the AI programs are connected. The
/// settings of the AI programs on this computer are never touched: every test has places of its own.
/// </summary>
public static class AssistantTests
{
    // ------------------------------------------------------------------ the protocol

    private static McpServer Server(List<AssistantCall>? calls = null, Func<AssistantCall, CancellationToken, Task<AssistantAnswer>>? ask = null) =>
        new("2.7.0", ask ?? ((call, _) =>
        {
            calls?.Add(call);
            return Task.FromResult(new AssistantAnswer($"did {call.Tool}", call.Tool == "remove_scene"));
        }));

    private static JsonNode Ask(McpServer server, string message) => JsonNode.Parse(server.HandleAsync(message).GetAwaiter().GetResult() ?? throw new CheckFailed("no answer to " + message))!;

    [Test]
    public static void AssistantsUntilNowBeginWithInitialize()
    {
        var calls = new List<AssistantCall>();
        var server = Server(calls);
        foreach (var (wanted, given) in new[] { ("2025-06-18", "2025-06-18"), ("2024-11-05", "2024-11-05"), ("2031-01-01", "2025-11-25") })
        {
            var hello = Ask(server, $$$$$"""{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"{{{{{wanted}}}}}","capabilities":{},"clientInfo":{"name":"claude-ai","version":"0.1"}}}""");
            Check.Equal(given, (string?)hello["result"]!["protocolVersion"]);
            Check.Equal("matsne", (string?)hello["result"]!["serverInfo"]!["name"]);
            Check.That(hello["result"]!["capabilities"]!["tools"] is JsonObject && hello["result"]!["instructions"] is not null, "nothing about the tools");
        }
        Check.Equal<string?>(null, server.HandleAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""").Result);
        Check.Equal("""{"jsonrpc":"2.0","id":"a","result":{}}""", server.HandleAsync("""{"jsonrpc":"2.0","id":"a","method":"ping"}""").Result);
        var list = Ask(server, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")["result"]!;
        Check.Equal(AssistantTools.Names.Count, list["tools"]!.AsArray().Count);
        Check.That(list["resultType"] is null, "an older assistant gets what it does not know");

        var answer = Ask(server, """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"add_scene","arguments":{"shows":"camera","name":"მე"}}}""")["result"]!;
        Check.Equal("did add_scene", (string?)answer["content"]![0]!["text"]);
        Check.Equal(false, (bool)answer["isError"]!);
        Check.That(calls[^1] is { Client: "claude-ai" } call && (string?)call.Arguments["name"] == "მე", "the call is not passed on as it was");
        Check.Equal(true, (bool)Ask(server, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"remove_scene"}}""")["result"]!["isError"]!);
    }

    [Test]
    public static void NewAssistantsSayTheirVersionEachTime()
    {
        const string Meta = "\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientInfo\":{\"name\":\"codex-mcp-client\",\"version\":\"9\"}}";
        var calls = new List<AssistantCall>();
        var server = Server(calls);
        var about = Ask(server, $$$$$"""{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{{{{{{Meta}}}}}}}""")["result"]!;
        Check.Equal("2026-07-28", (string?)about["supportedVersions"]![0]);
        Check.Equal("Matsne", (string?)about["_meta"]!["io.modelcontextprotocol/serverInfo"]!["title"]);
        foreach (var (method, more) in new[] { ("server/discover", ""), ("tools/list", "") })
        {
            var result = Ask(server, $$$$$"""{"jsonrpc":"2.0","id":2,"method":"{{{{{method}}}}}","params":{{{{{{Meta}}}}}{{{{{more}}}}}}}""")["result"]!;
            Check.That((string?)result["resultType"] == "complete" && result["ttlMs"] is not null && (string?)result["cacheScope"] == "public", $"{method} says not how long it holds");
        }
        var answer = Ask(server, $$$$$"""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{{{{{{Meta}}}}},"name":"get_panel","arguments":{}}}""")["result"]!;
        Check.That((string?)answer["resultType"] == "complete" && answer["ttlMs"] is null, "the answer is not one of the new version");
        Check.Equal("codex-mcp-client", calls[^1].Client);

        var future = Ask(server, Meta.Replace("2026-07-28", "2030-01-01") is var later ? $$$$$"""{"jsonrpc":"2.0","id":4,"method":"tools/list","params":{{{{{{later}}}}}}}""" : "")["error"]!;
        Check.Equal(-32022, (int)future["code"]!);
        Check.Equal("2030-01-01", (string?)future["data"]!["requested"]);
        Check.Equal(-32601, (int)Ask(server, $$$$$"""{"jsonrpc":"2.0","id":5,"method":"ping","params":{{{{{{Meta}}}}}}}""")["error"]!["code"]!);
    }

    [Test]
    public static void WhatIsWrongIsAnsweredAsSuch()
    {
        var server = Server();
        int Code(string message) => (int)Ask(server, message)["error"]!["code"]!;
        Check.Equal(-32700, Code("{ not json"));
        Check.Equal(-32600, Code("[]"));
        Check.Equal(-32600, Code("5"));
        Check.Equal(-32600, Code("""{"jsonrpc":"2.0","id":1}"""));
        Check.Equal(-32600, Code("""{"jsonrpc":"2.0","id":{"a":1},"method":"ping"}"""));
        Check.Equal(-32601, Code("""{"jsonrpc":"2.0","id":1,"method":"resources/list"}"""));
        Check.Equal(-32602, Code("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"format_disk"}}"""));
        Check.Equal(-32602, Code("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"get_panel","arguments":[1]}}"""));
        Check.Equal(-32603, (int)Ask(Server(ask: (_, _) => throw new InvalidOperationException("broken")), """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"get_panel"}}""")["error"]!["code"]!);
        Check.Equal<string?>(null, server.HandleAsync("""{"jsonrpc":"2.0","id":1,"result":{}}""").Result);
        var several = Ask(server, """[{"jsonrpc":"2.0","id":1,"method":"ping"},{"jsonrpc":"2.0","method":"notifications/initialized"},{"jsonrpc":"2.0","id":2,"method":"ping"}]""");
        Check.Equal(2, several.AsArray().Count);
    }

    [Test]
    public static void ManyMessagesAreAnsweredLineByLineAndInTheirOrder()
    {
        var order = new List<string>();
        var server = Server(ask: async (call, cancel) =>
        {
            var name = (string)call.Arguments["name"]!;
            if (name == "never") await Task.Delay(Timeout.Infinite, cancel);
            await Task.Delay(name == "first" ? 120 : 5, cancel);
            lock (order) order.Add(name);
            return new AssistantAnswer("line\nbreak");
        });
        var input = new StringBuilder();
        foreach (var (id, name) in new[] { (1, "first"), (2, "never"), (3, "second"), (4, "third") })
            input.Append($$$$$"""{"jsonrpc":"2.0","id":{{{{{id}}}}},"method":"tools/call","params":{"name":"add_scene","arguments":{"name":"{{{{{name}}}}}"}}}""").Append('\n');
        input.Append("\n{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":2}}\n");
        var output = new MemoryStream();
        server.RunAsync(new MemoryStream(Encoding.UTF8.GetBytes(input.ToString())), output).GetAwaiter().GetResult();
        Check.Sequence(["first", "second", "third"], order);
        var lines = Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check.Sequence([1, 3, 4], lines.Select(l => (int)JsonNode.Parse(l)!["id"]!), "a cancelled one gets no answer, the others one line each");
    }

    [Test]
    public static void TheToolsAreDescribedAsAssistantsExpect()
    {
        foreach (var tool in AssistantTools.List())
        {
            var name = (string)tool!["name"]!;
            Check.That(name.All(c => char.IsAsciiLetterLower(c) || c == '_'), name + " is no name for a tool");
            Check.That(((string?)tool["description"])?.Length > 40 && (string?)tool["title"] is { Length: > 0 }, name + " is not described");
            var schema = tool["inputSchema"]!;
            Check.That((string?)schema["type"] == "object" && (bool)schema["additionalProperties"]! == false, name + " takes anything");
            var known = schema["properties"]!.AsObject().Select(p => p.Key).ToList();
            foreach (var needed in schema["required"]?.AsArray() ?? []) Check.That(known.Contains((string)needed!), $"{name} needs {needed}, which is not described");
            Check.That(tool["annotations"]!["readOnlyHint"] is not null, name + " does not say whether it changes something");
        }
    }

    [Test]
    public static void TheWayToThePanelIsOpenOnlyWhileItRuns()
    {
        var pipe = "Matsne.Test." + Guid.NewGuid().ToString("N");
        var call = new AssistantCall("get_panel", new JsonObject { ["a"] = "ქართული\n\"" }, "me");
        Check.Equal(null, AssistantPipe.AskAsync(pipe, call, TimeSpan.FromMilliseconds(200)).Result, "nobody listens");
        using (var listener = new AssistantListener(pipe, async c =>
               {
                   await Task.Delay(20);
                   return new AssistantAnswer($"{c.Tool} {c.Client} {c.Arguments["a"]}");
               }, m => throw new CheckFailed(m)))
        {
            listener.Start();
            var answers = Task.WhenAll(Enumerable.Range(0, 12).Select(_ => AssistantPipe.AskAsync(pipe, call, TimeSpan.FromSeconds(5)))).Result;
            Check.That(answers.All(a => a is { IsError: false, Text: "get_panel me ქართული\n\"" }), "not everybody got the right answer");

            // Something else that writes into it, or goes away, does no harm.
            using (var other = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
            {
                other.Connect(2000);
                try { other.Write([255, 255, 255, 255, 1, 2]); } catch (IOException) { /* it was shown the door already */ }
            }
            using (var other = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
            {
                other.Connect(2000);
                other.Write([4, 0, 0, 0, (byte)'n', (byte)'o', (byte)'n', (byte)'o']);
            }
            Check.That(AssistantPipe.AskAsync(pipe, call, TimeSpan.FromSeconds(5)).Result is { IsError: false }, "it does not answer any more");
        }
        Thread.Sleep(300);
        Check.Equal(null, AssistantPipe.AskAsync(pipe, call, TimeSpan.FromMilliseconds(300)).Result, "it is still open");
    }

    [Test]
    public static void SetupCanEndTheCommandLine()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ts-stop-" + Guid.NewGuid().ToString("N"));
        using var mine = AssistantStop.Listen(folder);
        using var others = AssistantStop.Listen(folder + "-other");
        Check.That(!mine.WaitOne(0), "it ends without being asked");
        using (AssistantStop.Hold(folder.ToUpperInvariant() + "\\")) Check.That(mine.WaitOne(0) && !others.WaitOne(0), "Setup reaches the wrong ones");
        // The command line of version 2.11 listens to the name of then.
        var place = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(folder).TrimEnd('\\').ToLowerInvariant())))[..16];
        using var earlier = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\ShowBright.Assistant.Stop." + place);
        using (AssistantStop.Hold(folder)) Check.That(earlier.WaitOne(0), "ShowBright's command line is not asked to end");
        Check.That(!earlier.WaitOne(0), "it can't start again");
        Check.That(!mine.WaitOne(0), "after Setup it can't start any more");
    }

    // ------------------------------------------------------------------ connecting

    private static AssistantPlaces Places(string root) => new(Path.Combine(root, "home"), Path.Combine(root, "roaming"), Path.Combine(root, "local"));
    private const string Exe = @"C:\Users\Nino O'Neil\AppData\Local\Programs\Matsne\Matsne.Cli.exe";

    private static void InFolder(Action<string> test)
    {
        var folder = Directory.CreateTempSubdirectory("ts-assistants").FullName;
        try { test(folder); }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static string Put(string text, params string[] path)
    {
        var file = Path.Combine(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    [Test]
    public static void ConnectingKeepsEverythingElseInTheSettings() => InFolder(root =>
    {
        var places = Places(root);
        Check.That(AssistantApp.All(places).All(a => !a.IsHere), "an AI program is found where none is");
        const string Before = """{"mcpServers":{"files":{"command":"npx","args":["-y","x"],"env":{"TOKEN":"ab"}}},"preferences":{"big":12345678901234567890,"name":"ნინო","html":"<b>&'"}}""";
        var claude = Put(Before, places.Local, "Claude-Data", "claude_abc", "claude_desktop_config.json");
        var older = Put("", places.Roaming, "Claude", "claude_desktop_config.json");
        var cursor = Path.Combine(places.Home, ".cursor", "mcp.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cursor)!);
        var code = Put("""{"inputs":[],"servers":{"matsne":{"type":"stdio","command":"C:\\old\\Matsne.Cli.exe","args":["mcp"],"dev":{"watch":"x"}}}}""", places.Roaming, "Code", "User", "mcp.json");

        var apps = AssistantApp.All(places).Where(a => a.IsHere).ToList();
        Check.Sequence(["Claude", "Cursor", "Visual Studio Code"], apps.Select(a => a.Name));
        Check.Sequence([AssistantLink.None, AssistantLink.None, AssistantLink.OtherCopy], apps.Select(a => a.LinkTo(Exe)));
        foreach (var app in apps) app.Connect(Exe);
        foreach (var app in apps) app.Connect(Exe); // a second time changes nothing
        Check.That(apps.All(a => a.LinkTo(Exe) == AssistantLink.Connected && a.LinkTo(Exe.ToUpperInvariant()) == AssistantLink.Connected), "not all are connected");

        var after = JsonNode.Parse(File.ReadAllText(claude))!;
        Check.Equal(Exe, (string?)after["mcpServers"]!["matsne"]!["command"]);
        Check.Equal("mcp", (string?)after["mcpServers"]!["matsne"]!["args"]![0]);
        Check.That(File.ReadAllText(claude).Contains("12345678901234567890") && File.ReadAllText(claude).Contains("ნინო") && File.ReadAllText(claude).Contains("O'Neil"), "something is written differently");
        Check.Equal(Exe, (string?)JsonNode.Parse(File.ReadAllText(older))!["mcpServers"]!["matsne"]!["command"], "the other Claude");
        Check.Equal("stdio", (string?)JsonNode.Parse(File.ReadAllText(cursor))!["mcpServers"]!["matsne"]!["type"]);
        Check.Equal("x", (string?)JsonNode.Parse(File.ReadAllText(code))!["servers"]!["matsne"]!["dev"]!["watch"], "what the user added to the entry");
        Check.That(File.Exists(claude + ".before-matsne"), "there is no copy of the settings before");

        AssistantApp.DisconnectAll(places, @"D:\another\Matsne.Cli.exe");
        Check.That(apps.All(a => a.LinkTo(Exe) == AssistantLink.Connected), "another copy of Matsne disconnects this one");
        AssistantApp.DisconnectAll(places, Exe);
        Check.That(apps.All(a => a.LinkTo(Exe) == AssistantLink.None), "Matsne is still in the settings");
        Check.That(JsonNode.DeepEquals(JsonNode.Parse(Before), JsonNode.Parse(File.ReadAllText(claude))), "the settings are not as they were: " + File.ReadAllText(claude));
    });

    [Test]
    public static void WhatStartedShowBrightStartsMatsne() => InFolder(root =>
    {
        const string Old = @"C:\Programs\ShowBright\ShowBright.Cli.exe";
        var written = Old.Replace("\\", @"\\");
        var command = Put("@echo off\r\necho %*>>\"%~dp0asked.txt\"\r\n", root, "claude.cmd");
        var places = Places(root) with { ClaudeCommand = command };
        var claude = Put("{\"mcpServers\":{\"files\":{\"command\":\"npx\"},\"showbright\":{\"command\":\"" + written + "\",\"args\":[\"mcp\"],\"env\":{\"A\":\"b\"}}}}", places.Local, "Claude-Data", "claude_abc", "claude_desktop_config.json");
        var second = Put("{}", places.Roaming, "Claude", "claude_desktop_config.json"); // one that never had it does not stop the other
        var elsewhere = "{\"mcpServers\":{\"showbright\":{\"command\":\"D:\\\\ShowBright.Cli.exe\",\"args\":[\"mcp\"]}}}";
        var cursor = Put(elsewhere, places.Home, ".cursor", "mcp.json");
        var codex = Put($"model = \"x\"\n\n[mcp_servers.showbright]\ncommand = '{Old}'\nargs = [\"mcp\"]\n\n[mcp_servers.showbright.tools.add_scene]\napproval_mode = \"approve\"\n", places.Home, ".codex", "config.toml");
        Put("{\"mcpServers\":{\"showbright\":{\"type\":\"stdio\",\"command\":\"" + written + "\",\"args\":[\"mcp\"]}}}", places.Home, ".claude.json");

        Check.Sequence(["Claude", "Claude Code", "Codex"], AssistantApp.TakeOver(places, Old, Exe));
        var list = JsonNode.Parse(File.ReadAllText(claude))!["mcpServers"]!.AsObject();
        Check.Sequence(["files", "matsne"], list.Select(e => e.Key));
        Check.Equal(Exe, (string?)list["matsne"]!["command"]);
        Check.Equal("b", (string?)list["matsne"]!["env"]!["A"], "what the user added to the entry");
        Check.Equal(Exe, (string?)JsonNode.Parse(File.ReadAllText(second))!["mcpServers"]!["matsne"]!["command"]);
        Check.Equal(elsewhere, File.ReadAllText(cursor), "a ShowBright from another folder is not the one that is replaced");
        var text = File.ReadAllText(codex);
        Check.That(!text.Contains("showbright", StringComparison.OrdinalIgnoreCase) && text.Contains("[mcp_servers.matsne.tools.add_scene]\napproval_mode = \"approve\"") && text.StartsWith("model = \"x\""), text);
        var asked = File.ReadAllLines(Path.Combine(root, "asked.txt"));
        Check.That(asked is ["mcp remove --scope user showbright", var add] && add.StartsWith("mcp add --scope user matsne --", StringComparison.Ordinal), string.Join(" / ", asked));
        // Whoever connects by hand afterwards has it only once.
        AssistantApp.All(places).Single(a => a.Name == "Cursor").Connect(Exe);
        Check.Sequence(["matsne"], JsonNode.Parse(File.ReadAllText(cursor))!["mcpServers"]!.AsObject().Select(e => e.Key));
    });

    [Test]
    public static void SettingsThatAreNotUnderstoodAreLeftAlone() => InFolder(root =>
    {
        var places = Places(root);
        foreach (var text in new[] { "{ // mine\n \"mcpServers\": {} }", "{\"mcpServers\":", "[]", "{\"mcpServers\":{},\"mcpServers\":{}}", "{\"mcpServers\":[1]}" })
        {
            var file = Put(text, places.Home, ".cursor", "mcp.json");
            var cursor = AssistantApp.All(places).Single(a => a.Name == "Cursor");
            try
            {
                cursor.Connect(Exe);
                throw new CheckFailed("it was changed: " + text);
            }
            catch (InvalidOperationException e) { Check.That(e.Message.Contains("Cursor") && e.Message.Contains(file), "it does not say which file: " + e.Message); }
            Check.Equal(text, File.ReadAllText(file));
        }
    });

    [Test]
    public static void CodexKeepsItsOwnLines() => InFolder(root =>
    {
        var places = Places(root);
        const string Before = "# mine\nmodel = \"x\"\n\n[mcp_servers.other]\ncommand = 'a.exe'\nargs = [\n  \"[mcp]\",\n]\n\n[projects.'H:\\x']\ntrust_level = \"trusted\"\n";
        var file = Put(Before, places.Home, ".codex", "config.toml");
        var codex = AssistantApp.All(places).Single(a => a.IsHere);
        Check.Equal(AssistantLink.None, codex.LinkTo(Exe));
        codex.Connect(Exe);
        Check.Equal(AssistantLink.Connected, codex.LinkTo(Exe));
        Check.Equal(Before + "\n[mcp_servers.matsne]\ncommand = \"" + Exe.Replace("\\", @"\\") + "\"\nargs = [\"mcp\"]\n", File.ReadAllText(file));

        // Codex and the user add their own lines to it, and Matsne moves to another folder.
        const string Moved = @"D:\Apps\Matsne\Matsne.Cli.exe";
        File.AppendAllText(file, "enabled = true\n\n[mcp_servers.matsne.tools.add_scene]\napproval_mode = \"approve\"\n\n[tui]\ntheme = 1\n");
        Check.Equal(AssistantLink.OtherCopy, codex.LinkTo(Moved));
        codex.Connect(Moved);
        Check.Equal(AssistantLink.Connected, codex.LinkTo(Moved));
        var text = File.ReadAllText(file);
        foreach (var kept in new[] { "enabled = true", "[mcp_servers.matsne.tools.add_scene]\napproval_mode = \"approve\"", "[tui]\ntheme = 1", $"command = '{Moved}'" }) Check.That(text.Contains(kept), $"“{kept}” is missing in {text}");
        Check.Equal(1, text.Split("[mcp_servers.matsne]").Length - 1);
        codex.Disconnect();
        Check.Equal(Before + "\n[tui]\ntheme = 1\n", File.ReadAllText(file));

        File.WriteAllText(file, "[mcp_servers]\nmatsne = { command = \"x\" }\n");
        try
        {
            codex.Connect(Exe);
            throw new CheckFailed("it is there twice now");
        }
        catch (InvalidOperationException) { }
        File.Delete(file);
        codex.Connect(Exe);
        Check.Equal(AssistantLink.Connected, codex.LinkTo(Exe), "without a settings file");
    });

    [Test]
    public static void ClaudeCodeIsAskedToChangeItsOwnSettings() => InFolder(root =>
    {
        // A stand-in for its command: it writes down what it was asked.
        var command = Put("@echo off\r\necho %*>>\"%~dp0asked.txt\"\r\nif \"%2\"==\"remove\" (echo No such server 1>&2& exit /b 1)\r\n", root, "claude.cmd");
        var places = Places(root) with { ClaudeCommand = command };
        Directory.CreateDirectory(places.Home);
        var claude = AssistantApp.All(places).Single(a => a.IsHere);
        const string Plain = @"C:\Program Files\Matsne\Matsne.Cli.exe";
        Check.Equal(AssistantLink.None, claude.LinkTo(Plain));
        claude.Connect(Plain);
        Check.Equal($"mcp add --scope user matsne -- \"{Plain}\" mcp", File.ReadAllText(Path.Combine(root, "asked.txt")).Trim());
        Put("{\"mcpServers\":{\"matsne\":{\"type\":\"stdio\",\"command\":\"" + Plain.Replace("\\", @"\\") + "\",\"args\":[\"mcp\"]}}}", places.Home, ".claude.json");
        Check.Equal(AssistantLink.Connected, claude.LinkTo(Plain));
        try
        {
            claude.Disconnect();
            throw new CheckFailed("the refusal is not noticed");
        }
        catch (InvalidOperationException e) { Check.That(e.Message.Contains("No such server"), e.Message); }
    });

    // ------------------------------------------------------------------ in the panel

    /// <summary>An empty studio with an assistant that is allowed what is said.</summary>
    private static void WithAssistant(bool mayShow, Func<MainViewModel, Assistant, string, Task> test) => PanelTests.InPanel(StudioDefaults.Create(), async (main, folder) =>
    {
        main.Studio.Config.Assistants = new AssistantSettings { Allowed = true, MayShow = mayShow };
        await test(main, new Assistant(main), folder);
    });

    private sealed class Assistant(MainViewModel main)
    {
        public AssistantCommands Commands { get; } = new(main) { StartMenuFolders = [Path.Combine(Path.GetTempPath(), "no start menu")], OpenWindows = () => [] };

        public Task<AssistantAnswer> Try(string tool, string arguments = "{}") => Commands.RunAsync(new AssistantCall(tool, JsonNode.Parse(arguments)!.AsObject(), "claude-ai"));

        public async Task<string> Do(string tool, string arguments = "{}")
        {
            var answer = await Try(tool, arguments);
            Check.That(!answer.IsError, $"{tool} {arguments}: {answer.Text}");
            return answer.Text;
        }

        public async Task<string> Refuses(string tool, string arguments, string because)
        {
            var answer = await Try(tool, arguments);
            Check.That(answer.IsError && answer.Text.Contains(because, StringComparison.OrdinalIgnoreCase), $"{tool} {arguments}: expected “{because}”, got “{answer.Text}”");
            return answer.Text;
        }

        public async Task<JsonNode> Panel() => JsonNode.Parse(await Do("get_panel"))!;
    }

    /// <summary>The panel follows the picture a moment later.</summary>
    private static async Task Live(MainViewModel main, string name)
    {
        for (var i = 0; i < 40 && main.LiveName != name; i++) await Task.Delay(25);
        Check.Equal(name, main.LiveName);
    }

    private static IEnumerable<string> Names(MainViewModel main) => main.Tiles.OfType<PanelTileViewModel>().Select(t => t.Name);
    private static string Json(string path) => path.Replace("\\", @"\\");

    /// <summary>With short times instead of half a minute.</summary>
    private static async Task Quickly(double answer, double quiet, Func<Task> test)
    {
        var (before, quietBefore) = (AssistantCommands.AnswerWait, AssistantCommands.QuietAfterNo);
        (AssistantCommands.AnswerWait, AssistantCommands.QuietAfterNo) = (TimeSpan.FromSeconds(answer), TimeSpan.FromSeconds(quiet));
        try { await test(); }
        finally { (AssistantCommands.AnswerWait, AssistantCommands.QuietAfterNo) = (before, quietBefore); }
    }

    [Test]
    public static void TheUserIsAskedWhenAnAssistantComesForTheFirstTime() => PanelTests.InPanel(StudioDefaults.Create(), (main, folder) => Quickly(0.4, 0.4, async () =>
    {
        var assistant = new Assistant(main);
        var asked = new List<AssistantQuestionViewModel>();
        main.AssistantAsks += asked.Add;

        // No answer: the question stays, and the next try waits for the same one.
        await assistant.Refuses("get_panel", "{}", "click Allow");
        await assistant.Refuses("add_scene", """{"shows":"camera"}""", "click Allow");
        Check.That(asked is [{ IsAboutViewers: false, Title: "Claude wants to work in Matsne" }] && main.HasNoTiles, "it was asked twice, or a scene was added");

        // No: everything that waits hears it, and trying again at once does not bring the question back.
        var waiting = new[] { assistant.Try("get_panel"), assistant.Try("add_scene", """{"shows":"camera"}""") };
        await Task.Delay(50);
        asked[0].DenyCommand.Execute(null);
        Check.That((await Task.WhenAll(waiting)).All(a => a.IsError && a.Text.Contains("said no")), "a no is not told");
        await assistant.Refuses("get_panel", "{}", "said no");
        Check.Equal(1, asked.Count, "after a no it is asked again at once");
        Check.Equal(1, main.LogEntries.Count(l => l.Message.Contains("You did not let Claude work")), "a no is in the log once");
        Check.That(!main.Studio.Config.Assistants.Allowed, "a no is a yes");

        // Yes, in the window: what was asked for is done without asking again, now and after a restart.
        await Task.Delay(450);
        waiting = [assistant.Try("add_scene", """{"shows":"camera"}"""), assistant.Try("add_scene", """{"shows":"slides"}""")];
        await Task.Delay(50);
        Check.Equal(2, asked.Count);
        asked[1].AllowCommand.Execute(null);
        Check.That((await Task.WhenAll(waiting)).All(a => !a.IsError), "it was allowed and not done");
        Check.Sequence(["Camera", "PowerPoint slides"], Names(main));
        Check.That(new StudioConfigStore(folder).LoadOrCreate().Assistants is { Allowed: true, MayShow: false }, "after a restart");
        await assistant.Do("get_panel");
        Check.Equal(2, asked.Count, "it is asked although it was allowed");

        // Allowed on the page in Settings while the window asks: that settles it.
        main.Studio.Config.Assistants.Allowed = false;
        var call = assistant.Try("get_panel");
        await Task.Delay(50);
        new AssistantsViewModel(main, () => Places(folder), "none").Allowed = true;
        Check.That(!(await call).IsError && main.AssistantQuestion is null, "the question is still there");
    }));

    [Test]
    public static void TheUserIsAskedBeforeViewersSeeSomethingElse() => WithAssistant(mayShow: false, (main, assistant, folder) => Quickly(0.4, 0.2, async () =>
    {
        var picture = Path.Combine(folder, "One.png");
        WritePicture(picture);
        await assistant.Do("add_scene", $$"""{"shows":"picture","picture":"{{Json(picture)}}","name":"A"}""");
        var asked = new List<AssistantQuestionViewModel>();
        var answer = (bool?)null;
        var always = false;
        main.AssistantAsks += q =>
        {
            asked.Add(q);
            q.Always = always;
            // A moment later, like a person.
            if (answer is { } given) _ = Task.Delay(30).ContinueWith(_ => q.Answer(given), TaskScheduler.FromCurrentSynchronizationContext());
        };

        // A yes holds for this one time.
        answer = true;
        await assistant.Do("show_scene", """{"scene":"A"}""");
        await Live(main, "A");
        Check.Equal("It would show viewers “A”.", asked[^1].Text);
        await assistant.Do("show_on_screen", """{"what":"message","text":"Open task 3"}""");
        Check.That(asked.Count == 2 && asked[^1].Text.Contains("Open task 3") && main.Cards.IsMessageShown, "the message was not asked about, or is not shown");
        Check.That(!main.Studio.Config.Assistants.MayShow, "a single yes is kept for good");

        // What can't be done anyway is not asked about.
        await assistant.Refuses("show_scene", """{"scene":"Nothing"}""", "There are");
        await assistant.Refuses("show_on_screen", """{"what":"timer","minutes":0}""", "from 1 to 180");
        await assistant.Refuses("show_on_screen", """{"what":"link"}""", "as text");
        Check.Equal(2, asked.Count, "it is asked about something that can't be done");

        // No answer in time: the window goes, for a late yes would do nothing.
        answer = null;
        await assistant.Refuses("show_scene", """{"scene":"break"}""", "did not answer in time");
        Check.That(asked[^1].Answered.IsCanceled && main.AssistantQuestion is null && main.LiveName == "A", "the question stays without an effect");

        answer = false;
        await assistant.Refuses("remove_scene", """{"scene":"A"}""", "said no");
        await assistant.Refuses("show_scene", """{"scene":"break"}""", "said no");
        Check.That(asked.Count == 4 && main.LiveName == "A", "after a no something was done, or it was asked again at once");
        await Task.Delay(250);

        // Two wishes at once are asked one after the other.
        answer = true;
        await Task.WhenAll(assistant.Do("show_scene", """{"scene":"break","minutes":1}"""), assistant.Do("show_on_screen", """{"what":"timer","minutes":3}"""));
        Check.Sequence(["It would show viewers the break of 1 minute, with its countdown.", "It would put a timer of 3 minutes on the picture."], asked.Skip(4).Select(q => q.Text));

        // Do not ask me again.
        always = true;
        await assistant.Do("hide_from_screen", """{"what":"everything"}""");
        Check.Equal(true, new StudioConfigStore(folder).LoadOrCreate().Assistants.MayShow, "after a restart");
        await assistant.Do("show_scene", """{"scene":"A"}""");
        Check.Equal(7, asked.Count, "it is asked again");
    }));

    [Test]
    public static void AnAssistantFillsThePanel() => WithAssistant(mayShow: false, async (main, assistant, folder) =>
    {
        Check.Equal(0, (await assistant.Panel())["scenes"]!.AsArray().Count);
        var picture = Path.Combine(folder, "Schedule.png");
        WritePicture(picture);
        using var window = new TestWindow("Assistant window", Colors.Teal);
        assistant.Commands.OpenWindows = () => main.Studio.Windows.GetShareableWindows().Where(w => w.Handle == window.Handle).ToList();

        await assistant.Do("add_scene", """{"shows":"slides"}""");
        await assistant.Do("add_scene", $$"""{"shows":"picture","picture":"{{Json(picture)}}"}""");
        var list = JsonNode.Parse(await assistant.Do("list_windows"))!["windows"]!.AsArray();
        Check.Equal("Assistant window", (string?)list.Single()!["title"]);
        var id = (string)list[0]!["id"]!;
        await assistant.Do("add_scene", $$"""{"shows":"program","program":"{{id}}","name":"My\nwindow","hotkey":"ctrl + alt + 8"}""");
        await assistant.Do("add_scene", $$"""{"shows":"side_by_side","left":"{{id}}","right":"slides"}""");
        await assistant.Do("add_scene", """{"shows":"whiteboard"}""");
        await assistant.Do("add_scene", """{"shows":"break"}""");
        await assistant.Do("add_scene", """{"shows":"free_share"}""");
        await assistant.Do("add_scene", """{"shows":"clean_browser","name":"Web"}""");
        await assistant.Do("add_scene", """{"shows":"camera"}""");
        var split = main.Scenes.Single(s => s.Scene.Type == SceneType.Split);
        Check.Sequence(["PowerPoint slides", "Schedule", "My window", split.DisplayName, "Whiteboard", "Break", "Free share", "Web", "Camera"], Names(main));
        Check.That(split.DisplayName.EndsWith(" and Slides"), "the halves give the name: " + split.DisplayName);
        Check.Equal("Ctrl+Alt+D8", main.Scenes[2].Hotkey);
        Check.That(main.IsNothingLive, "viewers see something");

        var panel = await assistant.Panel();
        var scenes = panel["scenes"]!.AsArray();
        Check.Sequence(["slides", "picture", "program", "side_by_side", "whiteboard", "break", "free_share", "clean_browser", "camera"], scenes.Select(s => (string?)s!["shows"]));
        Check.That((bool)scenes[2]!["is_open"]! && ((string)scenes[2]!["program"]!).Contains("Assistant window"), "the window is not in it: " + scenes[2]);
        Check.Equal("Matsne asks the user each time", (string?)panel["changing_what_viewers_see"]);

        // What can't be there twice, does not go together, or is written wrongly.
        await assistant.Refuses("add_scene", """{"shows":"camera"}""", "already");
        await assistant.Refuses("add_scene", """{"shows":"whiteboard"}""", "already");
        await assistant.Refuses("add_scene", """{"shows":"program"}""", "“program” is missing");
        await assistant.Refuses("add_scene", """{"shows":"camera","program":"x"}""", "goes only with");
        await assistant.Refuses("add_scene", """{"shows":"hologram"}""", "hologram");
        await assistant.Refuses("add_scene", """{"show":"camera"}""", "“show” is unknown");
        await assistant.Refuses("add_scene", """{"shows":5}""", "is a text");
        await assistant.Refuses("add_scene", $$"""{"shows":"side_by_side","left":"{{id}}","right":"{{id}}"}""", "two different");
        await assistant.Refuses("add_scene", """{"shows":"program","program":"w999999999"}""", "not open any more");
        await assistant.Refuses("add_scene", $$"""{"shows":"program","program":"{{id}}","hotkey":"Ctrl+Alt+D8"}""", "already the hotkey of My window");
        await assistant.Refuses("add_scene", $$"""{"shows":"program","program":"{{id}}","hotkey":"F5"}""", "needs Ctrl");
        await assistant.Refuses("add_scene", $$"""{"shows":"program","program":"{{id}}","hotkey":"Ctrl+Hyper"}""", "Hyper");
        Check.Equal(9, Names(main).Count(), "a refused scene is on the panel");
        Check.That(main.LogEntries.Any(l => l.Message == "PowerPoint slides is on the panel. Start the slide show in PowerPoint, then click it. Asked by Claude."), "the log does not say who asked");
        main.Log("Mine.");
        Check.Equal("Mine.", main.LastLog!.Message, "the user's own doings are put down to the assistant");
    });

    [Test]
    public static void AnAssistantChangesArrangesAndRemovesScenes() => WithAssistant(mayShow: false, async (main, assistant, folder) =>
    {
        var picture = Path.Combine(folder, "One.png");
        WritePicture(picture);
        foreach (var name in new[] { "A", "B", "C" }) await assistant.Do("add_scene", $$"""{"shows":"picture","picture":"{{Json(picture)}}","name":"{{name}}"}""");
        await assistant.Do("add_scene", """{"shows":"break"}""");

        await assistant.Do("arrange_scenes", """{"scenes":["c","break"]}""");
        Check.Sequence(["C", "Break", "A", "B"], Names(main));
        Check.Sequence(["C", "Break", "A", "B"], new StudioConfigStore(folder).LoadOrCreate() is var saved ? saved.PanelKeys().Select(k => saved.FindScene(k)?.DisplayName ?? "Break") : [], "after a restart");
        await assistant.Refuses("arrange_scenes", """{"scenes":["A","A"]}""", "twice");
        await assistant.Refuses("arrange_scenes", """{"scenes":["A","Z"]}""", "“C”, “Break”, “A”, “B”");
        await assistant.Refuses("arrange_scenes", """{"scenes":"A"}""", "list");

        var a = main.Scenes.Single(s => s.DisplayName == "A").Scene;
        await assistant.Do("change_scene", $$"""{"scene":"{{a.Key}}","name":"Start","hotkey":"Ctrl+Shift+F7","camera":true}""");
        Check.That(a is { DisplayName: "Start", Hotkey: "Ctrl+Shift+F7", CameraOn: true }, $"{a.DisplayName} {a.Hotkey} {a.CameraOn}");
        await assistant.Do("change_scene", """{"scene":"Start","hotkey":"","camera":false}""");
        Check.That(a is { DisplayName: "Start", Hotkey: "", CameraOn: false }, "only what was given changes");
        await assistant.Refuses("change_scene", """{"scene":"Start"}""", "what should change");
        await assistant.Refuses("change_scene", """{"scene":"Start","name":"Other","program":"x"}""", "does not show a program");
        Check.Equal("Start", a.DisplayName, "half of it is changed");
        await assistant.Refuses("change_scene", """{"scene":"Break","name":"Pause"}""", "can't be changed");

        // All that an assistant takes off comes back with one Undo.
        await assistant.Do("remove_scene", """{"scene":"C"}""");
        await assistant.Do("remove_scene", """{"scene":"Break"}""");
        await assistant.Do("remove_scene", """{"scene":"Start"}""");
        await assistant.Do("add_scene", $$"""{"shows":"picture","picture":"{{Json(picture)}}","name":"C"}""");
        Check.Sequence(["B", "C"], Names(main));
        Check.Equal("3 tiles are off the panel.", main.RemovedText);
        main.UndoRemoveCommand.Execute(null);
        for (var i = 0; i < 40 && Names(main).Count() < 5; i++) await Task.Delay(50);
        Check.Sequence(["C 2", "Break", "Start", "B", "C"], Names(main), "a name that was taken meanwhile gets a number");
        Check.Equal(main.Scenes.Count(s => s.Hotkey.Length > 0), main.Scenes.Where(s => s.Hotkey.Length > 0).Select(s => s.Hotkey).Distinct().Count(), "two have the same hotkey");
    });

    [Test]
    public static void ViewersSeeSomethingElseOnlyWithPermission() => WithAssistant(mayShow: false, (main, assistant, folder) => Quickly(5, 0, async () =>
    {
        // Somebody who always says no.
        var asked = 0;
        main.AssistantAsks += q => { asked++; q.Answer(false); };
        var picture = Path.Combine(folder, "One.png");
        WritePicture(picture);
        foreach (var name in new[] { "A", "B" }) await assistant.Do("add_scene", $$"""{"shows":"picture","picture":"{{Json(picture)}}","name":"{{name}}"}""");
        await main.ShowSceneAsync(main.Scenes[0].Key);
        await Live(main, "A");
        foreach (var (tool, arguments) in new[]
                 {
                     ("show_scene", """{"scene":"B"}"""), ("show_scene", """{"scene":"break"}"""), ("show_on_screen", """{"what":"message","text":"Hi"}"""),
                     ("remove_scene", """{"scene":"A"}"""), ("change_scene", $$"""{"scene":"A","picture":"{{Json(picture)}}"}"""), ("change_scene", """{"scene":"A","camera":true}"""),
                 })
            await assistant.Refuses(tool, arguments, "said no");
        Check.Equal(6, asked, "not each of them was asked about");
        await assistant.Do("hide_from_screen", """{"what":"everything"}"""); // nothing is there: nothing to ask
        Check.That(main is { LiveName: "A", Cards.AnyShown: false } && main.Scenes is [{ CameraOn: false }, _], "viewers see something else");
        await assistant.Do("change_scene", """{"scene":"A","name":"Aa"}"""); // its name is nothing viewers see
        await assistant.Do("remove_scene", """{"scene":"B"}""");

        main.Studio.Config.Assistants.MayShow = true;
        Check.That((await assistant.Do("show_scene", """{"scene":"whiteboard"}""")).Contains("nobody is watching"), "it does not say that the audience view is closed");
        await Live(main, "Whiteboard");
        await assistant.Do("show_scene", """{"scene":"Break","minutes":7}""");
        Check.That(main.Tools.IsBreak && main.Tools.BreakTime is "07:00" or "06:59", main.Tools.BreakTime);
        await assistant.Do("show_scene", """{"scene":"aa"}""");
        await Live(main, "Aa");
        await assistant.Refuses("show_scene", """{"scene":"Aa","minutes":7}""", "only with break");
        await assistant.Refuses("show_scene", """{"scene":"free share"}""", "picks the window");
        await assistant.Refuses("show_scene", """{"scene":"Nothing"}""", "There are: “Aa”");

        await assistant.Do("show_on_screen", """{"what":"timer","minutes":3}""");
        Check.That(main.Cards.TimerTime is "03:00" or "02:59", main.Cards.TimerTime);
        await assistant.Do("show_on_screen", """{"what":"timer","minutes":"12"}""");
        Check.That(main.Cards.TimerTime is "12:00" or "11:59", "a new time: " + main.Cards.TimerTime);
        await assistant.Do("show_on_screen", """{"what":"message","text":"Open task 3"}""");
        await assistant.Do("show_on_screen", """{"what":"message","text":"Open task 3"}""");
        await assistant.Do("show_on_screen", """{"what":"link","text":"example.com/a"}""");
        Check.That(main.Cards is { IsTimerOn: true, IsMessageShown: true, IsLinkShown: true, Message: "Open task 3" }, "something is not shown");
        await assistant.Do("hide_from_screen", """{"what":"message"}""");
        Check.That(main.Cards is { IsTimerOn: true, IsMessageShown: false, IsLinkShown: true }, "more than the message is gone");
        await assistant.Do("hide_from_screen", """{"what":"everything"}""");
        Check.That(!main.Cards.AnyShown, "something is still there");
        await assistant.Refuses("show_on_screen", """{"what":"timer","minutes":0}""", "from 1 to 180");
        await assistant.Refuses("show_on_screen", """{"what":"message"}""", "as text");

        await assistant.Do("remove_scene", """{"scene":"Aa"}""");
        await Live(main, "Nothing is live");
        Check.That(main.IsNothingLive, "what is off the panel is still on air");
    }));

    [Test]
    public static void ProgramsAreFoundByTheirNameInTheStartMenu() => WithAssistant(mayShow: false, async (main, assistant, folder) =>
    {
        var menu = Path.Combine(folder, "Start");
        Directory.CreateDirectory(Path.Combine(menu, "Tools"));
        var system = Environment.SystemDirectory;
        void Link(string name, string target, string arguments = "") => TeachingStudio.Setup.ShellLink.Create(Path.Combine(menu, name + ".lnk"), target, system, arguments);
        Link("Character Map", Path.Combine(system, "charmap.exe"));
        Link(@"Tools\Character Map Pro", Path.Combine(system, "charmap.exe"), "/pro");
        Link(@"Tools\Old Map", Path.Combine(system, "winver.exe"));
        Link(@"Tools\Uninstall Map", Path.Combine(system, "winver.exe"));
        Link("Map page", Path.Combine(system, "drivers", "etc", "hosts"));
        assistant.Commands.StartMenuFolders = [menu];

        Check.Sequence(["Character Map", "Character Map Pro", "Old Map"], JsonNode.Parse(await assistant.Do("find_programs", """{"name":"map"}"""))!["programs"]!.AsArray().Select(n => (string?)n));
        await assistant.Do("add_scene", """{"shows":"program","program":"character map"}""");
        await assistant.Do("add_scene", """{"shows":"program","program":"old"}""");
        Check.Sequence(["Character Map", "Old Map"], Names(main));
        await assistant.Refuses("add_scene", """{"shows":"program","program":"map"}""", "Character Map, Character Map Pro, Old Map");
        Link(@"Tools\Twin", Path.Combine(system, "winver.exe"));
        Link("Twin", Path.Combine(system, "charmap.exe"));
        Check.Sequence(["Twin"], JsonNode.Parse(await assistant.Do("find_programs", """{"name":"twin"}"""))!["programs"]!.AsArray().Select(n => (string?)n));
        Check.That((await assistant.Refuses("add_scene", """{"shows":"program","program":"Twin"}""", "winver.exe")).Contains("charmap.exe"), "it does not tell the two apart");
        await assistant.Refuses("add_scene", """{"shows":"program","program":"Photoshop"}""", "find_programs");
        Check.Sequence(["Notepad"], JsonNode.Parse(await assistant.Do("find_programs", """{"name":"notepad"}"""))!["programs"]!.AsArray().Select(n => (string?)n), "it has no shortcut in Windows 11");

        // By a path only programs of this computer, without anything behind it; those that anybody could have put there wait for a click.
        await assistant.Do("change_scene", $$"""{"scene":"Old Map","program":"{{Json(Path.Combine(system, "notepad.exe"))}}"}""");
        SourceDefinition SourceOf(string name) => main.Studio.Config.FindSource(main.Studio.PartsOf(main.Scenes.Single(s => s.DisplayName == name).Scene)[0])!;
        Check.That(SourceOf("Old Map").Program is { NeedsClick: false, ExeName: var exe } && exe.Equals("notepad.exe", StringComparison.OrdinalIgnoreCase), "a program of Windows is not trusted");
        var own = Path.Combine(folder, "own.exe");
        File.Copy(Path.Combine(system, "winver.exe"), own);
        Check.That((await assistant.Do("add_scene", $$"""{"shows":"program","program":"{{Json(own)}}","name":"Own"}""")).Contains("only when the user clicks"), "it does not say that a click is needed");
        Check.That(SourceOf("Own").Program!.NeedsClick && new StudioConfigStore(folder).LoadOrCreate().Sources.Any(s => s.Program?.NeedsClick == true), "anything can be started");
        await assistant.Refuses("add_scene", """{"shows":"program","program":"\\\\server\\share\\x.exe"}""", "network");
        await assistant.Refuses("add_scene", """{"shows":"program","program":"//server/share/x.exe"}""", "network");
        await assistant.Refuses("add_scene", """{"shows":"picture","picture":"\\\\server\\share\\x.png"}""", "network");
        await assistant.Refuses("add_scene", """{"shows":"program","program":"\\\\?\\UNC\\server\\x.exe"}""", "network");
        await assistant.Refuses("add_scene", $$"""{"shows":"program","program":"\"{{Json(own)}}\" /x"}""", "without anything behind");
        await assistant.Refuses("add_scene", """{"shows":"program","program":"Tools\\x.exe"}""", "whole path");
        await assistant.Refuses("add_scene", $$"""{"shows":"program","program":"{{Json(Path.Combine(menu, "Character Map.lnk"))}}"}""", ".exe");
        await assistant.Refuses("add_scene", $$"""{"shows":"picture","picture":"{{Json(own)}}"}""", "picture");
        await assistant.Refuses("add_scene", $$"""{"shows":"picture","picture":"{{Json(own + "x")}}"}""", "no file");
    });

    [Test]
    public static void AProgramNobodyInstalledIsStartedFirstByTheUser() => WithAssistant(mayShow: true, async (main, assistant, _) =>
    {
        using var program = new TestProgram(main, "Given by a path|#00FF00|frame");
        await assistant.Do("add_scene", $$"""{"shows":"program","program":"{{Json(program.File)}}","name":"Own"}""");
        await main.SyncAsync();
        await assistant.Refuses("show_scene", """{"scene":"Own"}""", "only when the user clicks Own");
        Check.Equal(0, program.Starts, "an assistant started it");
        main.SwitchSceneCommand.Execute(main.Scenes[0].Key);
        for (var i = 0; i < 200 && main.LiveName != "Own"; i++) await Task.Delay(100);
        Check.Equal("Own", main.LiveName, "the user's click");
        Check.That(main.Studio.Config.Sources.All(s => s.Program?.NeedsClick != true), "the user's click is forgotten");
    });

    [Test]
    public static void AnAssistantPreparesSessions() => WithAssistant(mayShow: false, async (main, assistant, folder) =>
    {
        await assistant.Do("add_scene", """{"shows":"camera","name":"Me"}""");
        await assistant.Do("save_session", """{"name":"Joins","parts":[{"title":"Hello","minutes":5,"scene":"me","notes":"Slowly\nand loud"},{"title":"Coffee","minutes":10,"scene":"break"},{"title":"Questions","minutes":15}]}""");
        var plan = main.Studio.Config.Lessons.Single();
        Check.Sequence([$"Hello 5 {main.Scenes[0].Key}", $"Coffee 10 {LessonPlan.Break}", "Questions 15 "], plan.Parts.Select(p => $"{p.Title} {p.Minutes} {p.Show}"));
        Check.That(main.Lesson.Selected == plan && !main.Lesson.IsRunning, "it is not the chosen one, or it runs already");
        var told = JsonNode.Parse(await assistant.Do("get_sessions"))!["sessions"]![0]!;
        Check.Equal("Me", (string?)told["parts"]![0]!["scene"]);
        Check.Equal("Slowly\nand loud", (string?)told["parts"]![0]!["notes"]);
        Check.Equal(30, (int)told["minutes"]!);

        await assistant.Refuses("save_session", """{"name":"joins","parts":[{"title":"X","minutes":5}]}""", "already");
        await assistant.Refuses("save_session", """{"name":"Two","parts":[{"title":"X"}]}""", "minutes");
        await assistant.Refuses("save_session", """{"name":"Two","parts":[{"title":"X","minutes":5,"scene":"Nowhere"}]}""", "Nowhere");
        await assistant.Refuses("save_session", """{"name":"Two","parts":[{"title":"X","minutes":5,"show":"Me"}]}""", "“show” is unknown");
        await assistant.Refuses("save_session", """{"name":"Two","parts":[]}""", "at least one");
        await assistant.Do("save_session", """{"name":"joins","replace":true,"parts":[{"title":"X","minutes":5}]}""");
        Check.That(main.Studio.Config.Lessons is [{ Name: "joins", Parts.Count: 1 } replaced] && replaced.Id == plan.Id, "it is not replaced");
        Check.Equal("joins", new StudioConfigStore(folder).LoadOrCreate().Lessons.Single().Name, "after a restart");

        await assistant.Do("save_session", """{"name":"Me","parts":[{"title":"X","minutes":5,"scene":"Me"}]}""");
        Check.That((await assistant.Do("remove_scene", """{"scene":"Me"}""")).Contains("Parts of the session “Me” have no picture without it."), "it does not say that the scene was planned");
        main.Studio.Config.CurrentLesson = plan.Id;
        main.Lesson.Reload();

        await main.Lesson.StartAsync();
        await assistant.Do("save_session", """{"name":"Later","parts":[{"title":"Y","minutes":5}]}""");
        Check.That(main.Lesson.IsRunning && main.Lesson.Run!.Plan!.Name == "joins" && main.Lesson.Parts.Single().Title == "X", "the running session is another one now");
        main.Lesson.End();
    });

    [Test]
    public static void AssistantsAreCalledByTheirNames()
    {
        foreach (var (client, name) in new[]
                 {
                     ("claude-ai", "Claude"), ("claude-code", "Claude Code"), ("local-agent-mode-matsne", "Claude"), ("cursor-vscode", "Cursor"), ("codex-mcp-client", "Codex"),
                     ("Visual Studio Code", "Visual Studio Code"), ("", "An AI assistant"), ("My\nAgent\u202E", "My Agent"), (new string('x', 200), new string('x', 40)),
                 })
            Check.Equal(name, AssistantCommands.NameOf(client));
    }

    [Test]
    public static void TheSettingsPageConnectsAndAllows() => PanelTests.InPanel(StudioDefaults.Create(), async (main, folder) =>
    {
        var places = Places(folder);
        var exe = Put("", folder, "Matsne.Cli.exe");
        Put("{ broken", places.Roaming, "Claude", "claude_desktop_config.json");
        Directory.CreateDirectory(Path.Combine(places.Home, ".cursor"));
        string? copied = null;
        var page = new AssistantsViewModel(main, () => places, exe) { CopyText = t => copied = t };
        await page.RefreshAsync();
        Check.Sequence(["Claude Connect", "Cursor Connect"], page.Rows.Select(r => $"{r.Name} {r.ButtonText}"));
        Check.That(page.Rows[0].HasProblem && !page.Rows[1].HasProblem, "it does not say that the settings can't be read");
        Check.That(!page.Allowed && !page.MayShow, "assistants are allowed from the start");
        page.Rows[1].Command.Execute(null);
        for (var i = 0; i < 100 && !page.Rows[1].IsConnected; i++) await Task.Delay(30);
        Check.Equal("Connected. Restart Cursor.", page.Rows[1].Status);
        Check.That(page.Allowed && !page.MayShow, "connecting allows too little or too much");
        await Task.Delay(50);
        page.Rows[1].Command.Execute(null);
        for (var i = 0; i < 100 && page.Rows[1].IsConnected; i++) await Task.Delay(30);
        Check.Equal("Not connected.", page.Rows[1].Status);
        page.MayShow = true;
        Check.Equal(true, new StudioConfigStore(folder).LoadOrCreate().Assistants.MayShow, "after a restart");
        page.CopyCommand.Execute(null);
        Check.Equal(exe, (string?)JsonNode.Parse(copied!)!["mcpServers"]!["matsne"]!["command"]);
        Check.That(new AssistantsViewModel(main, () => places, Path.Combine(folder, "none.exe")).Problem is not null, "a missing file is not noticed");
    });

    private static void WritePicture(string file)
    {
        var picture = new System.Windows.Media.Imaging.WriteableBitmap(64, 36, 96, 96, PixelFormats.Bgr32, null);
        using var stream = File.Create(file);
        new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(picture) } }.Save(stream);
    }
}
