using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TeachingStudio.Core.Obs;

namespace TeachingStudio.Core.Studio;

/// <summary>Loads and saves the studio layout (%APPDATA%\TeachingStudio\studio.json).</summary>
public sealed class StudioConfigStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public StudioConfigStore(string? folder = null)
    {
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeachingStudio");
        Directory.CreateDirectory(Folder);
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
            // Made by a newer Teaching Studio: what this one does not know is lost when it saves, so the file is kept.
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
/// Stores the OBS WebSocket password encrypted with Windows DPAPI (current user only).
/// The password is never written to studio.json or hard-coded.
/// </summary>
public sealed class SecretStore(string folder)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TeachingStudio.ObsWebSocket.v1");
    private string PasswordPath => Path.Combine(folder, "obs-websocket.secret");

    public string? LoadPassword()
    {
        if (!File.Exists(PasswordPath)) return null;
        try
        {
            return Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(PasswordPath)));
        }
        catch
        {
            return null;
        }
    }

    public void SavePassword(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            if (File.Exists(PasswordPath)) File.Delete(PasswordPath);
            return;
        }
        File.WriteAllBytes(PasswordPath, Protect(Encoding.UTF8.GetBytes(password)));
    }

    /// <summary>Password from the secret store, or from OBS's own WebSocket settings of this Windows user.</summary>
    public string? ResolvePassword(out string source)
    {
        var stored = LoadPassword();
        if (!string.IsNullOrEmpty(stored))
        {
            source = "saved in Teaching Studio";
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
                ? CryptProtectData(ref input, "Teaching Studio", ref entropy, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var output)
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
