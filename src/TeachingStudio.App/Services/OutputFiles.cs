using System.IO;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.Services;

/// <summary>
/// New files for what a lesson leaves behind (recordings, pictures, summaries), in the folder chosen in Settings. When
/// Windows does not let Teaching Studio write there, they go to <see cref="RecordingSettings.FallbackFolder"/> and the
/// log says why.
/// </summary>
public static class OutputFiles
{
    /// <summary>A path for a new file; an existing file is never overwritten.</summary>
    /// <param name="folder">Where it should go; made when it is missing.</param>
    /// <param name="name">Its name without the extension.</param>
    /// <param name="extension">Its extension, with the dot.</param>
    /// <param name="log">Told when another folder had to be used.</param>
    public static string New(string folder, string name, string extension, Action<string, LogLevel> log)
    {
        name = SafeName(name);
        if (TryWritable(folder, name, extension, out var path, out var problem)) return path;
        var fallback = RecordingSettings.FallbackFolder;
        var why = IsBlockedByWindows(problem)
            ? $"Windows Security does not let Teaching Studio write to {folder} (Controlled folder access protects Videos, Documents, Pictures and the Desktop). " +
              "To save there: Windows Security → Virus & threat protection → Ransomware protection → Allow an app through Controlled folder access → add TeachingStudio.exe."
            : $"{folder} can't be used: {problem!.Message}";
        if (!string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), Path.GetFullPath(fallback).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) &&
            TryWritable(fallback, name, extension, out path, out _))
        {
            log($"{why} This file is saved in {fallback}.", LogLevel.Warning);
            return path;
        }
        throw new InvalidOperationException(why + " Choose another folder in Settings, Recording.");
    }

    /// <summary>Teaching Studio can make files in the folder (checked with an empty one that is removed again).</summary>
    public static bool CanWrite(string folder) => TryWritable(folder, "Teaching Studio check", ".tmp", out _, out _);

    /// <summary>A lesson's name as a file name.</summary>
    public static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var safe = string.Concat(name.Select(c => bad.Contains(c) ? ' ' : c)).Trim().TrimEnd('.');
        while (safe.Contains("  ")) safe = safe.Replace("  ", " ");
        if (safe.Length > 80) safe = safe[..80].TrimEnd();
        return safe.Length == 0 ? "Lesson" : safe;
    }

    /// <summary>Creates the folder if needed and checks that a file can be made there (an empty one, removed again).</summary>
    private static bool TryWritable(string folder, string name, string extension, out string path, out Exception? problem)
    {
        path = "";
        problem = null;
        try
        {
            Directory.CreateDirectory(folder);
            path = UniquePath(folder, name, extension);
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            problem = e;
            return false;
        }
    }

    /// <summary>Controlled folder access says "not found" or "access denied" to the apps it blocks.</summary>
    private static bool IsBlockedByWindows(Exception? e) =>
        e is UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException ||
        e?.HResult is unchecked((int)0x80070002) or unchecked((int)0x80070003) or unchecked((int)0x80070005);

    private static string UniquePath(string folder, string name, string extension)
    {
        var path = Path.Combine(folder, name + extension);
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name} ({i}){extension}");
        return path;
    }
}
