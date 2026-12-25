using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TeachingStudio.Core.Obs;

namespace TeachingStudio.Core.Studio;

/// <summary>Loads and saves the studio layout (%APPDATA%\Matsne\studio.json).</summary>
public sealed class StudioConfigStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public StudioConfigStore(string? folder = null)
    {
        Folder = folder ?? DefaultFolder(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        Directory.CreateDirectory(Folder);
    }

    /// <summary>
    /// The settings folder in <paramref name="appData"/>. The program was called ShowBright until version 2.11, and
    /// Teaching Studio until 2.0: its settings are copied over the first time, and the old folder stays as it is. When they can't be copied, the
    /// old folder goes on being used, so nobody starts with an empty studio.
    /// </summary>
    internal static string DefaultFolder(string appData)
    {
        var folder = Path.Combine(appData, "Matsne");
        var old = new[] { "ShowBright", "TeachingStudio" }.Select(name => Path.Combine(appData, name)).FirstOrDefault(f => File.Exists(Path.Combine(f, "studio.json")));
        if (File.Exists(Path.Combine(folder, "studio.json")) || old is null) return folder;
        try
        {
            // studio.json comes last: a copy that was interrupted before it is made again the next time.
            foreach (var file in Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories)
                         .Where(f => !Path.GetRelativePath(old, f).StartsWith("logs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(f => Path.GetFileName(f).Equals("studio.json", StringComparison.OrdinalIgnoreCase)))
            {
                var target = Path.Combine(folder, Path.GetRelativePath(old, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return old;
        }
    }

    public string Folder { get; }
    public string ConfigPath => Path.Combine(Folder, "studio.json");

    public StudioConfig LoadOrCreate()
    {
        if (!File.Exists(ConfigPath))
        {
            var created = StudioDefaults.Create();
            Save(created);
            return created;
        }

        try
        {
            var config = JsonSerializer.Deserialize<StudioConfig>(File.ReadAllText(ConfigPath), Options) ?? StudioDefaults.Create();
            var loadedVersion = config.Version;
            // Made by a newer Matsne: what this one does not know is lost when it saves, so the file is kept.
            if (loadedVersion > StudioDefaults.CurrentVersion) File.Copy(ConfigPath, ConfigPath + $".v{loadedVersion}.bak", overwrite: true);
            if (StudioDefaults.Upgrade(config))
            {
                File.Copy(ConfigPath, ConfigPath + $".v{loadedVersion}.bak", overwrite: true);
                Save(config);
            }
            return config;
        }
        catch (JsonException)
        {
            // Keep the unreadable file for inspection and start from defaults.
            File.Copy(ConfigPath, ConfigPath + $".broken-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            var fresh = StudioDefaults.Create();
            Save(fresh);
            return fresh;
        }
    }

    /// <summary>Copies studio.json next to itself before an automatic change; returns the copy's path.</summary>
    public string Backup(string reason)
    {
        var path = ConfigPath + $".{reason}-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
        if (File.Exists(ConfigPath)) File.Copy(ConfigPath, path, overwrite: true);
        return path;
    }

    public void Save(StudioConfig config)
    {
        var temp = ConfigPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, Options));
        File.Move(temp, ConfigPath, overwrite: true);
    }
}

/// <summary>
/// Stores the OBS WebSocket password and the stream keys encrypted with Windows DPAPI (current user only).
/// They are never written to studio.json, the log or the problem report.
/// </summary>
public sealed class SecretStore(string folder)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TeachingStudio.ObsWebSocket.v1");
    private string PasswordPath => Path.Combine(folder, "obs-websocket.secret");

    public string? LoadPassword() => Load(PasswordPath);
    public void SavePassword(string? password) => Save(PasswordPath, password);

    /// <summary>The stream key of "Twitch" or "YouTube"; null when none is saved.</summary>
    public string? LoadStreamKey(string service) => Load(StreamKeyPath(service));
    public void SaveStreamKey(string service, string? key) => Save(StreamKeyPath(service), key);

    /// <summary>The permission to read what happens on the user's Twitch channel.</summary>
    public string? LoadTwitch() => Load(Path.Combine(folder, "twitch-alerts.secret"));
    public void SaveTwitch(string? permission) => Save(Path.Combine(folder, "twitch-alerts.secret"), permission);

    /// <summary>The token that tells what happens on the user's channels, from their Streamlabs account.</summary>
    public string? LoadStreamlabs() => Load(Path.Combine(folder, "streamlabs-alerts.secret"));
    public void SaveStreamlabs(string? token) => Save(Path.Combine(folder, "streamlabs-alerts.secret"), token);

    private string StreamKeyPath(string service) => Path.Combine(folder, $"stream-{service.ToLowerInvariant()}.secret");

    private static string? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(path)));
        }
        catch
        {
            return null;
        }
    }

    private static void Save(string path, string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        File.WriteAllBytes(path, Protect(Encoding.UTF8.GetBytes(secret)));
    }

    /// <summary>Password from the secret store, or from OBS's own WebSocket settings of this Windows user.</summary>
    public string? ResolvePassword(out string source)
    {
        var stored = LoadPassword();
        if (!string.IsNullOrEmpty(stored))
        {
            source = "saved in Matsne";
            return stored;
        }

        var obs = ObsConfigFiles.ReadWebSocketConfig();
        source = "read from OBS WebSocket settings";
        return obs?.AuthRequired == true ? obs.Password : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    private const int CryptProtectUiForbidden = 0x1;

    private static byte[] Protect(byte[] data) => Transform(data, protect: true);
    private static byte[] Unprotect(byte[] data) => Transform(data, protect: false);

    private static byte[] Transform(byte[] data, bool protect)
    {
        var input = Pin(data, out var inputHandle);
        var entropy = Pin(Entropy, out var entropyHandle);
        try
        {
            var ok = protect
                ? CryptProtectData(ref input, "Matsne", ref entropy, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output);
            if (!ok) throw new InvalidOperationException("Windows could not encrypt or decrypt the saved password.");
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                LocalFree(output.Data);
            }
        }
        finally
        {
            inputHandle.Free();
            entropyHandle.Free();
        }
    }

    private static DataBlob Pin(byte[] data, out GCHandle handle)
    {
        handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        return new DataBlob { Size = data.Length, Data = handle.AddrOfPinnedObject() };
    }
}
