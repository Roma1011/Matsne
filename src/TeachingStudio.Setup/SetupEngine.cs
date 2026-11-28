using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Microsoft.Win32;
using TeachingStudio.Core.Assistants;

namespace TeachingStudio.Setup;

/// <summary>Facts about the product that Setup installs.</summary>
public static class Product
{
    public const string Name = "ShowBright";
    public const string Publisher = "ShowBright";
    public const string ExeName = "ShowBright.exe";
    public const string SetupExeName = "ShowBrightSetup.exe";
    public const string ShortcutName = "ShowBright.lnk";
    /// <summary>Every file Setup put into the install folder, one relative path per line (uninstall removes only these).</summary>
    public const string ManifestName = "setup-files.txt";
    public const string LogName = "install-log.txt";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ShowBright";

    /// <summary>What this version brings, shown when Setup updates an older version.</summary>
    public static readonly string[] WhatsNew =
    [
        "Connect an AI program such as Claude and tell it what you need: it adds scenes and prepares sessions. ShowBright asks you first.",
        "A program on the panel no longer has to be open: give its path, and ShowBright opens it when you show it.",
        "An empty panel that you fill yourself: add a program, slides, two windows side by side, your camera, a picture and more.",
        "Go live on Twitch and YouTube from ShowBright itself: paste your stream key once, then press Go live.",
        "A new name and a new logo: Teaching Studio is now ShowBright.",
        "Words for every audience: the students' view is now the audience view, and a lesson is a session.",
        "Drag the camera with the mouse to any place, and pull its edges to make it larger or smaller.",
        "Sessions with a plan: parts with their minutes, what viewers see, and your notes.",
        "A timer, a message, a link with its QR code and a picked name over the viewers' picture.",
        "Snapshots, chapters for recordings, and a summary page for the viewers.",
        "A check before the session, and a compact bar for presenting on one screen.",
        "A new panel with live pictures of every scene, in dark and light.",
    ];

    /// <summary>This Setup's version (the version of the files it installs), e.g. 1.1.0.</summary>
    public static string Version { get; } =
        (typeof(Product).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0").Split('+')[0];

    /// <summary>Per-user install folder: no administrator rights needed.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ShowBright");

    public static string SettingsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShowBright");
}

/// <summary>What the program was called until version 2.0. Setup replaces such an installation with ShowBright.</summary>
public static class OldProduct
{
    public const string Name = "Teaching Studio";
    public const string ExeName = "TeachingStudio.exe";
    public const string ShortcutName = "Teaching Studio.lnk";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TeachingStudio";

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TeachingStudio");
}

/// <summary>The program files inside Setup (payload.zip, embedded by build-setup.ps1).</summary>
public sealed class Payload : IDisposable
{
    private readonly ZipArchive _zip;

    private Payload(Stream stream)
    {
        _zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Files = _zip.Entries.Where(e => e.Name.Length > 0).ToList();
    }

