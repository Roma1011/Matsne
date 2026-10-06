using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.Services;

/// <summary>
/// Remembers where a window of the panel was, in physical pixels, and opens it there again. A place that is no longer on
/// any screen (the second monitor is unplugged) is brought back into view.
/// </summary>
public static class WindowPlaces
{
    /// <summary>Call before the window is shown.</summary>
    public static void Restore(Window window, WindowPlace place)
    {
        if (!place.IsSet) return;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.SourceInitialized += (_, _) =>
        {
            if (Visible(place, DisplayMonitors.GetAll()) is not { } at) return;
            var handle = new WindowInteropHelper(window).Handle;
            SetWindowPos(handle, IntPtr.Zero, at.X, at.Y, at.Width, at.Height, NoZOrder | NoActivate);
            // Twice: a screen with other scaling resizes the window as it arrives.
            SetWindowPos(handle, IntPtr.Zero, at.X, at.Y, at.Width, at.Height, NoZOrder | NoActivate);
            if (place.Maximized && window.ResizeMode == ResizeMode.CanResize) window.WindowState = WindowState.Maximized;
        };
    }

    /// <summary>Call while the window is closing. A minimized window keeps the place it had.</summary>
    public static void Remember(Window window, WindowPlace place)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || window.WindowState == WindowState.Minimized) return;
        place.Maximized = window.WindowState == WindowState.Maximized;
        if (place.Maximized)
        {
            // Where it goes when it is made smaller again.
            var scale = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            var normal = window.RestoreBounds;
            if (normal.IsEmpty) return;
            (place.X, place.Y) = ((int)(normal.X * scale), (int)(normal.Y * scale));
            (place.Width, place.Height) = ((int)(normal.Width * scale), (int)(normal.Height * scale));
            return;
        }
        var rect = WindowGeometry.GetWindowRect(handle);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        (place.X, place.Y, place.Width, place.Height) = (rect.X, rect.Y, rect.Width, rect.Height);
    }

    /// <summary>The place, moved onto a screen when less than a grip of its title bar can be seen.</summary>
    internal static ScreenRect? Visible(WindowPlace place, IReadOnlyList<MonitorInfo> monitors)
    {
        var rect = new ScreenRect(place.X, place.Y, place.Width, place.Height);
        const int grip = 120;
        foreach (var m in monitors)
        {
            var across = Math.Min(rect.Right, m.WorkArea.Right) - Math.Max(rect.X, m.WorkArea.X);
            if (across >= Math.Min(grip, rect.Width) && rect.Y >= m.WorkArea.Y - 16 && rect.Y <= m.WorkArea.Bottom - 40) return rect;
        }
        if ((monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault()) is not { } main) return null;
        var area = main.WorkArea;
        var (w, h) = (Math.Min(rect.Width, area.Width), Math.Min(rect.Height, area.Height));
        return new ScreenRect(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    private const uint NoZOrder = 0x4, NoActivate = 0x10;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
