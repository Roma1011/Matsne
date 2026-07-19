using System.Text.Json;

namespace TeachingStudio.Core.Obs;

public sealed record ObsWebSocketServerConfig(bool ServerEnabled, int Port, bool AuthRequired, string? Password);

/// <summary>Read-only access to OBS's own configuration files, plus backups before any change.</summary>
public static class ObsConfigFiles
{
    public static string ObsConfigRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio");

    public static string BackupRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio-backups");

    /// <summary>OBS Studio's program file (from its installer's registry entry, or the default folder), or null.</summary>
    public static string? FindObsExecutable()
    {
        var installDir = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\OBS Studio", "", null) as string;
        var candidates = new[]
        {
            installDir is null ? null : Path.Combine(installDir, "bin", "64bit", "obs64.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio", "bin", "64bit", "obs64.exe"),
        };
        return candidates.FirstOrDefault(p => p is not null && File.Exists(p));
    }

    /// <summary>Whether OBS Studio is running for this Windows user.</summary>
    public static bool IsObsRunning() => System.Diagnostics.Process.GetProcessesByName("obs64").Length > 0;

    /// <summary>
    /// Reads the native obs-websocket settings (Tools → WebSocket Server Settings) of the current Windows user.
    /// Returns null when the file does not exist yet.
    /// </summary>
    public static ObsWebSocketServerConfig? ReadWebSocketConfig()
    {
        var path = Path.Combine(ObsConfigRoot, "plugin_config", "obs-websocket", "config.json");
        if (!File.Exists(path)) return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        bool Bool(string name, bool fallback) =>
            root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

        return new ObsWebSocketServerConfig(
            Bool("server_enabled", false),
            root.TryGetProperty("server_port", out var port) && port.TryGetInt32(out var p) ? p : 4455,
            Bool("auth_required", true),
            root.TryGetProperty("server_password", out var pw) ? pw.GetString() : null);
    }

    /// <summary>
    /// Copies scene collections, profiles, plugin settings and the global/user ini files into
    /// %APPDATA%\obs-studio-backups\&lt;timestamp&gt;-&lt;label&gt;. Nothing in the original folder is modified.
    /// </summary>
    public static string Backup(string label)
    {
        var safeLabel = string.Concat(label.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '-'));
        var target = Path.Combine(BackupRoot, $"{DateTime.Now:yyyy-MM-dd_HHmmss}-{safeLabel}");
        Directory.CreateDirectory(target);

        foreach (var name in new[] { "basic", "plugin_config", "global.ini", "user.ini" })
        {
            var source = Path.Combine(ObsConfigRoot, name);
            if (Directory.Exists(source)) CopyDirectory(source, Path.Combine(target, name));
            else if (File.Exists(source)) File.Copy(source, Path.Combine(target, name), overwrite: false);
        }

        return target;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}
