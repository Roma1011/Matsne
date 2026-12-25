using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Matsne.Core.Assistants;

namespace Matsne.Setup;

/// <summary>Facts about the product that Setup installs.</summary>
public static class Product
{
    public const string Name = "Matsne";
    public const string Publisher = "Matsne";
    public const string ExeName = "Matsne.exe";
    public const string SetupExeName = "MatsneSetup.exe";
    public const string ShortcutName = "Matsne.lnk";
    /// <summary>Every file Setup put into the install folder, one relative path per line (uninstall removes only these).</summary>
    public const string ManifestName = "setup-files.txt";
    public const string LogName = "install-log.txt";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Matsne";

    /// <summary>What the last versions brought, the newest first.</summary>
    private static readonly (string Version, string Text)[] News =
    [
        ("2.13.1", "Setup leaves the picture of OBS's camera as it is, unless you tick the box for Matsne's bird. Untick it, and OBS's logo comes back."),
        ("2.13.0", "In a meeting, OBS's camera can show Matsne's bird instead of OBS's logo while OBS is closed."),
        ("2.12.0", "A new name and a new logo: ShowBright is now Matsne. Your scenes, settings and recordings stay as they are."),
        ("2.12.0", "A recording is no longer lost when the computer goes off in the middle: it is saved up to there."),
        ("2.11.0", "Alerts for new followers, subscribers and donations, from Twitch and YouTube, drawn by Matsne over your picture."),
        ("2.10.0", "Move and size everything in a scene with the mouse, and put a logo, a text or the chat over it."),
        ("2.10.0", "Stream to YouTube in up to 4K, and choose which programs viewers hear."),
        ("2.9.0", "Streams and recordings now have 60 pictures a second, so games and videos move smoothly."),
        ("2.8.0", "Nothing else has to be installed: Matsne now brings everything it needs, also to a new computer."),
        ("2.7.0", "Connect an AI program such as Claude and tell it what you need: it adds scenes and prepares sessions. Matsne asks you first."),
        ("2.6.0", "A program on the panel no longer has to be open: give its path, and Matsne opens it when you show it."),
        ("2.5.0", "An empty panel that you fill yourself: add a program, slides, two windows side by side, your camera, a picture and more."),
        ("2.4.0", "Go live on Twitch and YouTube from Matsne itself: paste your stream key once, then press Go live."),
    ];

    /// <summary>What is new for someone who has the given version: as much as the page of Setup has room for.</summary>
    public static IReadOnlyList<string> NewsSince(string installed) =>
        News.Where(n => !System.Version.TryParse(installed, out var had) || System.Version.Parse(n.Version) > had).Select(n => n.Text).Take(3).ToList();

    /// <summary>This Setup's version (the version of the files it installs), e.g. 1.1.0.</summary>
    public static string Version { get; } =
        (typeof(Product).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0").Split('+')[0];

    /// <summary>Per-user install folder: no administrator rights needed.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Matsne");

    public static string SettingsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Matsne");
}

/// <summary>What the program was called before. Setup replaces such an installation with Matsne.</summary>
/// <param name="FileName">What its files, its folder and its Installed apps entry are called.</param>
public sealed record OldProduct(string Name, string FileName)
{
    /// <summary>Until version 2.11.</summary>
    public static OldProduct ShowBright { get; } = new("ShowBright", "ShowBright");
    /// <summary>Until version 2.0.</summary>
    public static OldProduct TeachingStudio { get; } = new("Teaching Studio", "TeachingStudio");
    /// <summary>The last name first.</summary>
    public static IReadOnlyList<OldProduct> All { get; } = [ShowBright, TeachingStudio];

    public string ExeName => FileName + ".exe";
    public string CliName => FileName + ".Cli.exe";
    public string ShortcutName => Name + ".lnk";
    public string UninstallKey => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + FileName;

    public string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", FileName);
}

/// <summary>
/// Which Windows this is. Environment.OSVersion names an older one to a program that runs in a compatibility mode, which
/// Windows can switch on by itself for a Setup; this doesn't.
/// </summary>
internal static class WindowsBuild
{
    /// <summary>For example 19045 for Windows 10 22H2, 22000 and higher for Windows 11.</summary>
    public static int Current { get; } = Read();

