using System.Text.RegularExpressions;

namespace TeachingStudio.Core.Windowing;

/// <summary>
/// Recognizes the windows of a video call (Google Meet in a browser, Zoom, Teams). They show the audience view and
/// the participants, so no source may ever follow one: not when it is chosen, and not later, when a browser window
/// that was chosen for another page turns into the call.
/// </summary>
public static class VideoCallWindows
{
    private static readonly string[] Browsers =
        ["msedge.exe", "chrome.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe"];

    private static readonly string[] CallApps = ["Zoom.exe", "ms-teams.exe", "Teams.exe"];

    // "Meet - abc-defg-hij" (with a hyphen or a dash), "Google Meet", and the browser's
    // "meet.google.com is sharing a window." bar.
    private static readonly Regex CallTitle = new(@"^\W*Meet\s*[-\u2013\u2014]|\bGoogle Meet\b|\bmeet\.google\.com\b| is sharing ",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>A program that is there for calls and nothing else.</summary>
    public static bool IsCallApp(string exeName) => CallApps.Contains(exeName, StringComparer.OrdinalIgnoreCase);

    public static bool IsCall(WindowInfo w) =>
        IsCallApp(w.ExeName) ||
        (Browsers.Contains(w.ExeName, StringComparer.OrdinalIgnoreCase) && CallTitle.IsMatch(w.Title));
}
