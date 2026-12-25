using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TeachingStudio.Core.Assistants;

public enum AssistantLink
{
    /// <summary>The program knows nothing of Matsne.</summary>
    None,
    /// <summary>It would start a Matsne from another folder.</summary>
    OtherCopy,
    Connected,
}

/// <summary>Where the AI programs of this Windows account keep their settings (tests have places of their own).</summary>
public sealed record AssistantPlaces(string Home, string Roaming, string Local, string? CodexHome = null, string? ClaudeCodeHome = null, string? ClaudeCommand = null)
{
    public static AssistantPlaces OfThisUser() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Folder("CODEX_HOME"), Folder("CLAUDE_CONFIG_DIR"), FindClaudeCommand());

    private static string? Folder(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } folder && Directory.Exists(folder) ? folder : null;

    private static string? FindClaudeCommand()
    {
        var folders = new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"))
            .Where(Path.IsPathFullyQualified);
        return folders.SelectMany(f => new[] { Path.Combine(f, "claude.exe"), Path.Combine(f, "claude.cmd") }).FirstOrDefault(File.Exists);
    }
}

/// <summary>An AI program that can use Matsne once it is told how to start it.</summary>
public abstract partial class AssistantApp
{
    /// <summary>What Matsne is called in the settings of the others.</summary>
    protected const string Entry = "matsne";
    /// <summary>What it was called there until version 2.11.</summary>
    protected const string OldEntry = "showbright";
    private const string BackupEnd = ".before-matsne";

    public abstract string Name { get; }
    /// <summary>What the user does so that the program notices.</summary>
    public abstract string AfterConnecting { get; }
    /// <summary>It is on this computer.</summary>
    public abstract bool IsHere { get; }
    public abstract AssistantLink LinkTo(string exe);
    /// <summary>Says in words why it can't be done.</summary>
    public abstract void Connect(string exe);
    public abstract void Disconnect();
    /// <summary>It starts this program, also when it knows a second place for it.</summary>
    protected virtual bool Starts(string exe) => LinkTo(exe) == AssistantLink.Connected;

    /// <summary>Those that Matsne can connect by itself.</summary>
    public static IReadOnlyList<AssistantApp> All(AssistantPlaces places) =>
    [
        new JsonApp("Claude", "Close Claude completely, also beside the clock, and open it again.", "mcpServers", null, ClaudeFolders(places), "claude_desktop_config.json"),
        new ClaudeCode(places),
        new JsonApp("Cursor", "Restart Cursor.", "mcpServers", "stdio", [Path.Combine(places.Home, ".cursor")], "mcp.json"),
        new JsonApp("Visual Studio Code", "Restart Visual Studio Code and use its chat as an agent.", "servers", "stdio", [Path.Combine(places.Roaming, "Code", "User")], "mcp.json"),
        new Codex(places.CodexHome ?? Path.Combine(places.Home, ".codex")),
    ];

    /// <summary>For any other program: what most of them take in their settings.</summary>
    public static string Snippet(string exe) => new JsonObject { ["mcpServers"] = new JsonObject { [Entry] = EntryFor(exe, null) } }.ToJsonString(Written);

    /// <summary>Matsne is removed: the others don't look for it any more. What can't be changed stays.</summary>
    public static void DisconnectAll(AssistantPlaces places, string exe)
    {
        foreach (var app in All(places))
        {
            try
            {
                if (app.IsHere && app.LinkTo(exe) == AssistantLink.Connected) app.Disconnect();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // The entry is left behind; the program then says that it can't start Matsne.
            }
        }
    }

    /// <summary>
    /// ShowBright became Matsne: the programs that started the one at <paramref name="oldExe"/> start Matsne from now
    /// on, with what the user has set beside it. Those that never knew it are left alone.
    /// </summary>
    /// <returns>The names of the programs that were changed.</returns>
    public static IReadOnlyList<string> TakeOver(AssistantPlaces places, string oldExe, string exe)
    {
        var changed = new List<string>();
        foreach (var app in All(places))
        {
            try
            {
                if (!app.IsHere || !app.Starts(oldExe)) continue;
                app.Connect(exe);
                changed.Add(app.Name);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // It has to be connected again by hand: Settings, AI assistants shows that it is not.
            }
        }
        return changed;
    }

    /// <summary>Installed from the Microsoft Store way, Claude has a folder of its own; from the older installer, the usual one.</summary>
    private static List<string> ClaudeFolders(AssistantPlaces places) =>
    [
        .. Below(Path.Combine(places.Local, "Claude-Data"), "claude_*"),
        .. Below(Path.Combine(places.Local, "Packages"), "Claude_*").Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude")),
        Path.Combine(places.Roaming, "Claude"),
    ];