    private static int Read()
    {
        var version = new VersionInfo { Size = Marshal.SizeOf<VersionInfo>() };
        return RtlGetVersion(ref version) == 0 ? version.Build : int.MaxValue; // unknown: then it may try
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct VersionInfo
    {
        public int Size, Major, Minor, Build, Platform;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlGetVersion(ref VersionInfo version);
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

/// <summary>A Matsne already on this computer.</summary>
/// <param name="Old">The name it still has, or null when it is called Matsne already.</param>
public sealed record InstalledApp(string Folder, string Version, bool Registered, OldProduct? Old = null)
{
    public string Name => Old?.Name ?? Product.Name;

    /// <summary>Where the update goes: the same folder, or the new default folder instead of the old one.</summary>
    public string UpdateFolder =>
        Old is not null && Folder.TrimEnd('\\').Equals(Old.DefaultFolder, StringComparison.OrdinalIgnoreCase) ? Product.DefaultFolder : Folder;
}

public sealed class InstallOptions
{
    public string Folder { get; set; } = Product.DefaultFolder;
    public bool StartMenuShortcut { get; set; } = true;
    public bool DesktopShortcut { get; set; } = true;
    /// <summary>Adds Matsne to Settings → Apps → Installed apps (with Uninstall).</summary>
    public bool Register { get; set; } = true;
    /// <summary>The installation with an earlier name that Matsne replaces: removed once Matsne is in place.</summary>
    public InstalledApp? Previous { get; set; }
    /// <summary>The folder of OBS's camera, or null when it is not on this computer or left alone.</summary>
    public string? VirtualCameraFolder { get; set; }
    /// <summary>The picture OBS's camera gets; null leaves it as it is. Removing Matsne always brings OBS's own back.</summary>
    public CameraPicture? CameraPicture { get; set; }
    /// <summary>Whether Windows may ask for the permission that OBS's folder needs.</summary>
    public bool MayAsk { get; set; } = true;
    public string StartMenuFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    public string DesktopFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
}

public enum SetupResult { Done, AppRunning, Failed }

/// <param name="Backup">Where the previous version was copied before it was replaced.</param>
/// <param name="CameraProblem">Why OBS's camera still has its earlier picture, or null when it has the wanted one or was left alone.</param>
public sealed record SetupOutcome(SetupResult Result, string Message, string? Backup = null, string? CameraProblem = null);

/// <summary>
/// Installs, updates and removes Matsne for the current Windows account. It never closes a running Matsne (it
/// asks you to), backs up an installed version before replacing it, never touches the settings in
/// %APPDATA%\Matsne or of OBS, and on removal deletes only the files it installed. An installation from when the
/// program had an earlier name is backed up and replaced in the same way. In OBS's folder it changes one picture,
/// if you want it (<see cref="VirtualCameraPicture"/>).
/// </summary>
public static class SetupEngine
{
    /// <summary>
    /// Matsne (or its command line) is running from <paramref name="folder"/> (any folder when null): its
    /// files there can't be replaced. A copy running from another folder doesn't hold them.
    /// </summary>
    public static bool IsAppRunning(string? folder = null) => 
        OldProduct.All.Select(old => old.FileName).Prepend(Product.Name).Any(name => IsRunning(name, folder) || IsRunning(name + ".Cli", folder));

    /// <summary>
    /// AI programs keep Matsne's command line running as long as they are open themselves. Those that run from the
    /// folder end now, and no new one stays until the result is disposed. Matsne itself is left alone.
    /// </summary>
    private static IDisposable HoldAssistants(string folder)
    {
        var hold = AssistantStop.Hold(folder);
        for (var i = 0; i < 50 && (IsRunning("Matsne.Cli", folder) || IsRunning("ShowBright.Cli", folder)); i++) Thread.Sleep(100);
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

    /// <summary>The installed Matsne: from Installed apps, else in the default folder.</summary>
    public static InstalledApp? FindInstalled()
    {
        return Find(Product.UninstallKey, Product.ExeName, Product.DefaultFolder, null)
               ?? OldProduct.All.Select(old => Find(old.UninstallKey, old.ExeName, old.DefaultFolder, old)).FirstOrDefault(found => found is not null);

        static InstalledApp? Find(string uninstallKey, string exeName, string defaultFolder, OldProduct? old)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(uninstallKey))
            {
                if (key?.GetValue("InstallLocation") is string folder && File.Exists(Path.Combine(folder, exeName)))
                    return new InstalledApp(folder, VersionOf(folder), Registered: true, old);
            }
            return File.Exists(Path.Combine(defaultFolder, exeName)) ? new InstalledApp(defaultFolder, VersionOf(defaultFolder), false, old) : null;
        }
    }

    /// <summary>The program in the folder, under its name of now or an earlier one, or null.</summary>
    private static string? ExeIn(string folder) =>
        OldProduct.All.Select(old => old.ExeName).Prepend(Product.ExeName).Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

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
            full = Path.GetFullPath(folder!.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "This is not a valid folder.";
        }
        if (!Path.IsPathFullyQualified(folder.Trim())) return @"Give the full path, for example C:\Apps\Matsne.";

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
            return @"Choose a folder of its own, for example ...\Matsne inside it.";

        if (Directory.Exists(full) && ExeIn(full) is null && Directory.EnumerateFileSystemEntries(full).Any())
            return "This folder already holds other files. Choose an empty or new folder (Setup creates it), or the folder Matsne is in.";
        return null;
    }

    // ------------------------------------------------------------------ install

    public static SetupOutcome Install(InstallOptions options, Payload payload, Action<string>? report = null, Action<double>? progress = null)
    {
        var log = new SetupLog(report);
        log.Add($"Matsne Setup {Product.Version}");
        if (CheckFolder(options.Folder) is { } problem) return new SetupOutcome(SetupResult.Failed, problem);
        if (!payload.HasApp) return new SetupOutcome(SetupResult.Failed, "This copy of Setup contains no program files.");
        if (WindowsProblem is { } windows) return new SetupOutcome(SetupResult.Failed, windows);

        var folder = Path.GetFullPath(options.Folder.Trim()).TrimEnd('\\');
        using var hold = HoldAssistants(folder);
        if (IsAppRunning(folder))
            return new SetupOutcome(SetupResult.AppRunning, "Matsne is open. Close its window (X), then click Try again. Setup never closes it for you.");
        var previous = options.Previous is { Old: { } earlier } p && File.Exists(Path.Combine(p.Folder, earlier.ExeName))
            ? p with { Folder = Path.GetFullPath(p.Folder).TrimEnd('\\') }
            : null;
        // AI programs keep the command line of the old name running in the old folder.
        using var holdPrevious = previous is null || SamePath(previous.Folder, folder) ? null : HoldAssistants(previous.Folder);
        if (previous is not null && IsAppRunning(previous.Folder))
            return new SetupOutcome(SetupResult.AppRunning, $"{previous.Name} is open. Close its window (X), then click Try again. Setup never closes it for you.");
        string? backup = null;
        try
        {
            var current = ExeIn(folder) is not null ? folder : previous?.Folder;
            if (SpaceProblem(folder, payload.TotalBytes + SizeOf(current)) is { } space) return new SetupOutcome(SetupResult.Failed, space);
            Directory.CreateDirectory(folder);
            log.Add($"Folder: {folder}");

            // 1. Back up the installed version.
            if (current is not null)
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

            // 3. What is there now. The uninstaller came with the files: this Setup without anything to install.
            installed.Add(Product.LogName);
            installed.Add(Product.ManifestName);
            if (previous is not null && SamePath(previous.Folder, folder)) RemoveOldFiles(folder, installed, previous.Name, log);
            WriteManifest(folder, installed);
            progress?.Invoke(0.9);

            // 4. Shortcuts.
            var exe = Path.Combine(folder, Product.ExeName);
            var changed = new List<string> { exe };
            if (options.StartMenuShortcut)
            {
                var link = Path.Combine(options.StartMenuFolder, Product.ShortcutName);
                ShellLink.Create(link, exe, folder, "Matsne: scenes, camera and pen for Google Meet");
                changed.Add(link);
                log.Add($"Start menu: {link}");
            }
            if (options.DesktopShortcut)
            {
                var link = Path.Combine(options.DesktopFolder, Product.ShortcutName);
                ShellLink.Create(link, exe, folder, "Matsne: scenes, camera and pen for Google Meet");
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

            // 6. Matsne is in place: the program with the old name that it replaces goes.
            if (previous is { Old: { } replaced })
            {
                TakeOverAssistants(Path.Combine(previous.Folder, replaced.CliName), folder, log);
                RemoveOld(replaced, previous.Folder, folder, options, log);
            }
            if (backup is not null) RemoveEarlierBackups(backup, log);

            // 7. The picture of OBS's camera. Matsne is installed whether Windows gets the permission or not.
            var cameraProblem = options.CameraPicture is { } picture ? ChangeCamera(picture, options, log) : null;
            progress?.Invoke(1);
            log.Add("INSTALLED");
            log.Save(Path.Combine(folder, Product.LogName));
            return new SetupOutcome(SetupResult.Done, $"Matsne {Product.Version} is installed in {folder}.", backup, cameraProblem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException
                                       or System.Runtime.InteropServices.COMException)
        {
            var message = ex is UnauthorizedAccessException
                ? $"Setup may not write to {folder}. Choose a folder in your user profile, such as {Product.DefaultFolder}."
                : ex is IOException && IsAppRunning(folder)
                    ? "Matsne was started while Setup was copying. Close it, then click Try again."
                    : ex.Message;
            log.Add("FAILED: " + ex.Message);
            if (backup is not null) message += $" The previous version is safe in {backup}.";
            log.TrySave(Path.Combine(folder, Product.LogName));
            return new SetupOutcome(SetupResult.Failed, message, backup);
        }
    }

    /// <summary>
    /// Since 2.8 a backup holds .NET as well and is large, so only the newest is kept. Backups of earlier versions are
    /// small and stay, as does every folder that is not a backup Setup made.
    /// </summary>
    private static void RemoveEarlierBackups(string newest, SetupLog log)
    {
        var name = Path.GetFileName(newest);
        var made = name.LastIndexOf(".backup-", StringComparison.Ordinal) + ".backup-".Length;
        foreach (var folder in Directory.GetDirectories(Path.GetDirectoryName(newest)!, name.Substring(0, made) + "*"))
        {
            if (SamePath(folder, newest) || !File.Exists(Path.Combine(folder, Product.ManifestName)) || !File.Exists(Path.Combine(folder, DotNetName))) continue;
            try
            {
                Directory.Delete(folder, recursive: true);
                log.Add($"Removed the earlier backup {folder}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Add($"The earlier backup {folder} could not be removed: {ex.Message}");
            }
        }
    }

    /// <summary>A part of .NET that every Matsne since 2.8 has in its folder.</summary>
    private const string DotNetName = "coreclr.dll";

    /// <summary>Why Matsne can't run on this Windows, or null when it can.</summary>
    public static string? WindowsProblem => WindowsBuild.Current < 19041
        ? "Matsne needs Windows 11, or Windows 10 version 2004 or newer. Update Windows, then start Setup again."
        : null;

    /// <summary>Why there is no room for the files and the backup, or null when there is.</summary>
    private static string? SpaceProblem(string folder, long needed)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(folder)!);
            needed += 50_000_000; // Windows needs some room too
            return drive.AvailableFreeSpace >= needed ? null
                : $"There is not enough room on {drive.Name.TrimEnd('\\')} Setup needs about {needed / 1_000_000} MB, and {drive.AvailableFreeSpace / 1_000_000} MB are free.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // a network folder: copying shows whether there is room
        }
    }

    private static long SizeOf(string? folder) =>
        folder is null || !Directory.Exists(folder) ? 0 : new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    /// <summary>
    /// Removes the program with an earlier name that Matsne replaces: its files, its shortcuts and its Installed apps entry. The
    /// backup and the settings stay. What can't be removed is only written to the log: Matsne is installed already.
    /// </summary>
    private static void RemoveOld(OldProduct old, string oldFolder, string newFolder, InstallOptions options, SetupLog log)
    {
        try
        {
            foreach (var folder in new[] { options.StartMenuFolder, options.DesktopFolder }) RemoveShortcut(Path.Combine(folder, old.ShortcutName), oldFolder, log);
            if (!SamePath(oldFolder, newFolder))
            {
                RemoveOldFiles(oldFolder, [], old.Name, log);
                if (Directory.Exists(oldFolder) && !Directory.EnumerateFileSystemEntries(oldFolder).Any()) Directory.Delete(oldFolder);
            }
            if (options.Register) Unregister(old.UninstallKey, oldFolder);
            ShellChange.Refresh();
            log.Add($"Replaced {old.Name} in {oldFolder}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.COMException)
        {
            log.Add($"{old.Name} could not be removed completely from {oldFolder}: {ex.Message}");
        }
    }

    /// <summary>Deletes what an earlier Setup put into the folder, except <paramref name="keep"/>.</summary>
    private static void RemoveOldFiles(string folder, IEnumerable<string> keep, string name, SetupLog log)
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
        log.Add($"Removed {removed} files of {name}.");
    }

    /// <summary>Starts the installed Matsne.</summary>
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
        var kb = SizeOf(folder) / 1024;
        key.SetValue("EstimatedSize", (int)Math.Min(kb, int.MaxValue), RegistryValueKind.DWord);
    }

    // ------------------------------------------------------------------ uninstall

    /// <summary>
    /// Removes the files Setup installed, its shortcuts and the Installed apps entry. Keeps the settings
    /// (%APPDATA%\Matsne), backups, OBS's profile and scenes, and any file Setup did not install. OBS's camera gets its
    /// own picture back.
    /// </summary>
    public static SetupOutcome Uninstall(string folder, InstallOptions? options = null, bool unregister = true, Action<string>? report = null)
    {
        var log = new SetupLog(report);
        options ??= new InstallOptions();
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        using var hold = HoldAssistants(folder);
        if (IsAppRunning(folder))
            return new SetupOutcome(SetupResult.AppRunning, "Matsne is open. Close its window (X), then click Try again.");
        if (!File.Exists(Path.Combine(folder, Product.ExeName)) && !File.Exists(Path.Combine(folder, Product.ManifestName)))
            return new SetupOutcome(SetupResult.Failed, $"Matsne is not installed in {folder}.");

        try
        {
            DisconnectAssistants(folder, log);
            var cameraProblem = VirtualCameraPicture.Shows(CameraPicture.Matsne, options.VirtualCameraFolder) ? ChangeCamera(CameraPicture.Original, options, log) : null;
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

            foreach (var place in new[] { options.StartMenuFolder, options.DesktopFolder })
                RemoveShortcut(Path.Combine(place, Product.ShortcutName), folder, log);
            ShellChange.Refresh();

            if (unregister && Unregister(Product.UninstallKey, folder)) log.Add("Removed from Installed apps.");

            if (self is not null && Inside(folder, Path.GetFileName(self)) is { } inside && SamePath(self, inside)) DeleteAfterExit(self, folder);
            else if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            log.Add("REMOVED");
            return new SetupOutcome(SetupResult.Done, "Matsne was removed.", CameraProblem: cameraProblem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Add("FAILED: " + ex.Message);
            return new SetupOutcome(SetupResult.Failed, ex.Message);
        }
    }

    /// <summary>Why the picture of OBS's camera could not be changed, or null.</summary>
    private static string? ChangeCamera(CameraPicture picture, InstallOptions options, SetupLog log)
    {
        if (options.VirtualCameraFolder is not { } folder) return null;
        var problem = VirtualCameraPicture.Change(picture, folder, options.MayAsk);
        var whose = picture is CameraPicture.Matsne ? "Matsne's" : "OBS's own";
        log.Add(problem is null ? $"OBS's camera has {whose} picture: {folder}" : $"OBS's camera could not get {whose} picture: {problem}");
        return problem;
    }

    /// <summary>The AI programs that were connected would go on looking for Matsne: the command line takes it out of their settings.</summary>
    private static void DisconnectAssistants(string folder, SetupLog log) => RunCommandLine(folder, "mcp-disconnect", log);

    /// <summary>The AI programs that were connected to the program with the old name start Matsne from now on.</summary>
    private static void TakeOverAssistants(string oldCommandLine, string folder, SetupLog log) =>
        RunCommandLine(folder, $"mcp-take-over \"{oldCommandLine}\"", log);

    private static void RunCommandLine(string folder, string arguments, SetupLog log)
    {
        var cli = Path.Combine(folder, "Matsne.Cli.exe");
        if (!File.Exists(cli)) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(cli, arguments) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder });
            if (process is null) return;
            if (process.WaitForExit(TimeSpan.FromSeconds(60))) return;
            process.Kill(entireProcessTree: true);
            process.WaitForExit(TimeSpan.FromSeconds(5));
            log.Add("The AI programs did not answer; their settings may still be as before.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.Add("The settings of the AI programs may still be as before: " + ex.Message);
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
            Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script}\"", // a path has no quotation marks
        };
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
