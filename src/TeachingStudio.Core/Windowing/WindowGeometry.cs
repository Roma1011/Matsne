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
/// <summary>A rectangle in screen pixels.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public (int X, int Y) Center => (X + Width / 2, Y + Height / 2);

    public bool Contains((int X, int Y) point) => point.X >= X && point.X < Right && point.Y >= Y && point.Y < Bottom;

    public ScreenRect? Intersect(ScreenRect other)
    {
        int x = Math.Max(X, other.X), y = Math.Max(Y, other.Y);
        int r = Math.Min(Right, other.Right), b = Math.Min(Bottom, other.Bottom);
        return r > x && b > y ? new ScreenRect(x, y, r - x, b - y) : null;
    }
}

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

        const double eps = 1e-6;
        double left = vx + (vw - sw) / 2, top = vy + (vh - sh) / 2;
        var sx = (int)Math.Ceiling(left - eps);
        var sy = (int)Math.Ceiling(top - eps);
        var w = (int)Math.Floor(left + sw + eps) - sx;
        var h = (int)Math.Floor(top + sh + eps) - sy;

        // A slide centred on a half pixel has edge rows blended with PowerPoint's black letterbox, and a crop that
        // is a hair off 16:9 leaves a one-pixel strip of background when scaled. In that (non-1:1) case trim one
        // pixel inside every edge and pick the largest crop whose aspect matches the slide almost exactly.
        // Losing a few border pixels is invisible; a dark line on a white slide is not.
        var fractional = Math.Abs(left - Math.Round(left)) > eps || Math.Abs(top - Math.Round(top)) > eps ||
                         Math.Abs(sw - Math.Round(sw)) > eps || Math.Abs(sh - Math.Round(sh)) > eps;
        if (fractional && w > 8 && h > 8)
        {
            sx += 1; sy += 1; w -= 2; h -= 2;
            (int W, int H)? best = null;
            for (var dh = 0; dh <= 8; dh++)
            {
                for (var dw = 0; dw <= 8; dw++)
                {
                    int cw = w - dw, ch = h - dh;
                    // 2e-4 relative error = under 0.2 pixel at each edge of a 1920-pixel-wide box.
                    if (Math.Abs((double)cw / ch / slideAspect - 1) > 2e-4) continue;
                    if (best is null || (long)cw * ch > (long)best.Value.W * best.Value.H) best = (cw, ch);
                }
            }
            // Fallback: trim the wider dimension to the nearest whole-pixel aspect.
            best ??= Math.Round(h * slideAspect) < w ? ((int)Math.Round(h * slideAspect), h) : (w, (int)Math.Min(h, Math.Round(w / slideAspect)));
            var b = best.Value;
            sx += (w - b.W) / 2; sy += (h - b.H) / 2;
            w = b.W; h = b.H;
        }
        return new SlideGeometry(client.Width, client.Height, vx, vy, vw, vh, sx, sy, w, h);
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

    /// <summary>
    /// Moves a window to the top-right corner of its monitor's work area. A window wider than the work area keeps
    /// its left edge (and title bar) on the screen.
    /// </summary>
    public static void MoveToTopRight(IntPtr hWnd, int margin = 0)
    {
        Native.GetWindowRect(hWnd, out var r);
        var work = WorkArea(hWnd);
        Native.SetWindowPos(hWnd, IntPtr.Zero, Math.Max(work.Left, work.Right - r.Width - margin), work.Top + margin,
            r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>Moves a window (keeping its size) so its top-left corner is at a screen point, in physical pixels.</summary>
    public static void MoveTo(IntPtr hWnd, int x, int y)
    {
        Native.GetWindowRect(hWnd, out var r);
        Native.SetWindowPos(hWnd, IntPtr.Zero, x, y, r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Puts a window behind all others instead of minimizing it, and hands the keyboard to the window that was right
    /// behind it, as minimizing does. Windows stops drawing a minimized window, so whoever captures it keeps its last
    /// picture; a covered window is still drawn and captured live. A minimized window is restored first.
    /// </summary>
    public static void PutBehindOthers(IntPtr hWnd)
    {
        var wasActive = Native.GetForegroundWindow() == hWnd;
        var next = wasActive ? NextAppWindow(hWnd) : IntPtr.Zero;
        if (Native.IsIconic(hWnd)) Native.ShowWindow(hWnd, Native.SW_SHOWNOACTIVATE);
        Native.SetWindowPos(hWnd, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        if (next != IntPtr.Zero) Native.SetForegroundWindow(next);
    }

    /// <summary>The first window below this one that a person can work in (not minimized, hidden, or a tool window).</summary>
    internal static IntPtr NextAppWindow(IntPtr hWnd)
    {
        for (var w = Native.GetWindow(hWnd, Native.GW_HWNDNEXT); w != IntPtr.Zero; w = Native.GetWindow(w, Native.GW_HWNDNEXT))
        {
            if (!Native.IsWindowVisible(w) || Native.IsIconic(w)) continue;
            var ex = (long)Native.GetWindowLongPtr(w, Native.GWL_EXSTYLE);
            if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) continue;
            if (Native.DwmGetWindowAttribute(w, Native.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            if (!Native.GetWindowRect(w, out var r) || r.Width <= 0 || r.Height <= 0) continue;
            return w;
        }
        return IntPtr.Zero;
    }

    /// <summary>The window's outer rectangle on screen, in physical pixels.</summary>
    public static ScreenRect GetWindowRect(IntPtr hWnd)
    {
        Native.GetWindowRect(hWnd, out var r);
        return new ScreenRect(r.Left, r.Top, r.Width, r.Height);
    }

    /// <summary>Excludes a window of this process from all screen capture (Meet, OBS, screenshots).</summary>
    public static bool ExcludeFromCapture(IntPtr hWnd, bool exclude = true) =>
        Native.SetWindowDisplayAffinity(hWnd, exclude ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);

    /// <summary>Asks a minimized window to come back (maximized, if it was); returns whether it was minimized. Does not wait for it.</summary>
    public static bool StartRestoring(IntPtr hWnd) => Native.IsIconic(hWnd) && Native.ShowWindowAsync(hWnd, Native.SW_RESTORE);

    /// <summary>The program keeps this window out of every capture, so viewers would see black.</summary>
    public static bool HidesFromCapture(IntPtr hWnd) => Native.GetWindowDisplayAffinity(hWnd, out var affinity) && affinity != Native.WDA_NONE;

    public static void BringToFront(IntPtr hWnd)
    {
        if (Native.IsIconic(hWnd)) Native.ShowWindow(hWnd, Native.SW_RESTORE);
        Native.SetForegroundWindow(hWnd);
    }

    /// <summary>The window's client area in screen coordinates (physical pixels), or null if unavailable.</summary>
    public static ScreenRect? GetClientScreenRect(IntPtr hWnd)
    {
        if (!Native.IsWindow(hWnd) || Native.IsIconic(hWnd)) return null;
        if (!Native.GetClientRect(hWnd, out var client) || client.Width <= 0 || client.Height <= 0) return null;
        var origin = new Native.POINT { X = 0, Y = 0 };
        if (!Native.ClientToScreen(hWnd, ref origin)) return null;
        return new ScreenRect(origin.X, origin.Y, client.Width, client.Height);
    }

    /// <summary>The window the user works in now.</summary>
    public static IntPtr Foreground => Native.GetForegroundWindow();

    /// <summary>It has a title bar or edges to pull, also when the program draws them itself. A splash screen has neither.</summary>
    public static bool HasFrame(IntPtr hWnd) =>
        (long)Native.GetWindowLongPtr(hWnd, Native.GWL_STYLE) is var style && ((style & Native.WS_THICKFRAME) != 0 || (style & Native.WS_CAPTION) == Native.WS_CAPTION);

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
