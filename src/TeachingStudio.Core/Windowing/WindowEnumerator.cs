using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace TeachingStudio.Core.Windowing;

/// <summary>A top-level application window, in Z-order (most recently active first).</summary>
public sealed record WindowInfo(
    IntPtr Handle,
    string Title,
    string ClassName,
    string ExeName,
    int ProcessId,
    int ClientWidth,
    int ClientHeight,
    bool IsMinimized,
    int ZOrder)
{
    public string Display => $"{ExeName} — {Title}";
    public long Area => (long)ClientWidth * ClientHeight;
}

/// <summary>
/// The one window shared with Free share: that window of that running program. Unlike a <see cref="WindowMatchRule"/>
/// it never moves on to another window, not even to one of the same program, and it is gone when the window closes.
/// </summary>
public sealed record SharedWindow(IntPtr Handle, string Title, string ClassName, string ExeName, int ProcessId, long ProcessStarted);

public enum SharedWindowState
{
    /// <summary>Open and drawn: it can be captured.</summary>
    Visible,
    /// <summary>Minimized: it keeps its last picture until it is restored.</summary>
    Minimized,
    /// <summary>Open, but not on this screen: closed to the notification area, suspended, or on another virtual desktop.</summary>
    Hidden,
    /// <summary>It shows a video call now (a browser window that went to Google Meet).</summary>
    VideoCall,
    /// <summary>Closed for good.</summary>
    Closed,
}

/// <summary>
/// Lists capturable application windows using the same rules OBS applies to its window list
/// (visible, not owned, not tool windows, not cloaked) and filters out windows that must never
/// be offered as a source (OBS itself, this app, the Windows shell).
/// <para>
/// Windows apps such as Calculator do not own their window: Windows puts the app into a frame of
/// ApplicationFrameHost.exe. Such a window is listed under the app's own name and process.
/// </para>
/// </summary>
public sealed class WindowEnumerator
{
    internal const string FrameHost = "ApplicationFrameHost.exe";
    internal const string AppFrameClass = "ApplicationFrameWindow";
    /// <summary>The kind of window that every Windows app (Calculator, Settings) has around it.</summary>
    public static string AppFrameClassName => AppFrameClass;

    /// <summary>Never shown to viewers, not even when the teacher picks a window by hand.</summary>
    private static readonly HashSet<string> NeverShared = new(StringComparer.OrdinalIgnoreCase)
    {
        "obs64.exe", "obs32.exe", "Matsne.exe", "Matsne.Cli.exe", "ShowBright.exe", "ShowBright.Cli.exe", "TeachingStudio.exe", "TeachingStudio.Cli.exe",
        "TextInputHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe",
        "LockApp.exe", "NVIDIA Overlay.exe", FrameHost,
    };

    /// <summary>A program whose windows never get to viewers: Matsne itself, OBS, parts of Windows.</summary>
    public static bool IsNeverShown(string exeName) => NeverShared.Contains(exeName);

