using System.Runtime.InteropServices;

namespace TeachingStudio.Core.Windowing;

/// <summary>One connected screen, in physical pixels.</summary>
/// <param name="Id">Stable id of the physical monitor on its port (Windows' monitor device path), or the GDI name.</param>
/// <param name="DeviceName">GDI name such as \\.\DISPLAY1 (can change when screens are re-plugged).</param>
/// <param name="Name">The monitor's own name (EDID), such as "Odyssey G9", or "Built-in display".</param>
public sealed record MonitorInfo(string Id, string DeviceName, string Name, ScreenRect Bounds, ScreenRect WorkArea, int Dpi, bool IsPrimary)
{
    public int ScalePercent => (int)Math.Round(Dpi * 100.0 / 96);

    /// <summary>Whether a window with this client size (plus a normal title bar and border) fits inside the work area.</summary>
    public bool Fits(int clientWidth, int clientHeight)
    {
        // Title bar and borders of a standard window at this scale (about 40 x 16 px at 100 %).
        var frameW = (int)Math.Ceiling(16 * Dpi / 96.0);
        var frameH = (int)Math.Ceiling(40 * Dpi / 96.0);
        return WorkArea.Width >= clientWidth + frameW && WorkArea.Height >= clientHeight + frameH;
    }
}

/// <summary>Lists the connected screens with their names, sizes and scaling.</summary>
public static class DisplayMonitors
{
    /// <summary>All active screens, left to right.</summary>
    public static IReadOnlyList<MonitorInfo> GetAll()
    {
        var names = ReadDisplayConfigNames();
        var list = new List<MonitorInfo>();
        MonitorEnumProc callback = (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            var dpi = GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX > 0 ? (int)dpiX : 96;
            var device = info.szDevice ?? "";
            names.TryGetValue(device, out var named);
            list.Add(new MonitorInfo(
                Id: string.IsNullOrEmpty(named.Path) ? device : named.Path,
                DeviceName: device,
                Name: string.IsNullOrWhiteSpace(named.Name) ? (named.Internal ? "Built-in display" : "Display") : named.Name.Trim(),
                Bounds: ToRect(info.rcMonitor),
                WorkArea: ToRect(info.rcWork),
                Dpi: dpi,
                IsPrimary: (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return list.OrderBy(m => m.Bounds.X).ThenBy(m => m.Bounds.Y).ToList();
    }

    /// <summary>The screen with this id (or GDI name), or null when it is not connected.</summary>
    public static MonitorInfo? Find(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var all = GetAll();
        return all.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(m => string.Equals(m.DeviceName, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Where the student output window (the canvas size, 1:1) is best placed: a screen it fits on, preferring one
    /// that is not the main screen (out of the way of the slides and the editor), then the largest.
    /// </summary>
    public static MonitorInfo? RecommendForOutput(IReadOnlyList<MonitorInfo> monitors, int width, int height) =>
        monitors
            .OrderByDescending(m => m.Fits(width, height))
            .ThenByDescending(m => monitors.Count > 1 && !m.IsPrimary)
            .ThenByDescending(m => (long)m.Bounds.Width * m.Bounds.Height)
            .FirstOrDefault();

    private static ScreenRect ToRect(RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    // ------------------------------------------------------------------ monitor names (Display Configuration API)

    private readonly record struct DisplayName(string Name, string Path, bool Internal);

    /// <summary>GDI device name → the monitor's EDID name and device path. Empty when the API is unavailable.</summary>
    private static unsafe Dictionary<string, DisplayName> ReadDisplayConfigNames()
    {
        var result = new Dictionary<string, DisplayName>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0) return result;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
            fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
            {
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, p, ref modeCount, m, IntPtr.Zero) != 0) return result;
            }

            for (var i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                source.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                source.header.size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME);
                source.header.adapterId = path.sourceInfo.adapterId;
                source.header.id = path.sourceInfo.id;
                if (DisplayConfigGetDeviceInfo(&source.header) != 0) continue;

                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                target.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                target.header.size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME);
                target.header.adapterId = path.targetInfo.adapterId;
                target.header.id = path.targetInfo.id;
                if (DisplayConfigGetDeviceInfo(&target.header) != 0) continue;

                var gdi = new string(source.viewGdiDeviceName).TrimEnd('\0');
                var name = new string(target.monitorFriendlyDeviceName).TrimEnd('\0');
                var devicePath = new string(target.monitorDevicePath).TrimEnd('\0');
                var tech = target.outputTechnology;
                var isInternal = tech is OUTPUT_INTERNAL or OUTPUT_DISPLAYPORT_EMBEDDED or OUTPUT_UDI_EMBEDDED or OUTPUT_LVDS;
                // Mirrored screens share one GDI source; the first named one wins.
                if (!result.ContainsKey(gdi)) result[gdi] = new DisplayName(name, devicePath, isInternal);
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // Very old Windows: names stay generic.
        }
        return result;
    }

    // ------------------------------------------------------------------ interop

    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const int OUTPUT_LVDS = 6, OUTPUT_DISPLAYPORT_EMBEDDED = 11, OUTPUT_UDI_EMBEDDED = 13;
    private const int OUTPUT_INTERNAL = unchecked((int)0x80000000);

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public int outputTechnology;
        public int rotation;
        public int scaling;
        public uint refreshNumerator;
        public uint refreshDenominator;
        public int scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    /// <summary>Only its size matters here (64 bytes): the modes are not read.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public fixed char viewGdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public int outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        public fixed char monitorFriendlyDeviceName[64];
        public fixed char monitorDevicePath[128];
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    private static extern unsafe int QueryDisplayConfig(uint flags, ref uint pathCount, DISPLAYCONFIG_PATH_INFO* paths,
        ref uint modeCount, DISPLAYCONFIG_MODE_INFO* modes, IntPtr topology);

    [DllImport("user32.dll")]
    private static extern unsafe int DisplayConfigGetDeviceInfo(DISPLAYCONFIG_DEVICE_INFO_HEADER* request);
}