    private static IEnumerable<string> Below(string folder, string pattern)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder, pattern) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static readonly JsonSerializerOptions Written = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject EntryFor(string exe, string? type)
    {
        var entry = new JsonObject();
        if (type is not null) entry["type"] = type;
        entry["command"] = exe;
        entry["args"] = new JsonArray("mcp");
        return entry;
    }

    private static AssistantLink Compare(string? command, string exe) =>
        command is null ? AssistantLink.None : command.Equals(exe, StringComparison.OrdinalIgnoreCase) ? AssistantLink.Connected : AssistantLink.OtherCopy;

    private static string? CommandIn(JsonObject settings, string servers) =>
        settings[servers] is JsonObject list && (list[Entry] ?? list[OldEntry]) is JsonObject entry && entry["command"] is JsonValue value && value.TryGetValue<string>(out var command) ? command : null;

    /// <summary>Reads a settings file of another program. An empty or missing one is empty settings.</summary>
    private static JsonObject Read(string file, string name)
    {
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        if (text.Trim().Length == 0) return [];
        try
        {
            var settings = JsonNode.Parse(text) as JsonObject ?? throw new JsonException();
            _ = settings.Count; // a name that is there twice is noticed only now
            foreach (var (_, value) in settings) _ = (value as JsonObject)?.Count;
            return settings;
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            throw new InvalidOperationException($"The settings of {name} have comments or a mistake in them, so Matsne leaves them alone. Copy the text below and add it yourself: {file}", e);
        }
    }

    /// <summary>Writes the file as a whole or not at all; the one before stays beside it.</summary>
    private static void Write(string file, string text)
    {
        // Some keep their settings elsewhere and only a link here.
        if (File.Exists(file) && File.ResolveLinkTarget(file, returnFinalTarget: true) is { } real) file = real.FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (File.Exists(file)) File.Copy(file, file + BackupEnd, overwrite: true);
        var temp = file + ".matsne-new";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>A program that keeps its list of servers in a JSON file.</summary>
    private sealed class JsonApp(string name, string afterConnecting, string servers, string? type, IReadOnlyList<string> folders, string fileName) : AssistantApp
    {
        public override string Name => name;
        public override string AfterConnecting => afterConnecting;
        public override bool IsHere => folders.Any(Directory.Exists);

        /// <summary>Every file that is there: which of two versions is used is not known. Without one, a new file in the first folder.</summary>
        private List<string> Files()
        {
            var there = folders.Select(f => Path.Combine(f, fileName)).Where(File.Exists).ToList();
            if (there.Count == 0 && folders.FirstOrDefault(Directory.Exists) is { } folder) there.Add(Path.Combine(folder, fileName));
            return there;
        }

        public override AssistantLink LinkTo(string exe)
        {
            var links = Files().Select(f => Compare(CommandIn(Read(f, name), servers), exe)).ToList();
            return links.Count == 0 ? AssistantLink.None : links.Min();
        }

        protected override bool Starts(string exe) => Files().Any(f => Compare(CommandIn(Read(f, name), servers), exe) == AssistantLink.Connected);

        public override void Connect(string exe)
        {
            var files = Files().Select(f => (File: f, Settings: Read(f, name))).ToList(); // all of them first: nothing is half done
            if (files.Count == 0) throw new InvalidOperationException($"{name} was not found on this computer.");
            foreach (var (file, settings) in files)
            {
                if (settings[servers] is not (null or JsonObject)) throw new InvalidOperationException($"Matsne does not understand the settings of {name}: {file}");
                var list = settings[servers] as JsonObject;
                if (list is null) settings[servers] = list = [];
                // What the user has set beside it stays, also beside the entry with the old name.
                var old = list[OldEntry];
                list.Remove(OldEntry);
                if (list[Entry] is null && old is JsonObject) list[Entry] = old;
                if (list[Entry] is not JsonObject entry) list[Entry] = EntryFor(exe, type);
                else (entry["command"], entry["args"]) = (exe, new JsonArray("mcp"));
                Write(file, settings.ToJsonString(Written));
            }
        }

        public override void Disconnect()
        {
            foreach (var file in Files().Where(File.Exists))
            {
                var settings = Read(file, name);
                if (settings[servers] is not JsonObject list || !(list.Remove(Entry) | list.Remove(OldEntry))) continue;
                if (list.Count == 0 && type is null) settings.Remove(servers);
                Write(file, settings.ToJsonString(Written));
            }
        }
    }

    /// <summary>
    /// Claude Code writes its file all the time while it runs, so only its own command changes it; reading is safe.
    /// </summary>
    private sealed class ClaudeCode(AssistantPlaces places) : AssistantApp
    {
        public override string Name => "Claude Code";
        public override string AfterConnecting => "A new session of Claude Code has it.";
        public override bool IsHere => places.ClaudeCommand is not null;

        private JsonObject Settings() => Read(Path.Combine(places.ClaudeCodeHome ?? places.Home, ".claude.json"), Name);

        public override AssistantLink LinkTo(string exe) => Compare(CommandIn(Settings(), "mcpServers"), exe);

        public override void Connect(string exe)
        {
            // It does not replace an entry that is there.
            if (LinkTo(exe) != AssistantLink.None) Disconnect();
            Run("mcp", "add", "--scope", "user", Entry, "--", exe, "mcp");
        }

        public override void Disconnect()
        {
            var list = Settings()["mcpServers"] as JsonObject;
            foreach (var entry in new[] { Entry, OldEntry })
                if (list?[entry] is not null) Run("mcp", "remove", "--scope", "user", entry);
        }

        private void Run(params string[] arguments)
        {
            var command = places.ClaudeCommand ?? throw new InvalidOperationException("Claude Code was not found on this computer.");
            // A .cmd file is read by the command prompt, which has its own idea of these signs.
            if (command.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) && arguments.Any(a => a.IndexOfAny(['%', '&', '|', '<', '>', '^', '!', '"']) >= 0))
                throw new InvalidOperationException("The folder of Matsne has a sign in its name that Claude Code's command can't take. Copy the text below instead.");
            var start = new ProcessStartInfo(command)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                WorkingDirectory = places.Home, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            try
            {
                using var process = Process.Start(start)!;
                process.StandardInput.Close();
                var (output, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
                if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
                {
                    process.Kill(entireProcessTree: true);
                    throw new InvalidOperationException("Claude Code did not answer. Try again.");
                }
                if (process.ExitCode == 0) return;
                var said = (errors.Result.Trim() is { Length: > 0 } e ? e : output.Result.Trim()).ReplaceLineEndings(" ");
                throw new InvalidOperationException($"Claude Code refused: {(said.Length > 200 ? said[..200] : said)}");
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                throw new InvalidOperationException($"Claude Code can't be started: {e.Message}", e);
            }
        }
    }

    /// <summary>Codex keeps its settings in a TOML file. Only the lines about Matsne are touched.</summary>
    private sealed partial class Codex(string folder) : AssistantApp
    {
        private string FilePath => Path.Combine(folder, "config.toml");
        public override string Name => "Codex";
        public override string AfterConnecting => "A new session of Codex has it.";
        public override bool IsHere => Directory.Exists(folder);

        public override AssistantLink LinkTo(string exe)
        {
            var (_, own) = Split();
            if (own.Count == 0) return AssistantLink.None;
            var command = own.Select(l => Command().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value.Trim();
            return Compare(command is null ? "" : Unquoted(command), exe);
        }

        public override void Connect(string exe)
        {
            var (others, own) = Split();
            if (others.Any(l => OtherWay().IsMatch(l)))
                throw new InvalidOperationException($"The settings of Codex are written in a way Matsne does not know, so it leaves them alone: {FilePath}");
            // What the user has set beside it stays, such as which tools need no question.
            var kept = own.Where(l => !Command().IsMatch(l) && !Arguments().IsMatch(l) && !MainHeader().IsMatch(l))
                .Select(l => OwnHeader().IsMatch(l) ? l.Replace(OldEntry, Entry) : l).ToList();
            while (others.Count > 0 && others[^1].Trim().Length == 0) others.RemoveAt(others.Count - 1);
            if (others.Count > 0) others.Add("");
            WriteLines([.. others, $"[mcp_servers.{Entry}]", $"command = {Quoted(exe)}", "args = [\"mcp\"]", .. kept]);
        }

        public override void Disconnect()
        {
            var (others, own) = Split();
            if (own.Count > 0) WriteLines(others);
        }

        /// <summary>The lines about Matsne, with its tables below, and all the others.</summary>
        private (List<string> Others, List<string> Own) Split()
        {
            List<string> others = [], own = [];
            if (!File.Exists(FilePath)) return (others, own);
            var isOwn = false;
            foreach (var line in File.ReadAllLines(FilePath))
            {
                if (AnyHeader().IsMatch(line)) isOwn = OwnHeader().IsMatch(line);
                (isOwn ? own : others).Add(line);
            }
            return (others, own);
        }

        private void WriteLines(List<string> lines)
        {
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            var end = File.Exists(FilePath) && !File.ReadAllText(FilePath).Contains("\r\n") ? "\n" : "\r\n";
            Write(FilePath, string.Join(end, lines) + end);
        }

        private static string Quoted(string text) => text.Contains('\'') ? "\"" + text.Replace("\\", @"\\") + "\"" : $"'{text}'";
        private static string Unquoted(string text) => text.StartsWith('"') ? text.Trim('"').Replace(@"\\", "\\") : text.Trim('\'');

        [GeneratedRegex(@"^\s*\[{1,2}\s*[A-Za-z0-9_""']")] private static partial Regex AnyHeader();
        [GeneratedRegex(@"^\s*\[\s*mcp_servers\s*\.\s*[""']?(matsne|showbright)[""']?\s*[\].]")] private static partial Regex OwnHeader();
        [GeneratedRegex(@"^\s*\[\s*mcp_servers\s*\.\s*[""']?(matsne|showbright)[""']?\s*\]")] private static partial Regex MainHeader();
        [GeneratedRegex(@"^\s*command\s*=\s*('[^']*'|""[^""]*"")")] private static partial Regex Command();
        [GeneratedRegex(@"^\s*args\s*=\s*\[[^\]]*\]")] private static partial Regex Arguments();
        [GeneratedRegex(@"^\s*(mcp_servers\s*[=.]|[""']?(matsne|showbright)[""']?\s*[=.])")] private static partial Regex OtherWay();
    }
}