    /// <summary>Not offered for a source that follows a program by itself.</summary>
    private static readonly HashSet<string> ExcludedExecutables = new(NeverShared, StringComparer.OrdinalIgnoreCase)
    {
        "SystemSettings.exe",
    };

    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
    };

    private readonly ConcurrentDictionary<(int Pid, long Created), string> _pathCache = new();
    private readonly ConcurrentDictionary<(int Pid, long Created), string> _commandLineCache = new();
    private readonly ConcurrentDictionary<IntPtr, byte> _ownLayers = new();

    /// <summary>
    /// Lists one of this app's own windows that OBS captures (the drawing layer), although the app's windows are
    /// otherwise never listed. It has no taskbar button, so it would not pass the usual checks either.
    /// </summary>
    public void IncludeOwnLayer(IntPtr hWnd) => _ownLayers[hWnd] = 0;

    public void ForgetOwnLayer(IntPtr hWnd) => _ownLayers.TryRemove(hWnd, out _);

    /// <summary>True for the app's own drawing layer: never offered as a window to pick for a source.</summary>
    public bool IsOwnLayer(IntPtr hWnd) => _ownLayers.ContainsKey(hWnd);

    /// <summary>Capturable windows, front-most first.</summary>
    public IReadOnlyList<WindowInfo> GetWindows(bool includeExcluded = false)
    {
        var result = new List<WindowInfo>();
        var z = 0;
        Native.EnumWindows((hWnd, _) =>
        {
            z++;
            var own = _ownLayers.ContainsKey(hWnd);
            if (own ? !Native.IsWindowVisible(hWnd) : !IsCandidate(hWnd)) return true;
            var info = Describe(hWnd, z);
            if (info is null) return true;
            if (!own && !includeExcluded && (ExcludedExecutables.Contains(info.ExeName) || ExcludedClasses.Contains(info.ClassName)))
                return true;
            result.Add(info);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public WindowInfo? Describe(IntPtr hWnd, int zOrder = 0) => Describe(hWnd, zOrder, whenUntitled: null);

    private WindowInfo? Describe(IntPtr hWnd, int zOrder, string? whenUntitled)
    {
        if (!Native.IsWindow(hWnd)) return null;
        var title = Native.GetText(hWnd);
        if (string.IsNullOrWhiteSpace(title))
        {
            if (whenUntitled is null) return null;
            title = whenUntitled;
        }
        var className = Native.GetClass(hWnd);
        Native.GetWindowThreadProcessId(hWnd, out var owner);
        var pid = (int)owner;
        var exe = GetExeName(pid);
        if (className == AppFrameClass && exe.Equals(FrameHost, StringComparison.OrdinalIgnoreCase) && FindFramedApp(hWnd, pid) is { } app)
        {
            pid = app;
            exe = GetExeName(pid);
        }
        Native.GetClientRect(hWnd, out var rect);
        return new WindowInfo(hWnd, title, className, exe, pid, rect.Width, rect.Height, Native.IsIconic(hWnd), zOrder);
    }

    /// <summary>The process of the app inside a Windows app frame, or null while the app is suspended or still starting.</summary>
    private static int? FindFramedApp(IntPtr frame, int frameProcess)
    {
        int? found = null;
        Native.EnumChildWindows(frame, (child, _) =>
        {
            Native.GetWindowThreadProcessId(child, out var pid);
            if ((int)pid == frameProcess || pid == 0) return true;
            found = (int)pid;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    // ------------------------------------------------------------------ Free share

    /// <summary>
    /// The windows the teacher can share on their own (Free share), front-most first: every open program, also minimized
    /// ones. Never OBS, Matsne, the Windows shell or a video call.
    /// </summary>
    public IReadOnlyList<WindowInfo> GetShareableWindows()
    {
        var result = new List<WindowInfo>();
        var z = 0;
        Native.EnumWindows((hWnd, _) =>
        {
            z++;
            if (IsCandidate(hWnd) && Describe(hWnd, z) is { } window && IsShareable(window)) result.Add(window);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private bool IsShareable(WindowInfo w)
    {
        if (IsOwnLayer(w.Handle) || ExcludedClasses.Contains(w.ClassName) || VideoCallWindows.IsCall(w)) return false;
        // The app inside a minimized frame can be suspended; it is back as soon as the window is restored.
        if (w.IsMinimized && w.ClassName == AppFrameClass && w.ExeName.Equals(FrameHost, StringComparison.OrdinalIgnoreCase)) return true;
        return !NeverShared.Contains(w.ExeName) && (w.IsMinimized || (w.ClientWidth > 0 && w.ClientHeight > 0));
    }

    /// <summary>Remembers exactly this window, or returns null when it is no longer open or may not be shared.</summary>
    public SharedWindow? Pin(IntPtr hWnd)
    {
        if (Describe(hWnd) is not { } w || !IsCandidate(hWnd) || !IsShareable(w)) return null;
        return new SharedWindow(w.Handle, w.Title, w.ClassName, w.ExeName, w.ProcessId, GetCreationTime(w.ProcessId));
    }

    /// <summary>How the shared window is now; the window itself unless it is hidden or closed.</summary>
    public (SharedWindowState State, WindowInfo? Window) Find(SharedWindow shared)
    {
        // Windows reuses window handles and process ids, so all of it has to be the same.
        if (!Native.IsWindow(shared.Handle) || Native.GetClass(shared.Handle) != shared.ClassName ||
            !IsRunning(shared.ProcessId, shared.ProcessStarted) ||
            Describe(shared.Handle, 0, whenUntitled: shared.Title) is not { } now)
            return (SharedWindowState.Closed, null);

        if (now.ProcessId != shared.ProcessId)
        {
            // A frame without its app: suspended while minimized, or just closed. With another app in it, it is another window.
            if (!now.ExeName.Equals(FrameHost, StringComparison.OrdinalIgnoreCase)) return (SharedWindowState.Closed, null);
            now = now with { ProcessId = shared.ProcessId, ExeName = shared.ExeName };
            if (!now.IsMinimized) return (SharedWindowState.Hidden, null);
        }
        if (VideoCallWindows.IsCall(now)) return (SharedWindowState.VideoCall, null);
        if (!Native.IsWindowVisible(shared.Handle) || IsCloaked(shared.Handle)) return (SharedWindowState.Hidden, null);
        return (now.IsMinimized ? SharedWindowState.Minimized : SharedWindowState.Visible, now);
    }

    /// <summary>The command line of the process that owns a window (cached per process instance).</summary>
    public string GetCommandLine(int pid)
    {
        var key = (pid, GetCreationTime(pid));
        return _commandLineCache.GetOrAdd(key, k => ReadCommandLine(k.Pid) ?? string.Empty);
    }

    private static bool IsCandidate(IntPtr hWnd)
    {
        if (!Native.IsWindowVisible(hWnd)) return false;
        if (Native.GetWindow(hWnd, Native.GW_OWNER) != IntPtr.Zero) return false;
        var style = (long)Native.GetWindowLongPtr(hWnd, Native.GWL_STYLE);
        var exStyle = (long)Native.GetWindowLongPtr(hWnd, Native.GWL_EXSTYLE);
        if ((style & Native.WS_CHILD) != 0) return false;
        if ((exStyle & Native.WS_EX_TOOLWINDOW) != 0) return false;
        return !IsCloaked(hWnd);
    }

    private static bool IsCloaked(IntPtr hWnd) =>
        Native.DwmGetWindowAttribute(hWnd, Native.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    private string GetExeName(int pid) => Path.GetFileName(GetExePath(pid)) is { Length: > 0 } name ? name : "unknown.exe";

    /// <summary>The program file of a process, or "" when Windows does not tell.</summary>
    public string GetExePath(int pid)
    {
        var key = (pid, GetCreationTime(pid));
        return _pathCache.GetOrAdd(key, k =>
        {
            var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)k.Pid);
            if (handle == IntPtr.Zero) return "";
            try
            {
                var size = 1024;
                var sb = new StringBuilder(size);
                return Native.QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : "";
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        });
    }

    /// <summary>The same process is still there (a process id can belong to another program later).</summary>
    private static bool IsRunning(int pid, long started)
    {
        var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        // Windows may refuse to tell about a protected process; then the window alone decides.
        if (handle == IntPtr.Zero) return started == 0;
        try
        {
            return (!Native.GetProcessTimes(handle, out var created, out _, out _, out _) || created == started) &&
                   (!Native.GetExitCodeProcess(handle, out var code) || code == Native.STILL_ACTIVE);
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    internal static long GetCreationTime(int pid)
    {
        var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == IntPtr.Zero) return 0;
        try
        {
            return Native.GetProcessTimes(handle, out var created, out _, out _, out _) ? created : 0;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    private static string? ReadCommandLine(int pid)
    {
        const int ProcessCommandLineInformation = 60;
        var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == IntPtr.Zero) return null;
        var buffer = IntPtr.Zero;
        try
        {
            Native.NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out var needed);
            if (needed <= 0) return null;
            buffer = Marshal.AllocHGlobal(needed);
            if (Native.NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, needed, out _) != 0)
                return null;
            var us = Marshal.PtrToStructure<Native.UNICODE_STRING>(buffer);
            return us.Buffer == IntPtr.Zero ? null : Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            Native.CloseHandle(handle);
        }
    }
}
