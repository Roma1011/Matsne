using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeachingStudio.Core.Studio;

/// <summary>
/// The activity log as files, one per day, in the settings folder: what happened can still be read after a crash or the
/// next morning. It stays on this computer. Old files are removed after two weeks. An error that comes again and again,
/// with every picture drawn for example, is written once a minute with how often it came, so that it can't fill the disk.
/// </summary>
public sealed class StudioLog
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(14);
    private static readonly TimeSpan OncePer = TimeSpan.FromMinutes(1);
    private const long MostBytes = 20 << 20;
    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime Written, int LeftOut)> _repeated = [];

    public StudioLog(string settingsFolder)
    {
        Folder = Path.Combine(settingsFolder, "logs");
        RemoveOld(DateTime.Now);
    }

    public string Folder { get; }

    public string FileOf(DateTime day) => Path.Combine(Folder, $"{day:yyyy-MM-dd}.log");

    /// <summary>Never throws: a log that cannot be written must not end a lesson.</summary>
    public void Write(string level, string message, DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        try
        {
            lock (_lock)
            {
                if (level is "Error" or "Warning" && IsRepeated(level + message, now, ref message)) return;
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(FileOf(now));
                if (file is { Exists: true, Length: > MostBytes }) return;
                File.AppendAllText(file.FullName, $"{now:HH:mm:ss.fff} {level,-7} {message.ReplaceLineEndings(" | ")}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The same was written less than a minute ago. After that it is written again, with how often it came meanwhile.</summary>
    private bool IsRepeated(string what, DateTime now, ref string message)
    {
        if (_repeated.TryGetValue(what, out var before))
        {
            if (now - before.Written < OncePer)
            {
                _repeated[what] = (before.Written, before.LeftOut + 1);
                return true;
            }
            if (before.LeftOut > 0) message += $" (the same {before.LeftOut} more times since {before.Written:HH:mm:ss})";
        }
        foreach (var old in _repeated.Where(r => now - r.Value.Written >= OncePer && r.Key != what).Select(r => r.Key).ToList()) _repeated.Remove(old);
        _repeated[what] = (now, 0);
        return false;
    }

    public void Write(Exception error, string where) => Write("Error", $"{where}: {error}");

    private void RemoveOld(DateTime now)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.EnumerateFiles(Folder, "????-??-??.log"))
                if (now - File.GetLastWriteTime(file) > Keep) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Packs what is needed to find a problem into one ZIP file: the logs, the settings and a page about this computer.
    /// The viewers' names, the lessons with their notes, and the saved OBS password are never in it. The file is only made
    /// here; sending it is up to the user.
    /// </summary>
    public void SaveReport(string zipPath, StudioConfigStore store, string about)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("about.txt").Open(), Encoding.UTF8))
        {
            writer.WriteLine(about);
            writer.WriteLine($"Windows: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
            writer.WriteLine($".NET: {RuntimeInformation.FrameworkDescription}");
            writer.WriteLine($"Processors: {Environment.ProcessorCount}, memory: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0:0.#} GB");
            foreach (var m in Windowing.DisplayMonitors.GetAll())
                writer.WriteLine($"Screen: {m.Bounds.Width}x{m.Bounds.Height}, {m.Dpi * 100 / 96}%{(m.IsPrimary ? ", main" : "")}");
        }
        if (File.Exists(store.ConfigPath))
        {
            using var writer = new StreamWriter(zip.CreateEntry("studio.json").Open(), Encoding.UTF8);
            writer.Write(WithoutPrivate(File.ReadAllText(store.ConfigPath)));
        }
        if (!Directory.Exists(Folder)) return;
        lock (_lock)
            foreach (var file in Directory.EnumerateFiles(Folder, "*.log"))
                zip.CreateEntryFromFile(file, "logs/" + Path.GetFileName(file));
    }

    /// <summary>The settings without what is nobody else's business. A file that cannot be read says nothing at all.</summary>
    private static string WithoutPrivate(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject settings) return "";
            foreach (var name in new[] { nameof(StudioConfig.Lessons), nameof(StudioConfig.Cards) })
                if (settings.Remove(name)) settings[name] = "(left out)";
            (settings[nameof(StudioConfig.Recording)] as JsonObject)?.Remove(nameof(RecordingSettings.Unfinished)); // named after a lesson
            // The titles of windows can be the names of documents and chats.
            foreach (var source in settings[nameof(StudioConfig.Sources)] as JsonArray ?? []) (source as JsonObject)?.Remove(nameof(SourceDefinition.LastTitle));
            return settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException e)
        {
            return $"The settings file cannot be read: {e.Message}";
        }
    }
}
