using TeachingStudio.Core.Obs;

namespace TeachingStudio.Core.Windowing;

/// <summary>Where the slide is drawn inside a PowerPoint slide-show window, in client pixels.</summary>
public sealed record SlideGeometry(int ClientWidth, int ClientHeight, int ViewX, int ViewY, int ViewWidth, int ViewHeight,
    int SlideX, int SlideY, int SlideWidth, int SlideHeight)
{
    public Crop Crop => new(SlideX, SlideY, ClientWidth - SlideX - SlideWidth, ClientHeight - SlideY - SlideHeight);
    public int ExtraWidth => ClientWidth - ViewWidth;
    public int ExtraHeight => ClientHeight - ViewHeight;
}

/// <summary>Window measurement and pixel-exact resizing helpers.</summary>
public static class WindowGeometry
{
    public const string FullScreenSlideShowClass = "screenClass";

    /// <summary>
    /// Locates the slide inside a PowerPoint slide show. Full-screen shows (class screenClass) draw the slide
    /// centred on the whole monitor; windowed shows ("Browsed by an individual") draw it centred in the
    /// MDIClient child, above a status bar. The slide keeps its aspect ratio, so the black bars and the status
    /// bar can be cropped exactly instead of guessed.
    /// </summary>
    public static SlideGeometry? MeasurePowerPointSlide(IntPtr hWnd, string className, double slideAspect)
    {
        if (!Native.GetClientRect(hWnd, out var client) || client.Width <= 0 || client.Height <= 0) return null;

        int vx = 0, vy = 0, vw = client.Width, vh = client.Height;
        if (!string.Equals(className, FullScreenSlideShowClass, StringComparison.Ordinal))
        {
            var view = FindChild(hWnd, "MDIClient");
            if (view != IntPtr.Zero && Native.GetWindowRect(view, out var r))
            {
                var p = new Native.POINT { X = r.Left, Y = r.Top };
                Native.ScreenToClient(hWnd, ref p);
                vx = Math.Max(0, p.X);
                vy = Math.Max(0, p.Y);
                vw = Math.Min(r.Width, client.Width - vx);
                vh = Math.Min(r.Height, client.Height - vy);
            }
        }

        if (vw <= 0 || vh <= 0) return null;

        double sw, sh;
        if ((double)vw / vh > slideAspect)
        {
            sh = vh;
            sw = vh * slideAspect;
        }
        else
        {
            sw = vw;
            sh = vw / slideAspect;
        }

        var sx = vx + (int)Math.Round((vw - sw) / 2);
        var sy = vy + (int)Math.Round((vh - sh) / 2);
        return new SlideGeometry(client.Width, client.Height, vx, vy, vw, vh, sx, sy, (int)Math.Round(sw), (int)Math.Round(sh));
    }

    /// <summary>
    /// Resizes a window so that its client area is exactly <paramref name="width"/> x <paramref name="height"/>
    /// physical pixels, keeping it on its monitor. Retries to compensate for apps that draw their own frame.
    /// </summary>
    public static (int Width, int Height) SetClientSize(IntPtr hWnd, int width, int height)
    {
        if (!Native.IsWindow(hWnd)) throw new InvalidOperationException("The window no longer exists.");

        var style = (long)Native.GetWindowLongPtr(hWnd, Native.GWL_STYLE);
        if (Native.IsIconic(hWnd) || (style & Native.WS_MAXIMIZE) != 0)
            Native.ShowWindow(hWnd, Native.SW_RESTORE);

        var exStyle = (uint)(long)Native.GetWindowLongPtr(hWnd, Native.GWL_EXSTYLE);
        var dpi = Native.GetDpiForWindow(hWnd);
        var frame = new Native.RECT { Left = 0, Top = 0, Right = width, Bottom = height };
        Native.AdjustWindowRectExForDpi(ref frame, (uint)style, false, exStyle, dpi == 0 ? 96 : dpi);
        var outerW = frame.Width;
        var outerH = frame.Height;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            Native.GetWindowRect(hWnd, out var current);
            var (x, y) = KeepOnMonitor(hWnd, current.Left, current.Top, outerW, outerH);
            Native.SetWindowPos(hWnd, IntPtr.Zero, x, y, outerW, outerH, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

            Native.GetClientRect(hWnd, out var client);
            var dx = width - client.Width;
            var dy = height - client.Height;
            if (dx == 0 && dy == 0) break;
            outerW += dx;
            outerH += dy;
        }

        Native.GetClientRect(hWnd, out var final);
        return (final.Width, final.Height);
    }

    /// <summary>Moves a window to the top-right corner of its monitor's work area.</summary>
    public static void MoveToTopRight(IntPtr hWnd, int margin = 0)
    {
        Native.GetWindowRect(hWnd, out var r);
        var work = WorkArea(hWnd);
        Native.SetWindowPos(hWnd, IntPtr.Zero, work.Right - r.Width - margin, work.Top + margin, r.Width, r.Height,
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>Excludes a window of this process from all screen capture (Meet, OBS, screenshots).</summary>
    public static bool ExcludeFromCapture(IntPtr hWnd, bool exclude = true) =>
        Native.SetWindowDisplayAffinity(hWnd, exclude ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);

    public static void BringToFront(IntPtr hWnd)
    {
        if (Native.IsIconic(hWnd)) Native.ShowWindow(hWnd, Native.SW_RESTORE);
        Native.SetForegroundWindow(hWnd);
    }

    public static bool Exists(IntPtr hWnd) => hWnd != IntPtr.Zero && Native.IsWindow(hWnd);

    private static Native.RECT WorkArea(IntPtr hWnd)
    {
        var monitor = Native.MonitorFromWindow(hWnd, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(monitor, ref info);
        return info.rcWork;
    }

    private static (int X, int Y) KeepOnMonitor(IntPtr hWnd, int x, int y, int w, int h)
    {
        var work = WorkArea(hWnd);
        if (x + w > work.Right) x = work.Right - w;
        if (y + h > work.Bottom) y = work.Bottom - h;
        return (Math.Max(work.Left, x), Math.Max(work.Top, y));
    }

    private static IntPtr FindChild(IntPtr parent, string className)
    {
        var found = IntPtr.Zero;
        Native.EnumChildWindows(parent, (child, _) =>
        {
            if (Native.IsWindowVisible(child) && Native.GetClass(child) == className)
            {
                found = child;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