    public IReadOnlyList<ZipArchiveEntry> Files { get; }
    public long TotalBytes => Files.Sum(f => f.Length);
    public bool HasApp => Files.Any(f => f.FullName.Equals(Product.ExeName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The payload embedded in this Setup, or null in a build without one.</summary>
    public static Payload? OpenEmbedded() =>
        typeof(Payload).Assembly.GetManifestResourceStream("payload.zip") is { } stream ? new Payload(stream) : null;

    public static Payload Open(Stream stream) => new(stream);

    public void Dispose() => _zip.Dispose();
}

/// <summary>A ShowBright already on this computer.</summary>
/// <param name="OldName">It is still called Teaching Studio (version 2.0 or older).</param>
public sealed record InstalledApp(string Folder, string Version, bool Registered, bool OldName = false)
{
    public string Name => OldName ? OldProduct.Name : Product.Name;

    /// <summary>Where the update goes: the same folder, or the new default folder instead of the old one.</summary>
    public string UpdateFolder =>
        OldName && Folder.TrimEnd('\\').Equals(OldProduct.DefaultFolder, StringComparison.OrdinalIgnoreCase) ? Product.DefaultFolder : Folder;
}

public sealed class InstallOptions
{
    public string Folder { get; set; } = Product.DefaultFolder;
    public bool StartMenuShortcut { get; set; } = true;
    public bool DesktopShortcut { get; set; } = true;
    /// <summary>Adds ShowBright to Settings → Apps → Installed apps (with Uninstall).</summary>
    public bool Register { get; set; } = true;
    /// <summary>The installed Teaching Studio that ShowBright replaces: removed once ShowBright is in place.</summary>
    public InstalledApp? Previous { get; set; }
    /// <summary>Setup copies itself into the install folder as the uninstaller. Null: this process's own exe.</summary>
    public string? SetupExePath { get; set; } = Environment.ProcessPath;
    public string StartMenuFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    public string DesktopFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
}

public enum SetupResult { Done, AppRunning, Failed }

/// <param name="Backup">Where the previous version was copied before it was replaced.</param>
public sealed record SetupOutcome(SetupResult Result, string Message, string? Backup = null);

/// <summary>
/// Installs, updates and removes ShowBright for the current Windows account. It never closes a running ShowBright (it
/// asks you to), backs up an installed version before replacing it, never touches the settings in
/// %APPDATA%\ShowBright or OBS, and on removal deletes only the files it installed. An installation from when the
/// program was called Teaching Studio is backed up and replaced in the same way.
/// </summary>
public static class SetupEngine
{
    /// <summary>
    /// ShowBright (or its command line) is running from <paramref name="folder"/> (any folder when null): its
    /// files there can't be replaced. A copy running from another folder doesn't hold them.
    /// </summary>
    public static bool IsAppRunning(string? folder = null) => 
        new[] { "ShowBright", "ShowBright.Cli", "TeachingStudio", "TeachingStudio.Cli" }.Any(name => IsRunning(name, folder));

    /// <summary>
    /// AI programs keep ShowBright's command line running as long as they are open themselves. Those that run from the
    /// folder end now, and no new one stays until the result is disposed. ShowBright itself is left alone.
    /// </summary>
    private static IDisposable HoldAssistants(string folder)
    {
        var hold = AssistantStop.Hold(folder);
        for (var i = 0; i < 50 && IsRunning("ShowBright.Cli", folder); i++) Thread.Sleep(100);
        return hold;
    }

    public static bool IsLiveDrawRunning() => IsRunning("LiveDraw", null);

    private static bool IsRunning(string name, string? folder)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            foreach (var process in processes)
            {
                if (folder is null) return true;
                string? path;
                try
                {
                    path = process.MainModule?.FileName;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    return true; // can't tell where it runs from: assume it is this one
                }
                if (path is null || (Inside(folder, Path.GetFileName(path)) is { } here && SamePath(here, path))) return true;
            }
            return false;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    /// <summary>The installed ShowBright: from Installed apps, else in the default folder.</summary>
    public static InstalledApp? FindInstalled()
    {
        return Find(Product.UninstallKey, Product.ExeName, Product.DefaultFolder, oldName: false)
               ?? Find(OldProduct.UninstallKey, OldProduct.ExeName, OldProduct.DefaultFolder, oldName: true);

        static InstalledApp? Find(string uninstallKey, string exeName, string defaultFolder, bool oldName)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(uninstallKey))
            {
                if (key?.GetValue("InstallLocation") is string folder && File.Exists(Path.Combine(folder, exeName)))
                    return new InstalledApp(folder, VersionOf(folder), Registered: true, oldName);
            }
            return File.Exists(Path.Combine(defaultFolder, exeName)) ? new InstalledApp(defaultFolder, VersionOf(defaultFolder), false, oldName) : null;
        }
    }

    /// <summary>The program in the folder, under its new or its old name, or null.</summary>
    private static string? ExeIn(string folder) =>
        new[] { Product.ExeName, OldProduct.ExeName }.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    public static string VersionOf(string folder)
    {
        if (ExeIn(folder) is not { } exe) return "";
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
        }
        catch (FileNotFoundException)
        {
            return "";
        }
    }

