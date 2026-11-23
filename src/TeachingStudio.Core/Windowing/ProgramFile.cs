using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;

namespace TeachingStudio.Core.Windowing;

/// <summary>
/// A program on this computer, by its file: it can be put on the panel while it is not open, and ShowBright opens it.
/// </summary>
/// <param name="Path">The .exe file.</param>
/// <param name="Name">What people call it: the name of its shortcut, or the one written in the file.</param>
/// <param name="Arguments">What a shortcut starts it with.</param>
/// <param name="Folder">The folder a shortcut starts it in.</param>
/// <param name="NeedsClick">
/// An AI assistant gave its path, and it is none of the installed programs: it is started for the first time only when the
/// user clicks its scene.
/// </param>
public sealed record ProgramFile(
    string Path,
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Arguments = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Folder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NeedsClick = false)
{
    [JsonIgnore] public string ExeName => System.IO.Path.GetFileName(Path);

    /// <summary>The same program started the same way, whatever its name is.</summary>
    public bool IsSameAs(ProgramFile other) =>
        Path.Equals(other.Path, StringComparison.OrdinalIgnoreCase) && (Arguments ?? "") == (other.Arguments ?? "");

    /// <summary>The path in what was typed or pasted: without the quotes of "Copy as path", with %variables% filled in.</summary>
    public static string PathIn(string typed) => Split(typed).Path;

    /// <summary>It ends like a program or a shortcut, so it is worth looking for the file.</summary>
    public static bool LooksComplete(string typed) => PathIn(typed) is var path && System.IO.Path.IsPathFullyQualified(path) && IsProgramOrShortcut(path);

    /// <summary>The program a path or a shortcut leads to. Says in words why it can't be used.</summary>
    public static ProgramFile Read(string typed)
    {
        var (path, arguments) = Split(typed);
        if (path.Length == 0) throw new InvalidOperationException("Give the path of a program, or choose its file.");
        if (!System.IO.Path.IsPathFullyQualified(path))
            throw new InvalidOperationException(@"Give the whole path, such as C:\Program Files\Player\player.exe, or choose the file.");
        if (Directory.Exists(path)) throw new InvalidOperationException("This is a folder. Choose the program in it: its name ends in .exe.");
        if (!File.Exists(path)) throw new InvalidOperationException($"There is no file at {path}.");
        if (!IsProgramOrShortcut(path)) throw new InvalidOperationException($"“{System.IO.Path.GetFileName(path)}” is not a program. Choose a file that ends in .exe, or a shortcut to one.");

        ProgramFile program;
        if (IsShortcut(path))
        {
            var link = Shortcut.Read(path);
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            const string Copied = " - Shortcut";
            if (name.EndsWith(Copied, StringComparison.OrdinalIgnoreCase)) name = name[..^Copied.Length];
            if (link is not { Target: { Length: > 0 } target } || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The shortcut “{name}” does not lead to a program file. Open {name} yourself, and choose its window in the list.");
            if (!File.Exists(target)) throw new InvalidOperationException($"The shortcut “{name}” leads to {target}, and there is no file any more.");
            program = new ProgramFile(target, name, NullIfEmpty(link.Arguments), NullIfEmpty(link.Folder));
        }
        else
        {
            program = new ProgramFile(path, NameOf(path), NullIfEmpty(arguments));
        }
        if (WindowEnumerator.IsNeverShown(program.ExeName)) throw new InvalidOperationException($"{program.Name} can't be shown to viewers.");
        if (VideoCallWindows.IsCallApp(program.ExeName)) throw new InvalidOperationException($"{program.Name} is for video calls, and a call is never shown to viewers.");
        return program;

        static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>Starts it. Returns its process id; null when Windows does not tell (another process took it over).</summary>
    public int? Start()
    {
        if (!File.Exists(Path)) throw new InvalidOperationException($"{Name} is no longer at {Path}. Choose it again.");
        var folder = Folder is { } wanted && Directory.Exists(Environment.ExpandEnvironmentVariables(wanted))
            ? Environment.ExpandEnvironmentVariables(wanted)
            : System.IO.Path.GetDirectoryName(Path)!;
        try
        {
            // By the shell, like a double click: Windows then asks by itself when the program needs an administrator.
            using var process = Process.Start(new ProcessStartInfo(Path, Arguments ?? "") { UseShellExecute = true, WorkingDirectory = folder });
            return process?.Id;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            const int Cancelled = 1223;
            throw new InvalidOperationException(e.NativeErrorCode == Cancelled ? $"{Name} was not opened: Windows was not allowed to start it." : $"{Name} can't be opened: {e.Message}", e);
        }
    }

    /// <summary>
    /// A window of this very program: found again at any time. Started with arguments, a program such as a browser shows
    /// one page of many, so its name alone does not say that it is the right window.
    /// </summary>
    public bool IsItself(string exeName) => Arguments is null && exeName.Equals(ExeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The program can have opened this window: its own file, or one in its folder (a launcher and its program), or the
    /// terminal a console program appears in. Asked only for windows that came right after the start.
    /// </summary>
    public bool CanHaveOpened(string exeName, string exePath) =>
        exeName.Equals(ExeName, StringComparison.OrdinalIgnoreCase) || IsBeside(exePath) || (Terminals.Contains(exeName) && IsForConsole());

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase) { "WindowsTerminal.exe", "OpenConsole.exe", "conhost.exe" };

    /// <summary>The Windows folder starts apps that live elsewhere (calc.exe opens the Calculator app).</summary>
    [JsonIgnore] public bool IsPartOfWindows => IsUnder(Path, Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    private bool IsBeside(string exePath)
    {
        var folder = System.IO.Path.GetDirectoryName(Path);
        return exePath.Length > 0 && folder is not null && !IsShared(folder) && IsUnder(exePath, folder);
    }

    /// <summary>A folder where unrelated programs lie side by side.</summary>
    private static bool IsShared(string folder)
    {
        if (System.IO.Path.GetPathRoot(folder) == folder || IsUnder(folder, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) return true;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            home, System.IO.Path.Combine(home, "Downloads"), local, System.IO.Path.Combine(local, "Programs"), System.IO.Path.Combine(local, "Microsoft", "WindowsApps"),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        }.Contains(folder.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Where only an installer of the whole computer can put a program.</summary>
    [JsonIgnore] public bool IsInstalled =>
        IsUnder(Path, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) || IsUnder(Path, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)) ||
        System.IO.Path.GetDirectoryName(Path) is { } own &&
        (own.Equals(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase) || own.Equals(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase));

    private static bool IsUnder(string path, string folder) =>
        folder.Length > 0 && (path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>It has no window of its own: Windows gives it a terminal.</summary>
    private bool IsForConsole()
    {
        try
        {
            using var file = File.OpenRead(Path);
            using var image = new PEReader(file);
            return image.PEHeaders.PEHeader?.Subsystem == Subsystem.WindowsCui;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return false;
        }
    }

    private static bool IsShortcut(string path) => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
    private static bool IsProgramOrShortcut(string path) => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || IsShortcut(path);

    /// <summary>"C:\a b\c.exe" --page 2: the file and what it is started with. Without quotes, it is all the path.</summary>
    private static (string Path, string? Arguments) Split(string typed)
    {
        var text = typed.Trim().Trim('\u202A', '\u202C', '\u200E'); // Windows' file properties copy invisible marks along
        string? arguments = null;
        if (text.StartsWith('"') && text.IndexOf('"', 1) is > 0 and var end) (text, arguments) = (text[1..end], text[(end + 1)..]);
        return (Environment.ExpandEnvironmentVariables(text.Trim('"', ' ')), arguments);
    }

    /// <summary>"Google Chrome" for chrome.exe: known names first, then the one written in the file, then the file's.</summary>
    private static string NameOf(string path)
    {
        var file = System.IO.Path.GetFileNameWithoutExtension(path);
        var known = WindowMatchRule.ProgramName(System.IO.Path.GetFileName(path));
        if (known != file) return known;
        try
        {
            var written = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? "";
            return written.Length is 0 or > 60 || written.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file : written;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return file;
        }
    }

    /// <summary>Reads a .lnk file.</summary>
    private static class Shortcut
    {
        public sealed record Link(string Target, string Arguments, string Folder);

        public static Link? Read(string path)
        {
            object? shell = null;
            try
            {
                shell = new ShellLink();
                ((IPersistFile)shell).Load(path, 0);
                var link = (IShellLinkW)shell;
                var text = new StringBuilder(32768);
                link.GetPath(text, text.Capacity, IntPtr.Zero, 0);
                var target = Environment.ExpandEnvironmentVariables(text.ToString());
                link.GetArguments(text.Clear(), text.Capacity);
                var arguments = text.ToString();
                link.GetWorkingDirectory(text.Clear(), text.Capacity);
                return new Link(target, arguments, text.ToString());
            }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
            {
                return null;
            }
            finally
            {
                if (shell is not null) Marshal.FinalReleaseComObject(shell);
            }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink;

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
        private interface IPersistFile
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string? file, [MarshalAs(UnmanagedType.Bool)] bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr found, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int size);
        }
    }
}
