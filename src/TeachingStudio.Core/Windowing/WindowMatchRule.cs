using System.Text.RegularExpressions;

namespace TeachingStudio.Core.Windowing;

/// <summary>One accepted window shape: a class and/or title pattern (regular expressions, case-insensitive).</summary>
public sealed class WindowPattern
{
    public string? ClassPattern { get; set; }
    public string? TitlePattern { get; set; }

    public bool Matches(WindowInfo w) =>
        IsMatch(ClassPattern, w.ClassName) && IsMatch(TitlePattern, w.Title);

    private static bool IsMatch(string? pattern, string value) =>
        string.IsNullOrWhiteSpace(pattern) ||
        Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
}

/// <summary>
/// Describes which window a capture source should follow. Matching is by executable plus optional
/// class/title patterns, so the source survives application restarts (window handles change, the rule does not).
/// </summary>
public sealed class WindowMatchRule
{
    /// <summary>Executable file names in order of preference, e.g. "POWERPNT.EXE". Empty = any.</summary>
    public List<string> Executables { get; set; } = [];

    /// <summary>Accepted window shapes in order of preference. Empty = any window of the executables.</summary>
    public List<WindowPattern> Patterns { get; set; } = [];

    /// <summary>Windows whose title matches this pattern are never used (e.g. a Google Meet tab).</summary>
    public string? ExcludeTitlePattern { get; set; }

    /// <summary>When set, only processes whose command line contains this text match (dedicated browser profile).</summary>
    public string? CommandLineContains { get; set; }

    public bool IsEmpty => Executables.Count == 0 && Patterns.Count == 0 && string.IsNullOrWhiteSpace(CommandLineContains);

    public string Describe()
    {
        if (IsEmpty) return "No window selected yet";
        var exe = Executables.Count == 0 ? "any app" : string.Join(" or ", Executables);
        var shapes = Patterns.Count == 0 ? "" : ", " + string.Join(" or ", Patterns.Select(p =>
            string.Join(", ", new[] { p.ClassPattern is { Length: > 0 } c ? $"class {c}" : null,
                p.TitlePattern is { Length: > 0 } t ? $"title {t}" : null }.Where(s => s is not null))));
        return exe + shapes;
    }

    /// <summary>
    /// The programs this rule follows, by the names people know them by: "Rider, Visual Studio Code or Visual Studio".
    /// <see cref="Describe"/> is the exact rule, for the Sources window.
    /// </summary>
    public string Programs()
    {
        var names = Executables.Select(ProgramName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count switch
        {
            0 => "any program",
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " or " + names[^1],
        };
    }

    /// <summary>The name people know a program by; the file name without ".exe" for one that is not known here.</summary>
    public static string ProgramName(string exe) => exe.ToLowerInvariant() switch
    {
        "powerpnt.exe" => "PowerPoint",
        "rider64.exe" => "Rider",
        "code.exe" => "Visual Studio Code",
        "vscodium.exe" => "VSCodium",
        "devenv.exe" => "Visual Studio",
        "ssms.exe" => "SQL Server Management Studio",
        "azuredatastudio.exe" => "Azure Data Studio",
        "msedge.exe" => "Edge",
        "chrome.exe" => "Chrome",
        "firefox.exe" => "Firefox",
        "winword.exe" => "Word",
        "excel.exe" => "Excel",
        "acrobat.exe" or "acrord32.exe" => "Acrobat",
        "windowsterminal.exe" => "Windows Terminal",
        "applicationframehost.exe" => "a Windows app",
        _ => Path.GetFileNameWithoutExtension(exe),
    };

    /// <summary>
    /// Picks the window to capture. A currently bound window keeps priority while it still matches, so the
    /// source never jumps between windows on its own; otherwise the preferred executable/pattern wins,
    /// then the front-most (most recently used) non-minimized window.
    /// </summary>
    public WindowInfo? FindBest(IReadOnlyList<WindowInfo> windows, IntPtr preferredHandle, WindowEnumerator enumerator)
    {
        if (IsEmpty) return null;

        var candidates = windows.Where(w => Accepts(w, enumerator)).ToList();
        if (candidates.Count == 0) return null;

        var bound = candidates.FirstOrDefault(w => w.Handle == preferredHandle);
        if (bound is not null) return bound;

        return candidates
            .OrderBy(w => ExecutableRank(w))
            .ThenBy(w => PatternRank(w))
            .ThenBy(w => w.IsMinimized)
            .ThenBy(w => w.ZOrder)
            .First();
    }

    /// <summary>The window fits this rule. A video call never does, whatever the rule says.</summary>
    public bool Accepts(WindowInfo w, WindowEnumerator enumerator) => !VideoCallWindows.IsCall(w) && Fits(w, enumerator);

    /// <summary>A video call window is open that this rule would follow if calls were allowed (to explain why it is not shown).</summary>
    public bool IsHeldBackByCall(IReadOnlyList<WindowInfo> windows, WindowEnumerator enumerator) =>
        !IsEmpty && windows.Any(w => VideoCallWindows.IsCall(w) && Fits(w, enumerator));

    private bool Fits(WindowInfo w, WindowEnumerator enumerator)
    {
        if (Executables.Count > 0 && ExecutableRank(w) == int.MaxValue) return false;
        if (Patterns.Count > 0 && PatternRank(w) == int.MaxValue) return false;
        if (!string.IsNullOrWhiteSpace(ExcludeTitlePattern) &&
            Regex.IsMatch(w.Title, ExcludeTitlePattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)))
            return false;
        if (!string.IsNullOrWhiteSpace(CommandLineContains) &&
            !enumerator.GetCommandLine(w.ProcessId).Contains(CommandLineContains, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private int ExecutableRank(WindowInfo w)
    {
        if (Executables.Count == 0) return 0;
        var i = Executables.FindIndex(e => string.Equals(e, w.ExeName, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? int.MaxValue : i;
    }

    private int PatternRank(WindowInfo w)
    {
        if (Patterns.Count == 0) return 0;
        var i = Patterns.FindIndex(p => p.Matches(w));
        return i < 0 ? int.MaxValue : i;
    }

    /// <summary>A rule that follows the given window's application across restarts.</summary>
    public static WindowMatchRule FromWindow(WindowInfo w, bool includeTitle) => new()
    {
        Executables = [w.ExeName],
        Patterns =
        [
            new WindowPattern
            {
                // HwndWrapper[...;guid] style class names change every run; keep only the stable prefix.
                ClassPattern = "^" + Regex.Escape(StableClassPrefix(w.ClassName)),
                TitlePattern = includeTitle ? "^" + Regex.Escape(w.Title) + "$" : null,
            },
        ],
    };

    private static string StableClassPrefix(string className)
    {
        var bracket = className.IndexOf('[');
        return bracket > 0 ? className[..bracket] : className;
    }
}

/// <summary>Builds the window identifier string OBS's window_capture source stores ("title:class:exe").</summary>
public static class ObsWindowString
{
    /// <summary>OBS lists a Windows app (Calculator) by the app's own window inside the frame.</summary>
    private const string AppWindowClass = "Windows.UI.Core.CoreWindow";

    public static string For(WindowInfo w) =>
        $"{Encode(w.Title)}:{Encode(w.ClassName == WindowEnumerator.AppFrameClass ? AppWindowClass : w.ClassName)}:{Encode(w.ExeName)}";

    // OBS escapes '#' as "#22" and ':' as "#3A" (see win-capture/window-helpers.c).
    private static string Encode(string value) => value.Replace("#", "#22").Replace(":", "#3A");
}