    /// <summary>Why the folder can't be used, or null when it can.</summary>
    public static string? CheckFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "Choose a folder.";
        string full;
        try
        {
            full = Path.GetFullPath(folder.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "This is not a valid folder.";
        }
        if (!Path.IsPathFullyQualified(folder.Trim())) return @"Give the full path, for example C:\Apps\ShowBright.";

        var trimmed = full.TrimEnd('\\');
        var special = new[]
            {
                Path.GetPathRoot(full) ?? "",
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            }
            .Where(s => s.Length > 0)
            .Select(s => s.TrimEnd('\\'));
        if (special.Any(s => s.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
            return @"Choose a folder of its own, for example ...\ShowBright inside it.";

        if (Directory.Exists(full) && ExeIn(full) is null && Directory.EnumerateFileSystemEntries(full).Any())
            return "This folder already holds other files. Choose an empty or new folder (Setup creates it), or the folder ShowBright is in.";
        return null;
    }

    // ------------------------------------------------------------------ install

    public static SetupOutcome Install(InstallOptions options, Payload payload, Action<string>? report = null, Action<double>? progress = null)
    {
        var log = new SetupLog(report);
        log.Add($"ShowBright Setup {Product.Version}");
        if (CheckFolder(options.Folder) is { } problem) return new SetupOutcome(SetupResult.Failed, problem);
        if (!payload.HasApp) return new SetupOutcome(SetupResult.Failed, "This copy of Setup contains no program files.");

        var folder = Path.GetFullPath(options.Folder.Trim()).TrimEnd('\\');
        using var hold = HoldAssistants(folder);
        if (IsAppRunning(folder))
            return new SetupOutcome(SetupResult.AppRunning, "ShowBright is open. Close its window (X), then click Try again. Setup never closes it for you.");
        var previous = options.Previous is { OldName: true } p && File.Exists(Path.Combine(p.Folder, OldProduct.ExeName))
            ? p with { Folder = Path.GetFullPath(p.Folder).TrimEnd('\\') }
            : null;
        if (previous is not null && IsAppRunning(previous.Folder))
            return new SetupOutcome(SetupResult.AppRunning, "Teaching Studio is open. Close its window (X), then click Try again. Setup never closes it for you.");
        string? backup = null;
        try
        {
            Directory.CreateDirectory(folder);
            log.Add($"Folder: {folder}");

            // 1. Back up the installed version.
            if ((ExeIn(folder) is not null ? folder : previous?.Folder) is { } current)
            {
                var old = VersionOf(current);
                backup = $"{current}.backup-{(old.Length > 0 ? old : "previous")}-{DateTime.Now:yyyyMMdd-HHmmss}";
                CopyDirectory(current, backup);
                log.Add($"Backed up version {old} to {backup}");
            }

            // 2. Copy the program files.
            var installed = new List<string>();
            long done = 0, total = Math.Max(1, payload.TotalBytes);
            foreach (var entry in payload.Files)
            {
                var target = Inside(folder, entry.FullName)
                             ?? throw new InvalidDataException($"Setup's file list has a path outside the folder: {entry.FullName}");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                installed.Add(Path.GetRelativePath(folder, target));
                done += entry.Length;
                progress?.Invoke(0.85 * done / total);
            }
            log.Add($"Copied {installed.Count} files.");

            // 3. The uninstaller: this Setup, inside the folder.
            if (options.SetupExePath is { } setupExe && File.Exists(setupExe))
            {
                var uninstaller = Path.Combine(folder, Product.SetupExeName);
                if (!SamePath(setupExe, uninstaller)) File.Copy(setupExe, uninstaller, overwrite: true);
                installed.Add(Product.SetupExeName);
            }
            installed.Add(Product.LogName);
            installed.Add(Product.ManifestName);
            if (previous is not null && SamePath(previous.Folder, folder)) RemoveOldFiles(folder, installed, log);
            WriteManifest(folder, installed);
            progress?.Invoke(0.9);

            // 4. Shortcuts.
            var exe = Path.Combine(folder, Product.ExeName);
            var changed = new List<string> { exe };
            if (options.StartMenuShortcut)
            {
                var link = Path.Combine(options.StartMenuFolder, Product.ShortcutName);
                ShellLink.Create(link, exe, folder, "ShowBright: scenes, camera and pen for Google Meet");
                changed.Add(link);
                log.Add($"Start menu: {link}");
            }
            if (options.DesktopShortcut)
            {
                var link = Path.Combine(options.DesktopFolder, Product.ShortcutName);
                ShellLink.Create(link, exe, folder, "ShowBright: scenes, camera and pen for Google Meet");
                changed.Add(link);
                log.Add($"Desktop: {link}");
            }
            // An update can bring a new icon for the same path; Explorer would keep drawing the old one.
            ShellChange.Refresh([.. changed]);

            // 5. Installed apps entry.
            if (options.Register)
            {
                Register(folder);
                log.Add("Added to Settings > Apps > Installed apps.");
            }

            // 6. ShowBright is in place: the Teaching Studio it replaces goes.
            if (previous is not null) RemoveOld(previous.Folder, folder, options, log);
            progress?.Invoke(1);
            log.Add("INSTALLED");
            log.Save(Path.Combine(folder, Product.LogName));
            return new SetupOutcome(SetupResult.Done, $"ShowBright {Product.Version} is installed in {folder}.", backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException
                                       or System.Runtime.InteropServices.COMException)
        {
            var message = ex is UnauthorizedAccessException
                ? $"Setup may not write to {folder}. Choose a folder in your user profile, such as {Product.DefaultFolder}."
                : ex is IOException && IsAppRunning(folder)
                    ? "ShowBright was started while Setup was copying. Close it, then click Try again."
                    : ex.Message;
            log.Add("FAILED: " + ex.Message);
            if (backup is not null) message += $" The previous version is safe in {backup}.";
            log.TrySave(Path.Combine(folder, Product.LogName));
            return new SetupOutcome(SetupResult.Failed, message, backup);
        }
    }

    /// <summary>
    /// Removes the Teaching Studio that ShowBright replaces: its files, its shortcuts and its Installed apps entry. The
    /// backup and the settings stay. What can't be removed is only written to the log: ShowBright is installed already.
    /// </summary>
    private static void RemoveOld(string oldFolder, string newFolder, InstallOptions options, SetupLog log)
    {
        try
        {
            foreach (var folder in new[] { options.StartMenuFolder, options.DesktopFolder }) RemoveShortcut(Path.Combine(folder, OldProduct.ShortcutName), oldFolder, log);
            if (!SamePath(oldFolder, newFolder))
            {
                RemoveOldFiles(oldFolder, [], log);
                if (Directory.Exists(oldFolder) && !Directory.EnumerateFileSystemEntries(oldFolder).Any()) Directory.Delete(oldFolder);
            }
            if (options.Register) Unregister(OldProduct.UninstallKey, oldFolder);
            ShellChange.Refresh();
            log.Add($"Replaced {OldProduct.Name} in {oldFolder}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.COMException)
        {
            log.Add($"{OldProduct.Name} could not be removed completely from {oldFolder}: {ex.Message}");
        }
    }

    /// <summary>Deletes what an earlier Setup put into the folder, except <paramref name="keep"/>.</summary>
    private static void RemoveOldFiles(string folder, IEnumerable<string> keep, SetupLog log)
    {
        var kept = keep.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        foreach (var relative in ReadManifest(folder))
        {
            if (kept.Contains(relative) || Inside(folder, relative) is not { } file || !File.Exists(file)) continue;
            File.Delete(file);
            removed++;
        }
        DeleteEmptyFolders(folder);
        log.Add($"Removed {removed} files of {OldProduct.Name}.");
    }

    /// <summary>Starts the installed ShowBright.</summary>
    public static void Launch(string folder) =>
        Process.Start(new ProcessStartInfo(Path.Combine(folder, Product.ExeName)) { UseShellExecute = true, WorkingDirectory = folder })?.Dispose();

    private static void Register(string folder)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Product.UninstallKey);
        var uninstaller = Path.Combine(folder, Product.SetupExeName);
        key.SetValue("DisplayName", Product.Name);
        key.SetValue("DisplayVersion", Product.Version);
        key.SetValue("Publisher", Product.Publisher);
        key.SetValue("DisplayIcon", Path.Combine(folder, Product.ExeName) + ",0");
        key.SetValue("InstallLocation", folder);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        key.SetValue("UninstallString", $"\"{uninstaller}\" /uninstall");
        key.SetValue("QuietUninstallString", $"\"{uninstaller}\" /uninstall /silent");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        var kb = new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024;
        key.SetValue("EstimatedSize", (int)Math.Min(kb, int.MaxValue), RegistryValueKind.DWord);
    }

    // ------------------------------------------------------------------ uninstall

    /// <summary>
    /// Removes the files Setup installed, its shortcuts and the Installed apps entry. Keeps the settings
    /// (%APPDATA%\ShowBright), backups, OBS's profile and scenes, and any file Setup did not install.
    /// </summary>
    public static SetupOutcome Uninstall(string folder, InstallOptions? shortcuts = null, bool unregister = true, Action<string>? report = null)
    {
        var log = new SetupLog(report);
        shortcuts ??= new InstallOptions();
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        using var hold = HoldAssistants(folder);
        if (IsAppRunning(folder))
            return new SetupOutcome(SetupResult.AppRunning, "ShowBright is open. Close its window (X), then click Try again.");
        if (!File.Exists(Path.Combine(folder, Product.ExeName)) && !File.Exists(Path.Combine(folder, Product.ManifestName)))
            return new SetupOutcome(SetupResult.Failed, $"ShowBright is not installed in {folder}.");

        try
        {
            DisconnectAssistants(folder, log);
            var self = Environment.ProcessPath;
            var removed = 0;
            foreach (var relative in ReadManifest(folder))
            {
                if (Inside(folder, relative) is not { } file || !File.Exists(file)) continue;
                if (self is not null && SamePath(self, file)) continue; // deleted after Setup exits
                File.Delete(file);
                removed++;
            }
            DeleteEmptyFolders(folder);
            log.Add($"Removed {removed} files from {folder}.");

            foreach (var place in new[] { shortcuts.StartMenuFolder, shortcuts.DesktopFolder })
                RemoveShortcut(Path.Combine(place, Product.ShortcutName), folder, log);
            ShellChange.Refresh();

            if (unregister && Unregister(Product.UninstallKey, folder)) log.Add("Removed from Installed apps.");

            if (self is not null && Inside(folder, Path.GetFileName(self)) is { } inside && SamePath(self, inside)) DeleteAfterExit(self, folder);
            else if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            log.Add("REMOVED");
            return new SetupOutcome(SetupResult.Done, "ShowBright was removed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Add("FAILED: " + ex.Message);
            return new SetupOutcome(SetupResult.Failed, ex.Message);
        }
    }

    /// <summary>The AI programs that were connected would go on looking for ShowBright: the command line takes it out of their settings.</summary>
    private static void DisconnectAssistants(string folder, SetupLog log)
    {
        var cli = Path.Combine(folder, "ShowBright.Cli.exe");
        if (!File.Exists(cli)) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(cli, "mcp-disconnect") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder });
            if (process is null) return;
            if (process.WaitForExit(TimeSpan.FromSeconds(60))) return;
            process.Kill(entireProcessTree: true);
            process.WaitForExit(TimeSpan.FromSeconds(5));
            log.Add("The AI programs did not answer; ShowBright may still be in their settings.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.Add("ShowBright may still be in the settings of AI programs: " + ex.Message);
        }
    }

    /// <summary>The uninstaller can't delete its own running exe: a hidden PowerShell waits for it to exit, then does.</summary>
    private static void DeleteAfterExit(string exe, string folder)
    {
        static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
        var script =
            $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 300; " +
            $"Remove-Item -LiteralPath {Quote(exe)} -Force -ErrorAction SilentlyContinue; " +
            $"try {{ [IO.Directory]::Delete({Quote(folder)}) }} catch {{ }}"; // only if empty
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        var start = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", script }) start.ArgumentList.Add(arg);
        Process.Start(start)?.Dispose();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Deletes the shortcut if it starts a program in the folder; a shortcut to anything else stays.</summary>
    private static void RemoveShortcut(string link, string folder, SetupLog log)
    {
        if (!File.Exists(link)) return;
        var target = ShellLink.ReadTarget(link);
        if (target is null || Inside(folder, Path.GetFileName(target)) is not { } expected || !SamePath(target, expected)) return;
        File.Delete(link);
        log.Add($"Removed shortcut {link}");
    }

    /// <summary>Removes the Installed apps entry if it belongs to the folder.</summary>
    private static bool Unregister(string uninstallKey, string folder)
    {
        string? location;
        using (var key = Registry.CurrentUser.OpenSubKey(uninstallKey)) location = key?.GetValue("InstallLocation") as string;
        if (location is null || !SamePath(location, folder)) return false;
        Registry.CurrentUser.DeleteSubKeyTree(uninstallKey, throwOnMissingSubKey: false);
        return true;
    }

    private static void DeleteEmptyFolders(string folder)
    {
        foreach (var dir in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    /// <summary>The full path of <paramref name="relative"/> inside <paramref name="folder"/>, or null if it would leave it.</summary>
    private static string? Inside(string folder, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(folder, relative));
        return full.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: false);
    }

    /// <summary>Keeps the files of earlier versions in the list, so removal also takes those.</summary>
    private static void WriteManifest(string folder, IEnumerable<string> files)
    {
        var all = ReadManifest(folder).Where(f => Inside(folder, f) is { } p && File.Exists(p)).Concat(files)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        File.WriteAllLines(Path.Combine(folder, Product.ManifestName), all);
    }

    private static List<string> ReadManifest(string folder)
    {
        var path = Path.Combine(folder, Product.ManifestName);
        return File.Exists(path) ? File.ReadAllLines(path).Where(l => l.Trim().Length > 0).ToList() : [];
    }

    private sealed class SetupLog(Action<string>? report)
    {
        private readonly StringBuilder _text = new();

        public void Add(string line)
        {
            _text.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}");
            report?.Invoke(line);
        }

        public void Save(string path) => File.WriteAllText(path, _text.ToString());

        public void TrySave(string path)
        {
            try
            {
                if (Directory.Exists(Path.GetDirectoryName(path))) Save(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // nowhere to write it; the wizard shows the message
            }
        }
    }
}
