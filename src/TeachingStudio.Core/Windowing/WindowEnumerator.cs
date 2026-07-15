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
/// Lists capturable application windows using the same rules OBS applies to its window list
/// (visible, not owned, not tool windows, not cloaked) and filters out windows that must never
/// be offered as a source (OBS itself, this app, the Windows shell).
/// </summary>
public sealed class WindowEnumerator
{
    private static readonly HashSet<string> ExcludedExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "obs64.exe", "obs32.exe", "TeachingStudio.exe", "TeachingStudio.Cli.exe",
        "TextInputHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe",
        "LockApp.exe", "NVIDIA Overlay.exe", "SystemSettings.exe", "ApplicationFrameHost.exe",
    };

    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
    };

    private readonly ConcurrentDictionary<(int Pid, long Created), string> _exeCache = new();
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

    public WindowInfo? Describe(IntPtr hWnd, int zOrder = 0)
    {
        if (!Native.IsWindow(hWnd)) return null;
        var title = Native.GetText(hWnd);
        if (string.IsNullOrWhiteSpace(title)) return null;
        Native.GetWindowThreadProcessId(hWnd, out var pid);
        Native.GetClientRect(hWnd, out var rect);
        return new WindowInfo(hWnd, title, Native.GetClass(hWnd), GetExeName((int)pid), (int)pid,
            rect.Width, rect.Height, Native.IsIconic(hWnd), zOrder);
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
        if (Native.DwmGetWindowAttribute(hWnd, Native.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;
        return true;
    }

    private string GetExeName(int pid)
    {
        var key = (pid, GetCreationTime(pid));
        return _exeCache.GetOrAdd(key, k =>
        {
            var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)k.Pid);
            if (handle == IntPtr.Zero) return "unknown.exe";
            try
            {
                var size = 1024;
                var sb = new StringBuilder(size);
                return Native.QueryFullProcessImageName(handle, 0, sb, ref size)
                    ? Path.GetFileName(sb.ToString())
                    : "unknown.exe";
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        });
    }

    private static long GetCreationTime(int pid)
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
