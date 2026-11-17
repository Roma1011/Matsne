using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.App.Services;

/// <summary>
/// Small pictures, icons and program names of windows, for the list of Free share. A picture is taken the way viewers
/// would get the window (Windows Graphics Capture, that window alone), so what the teacher sees there is what is shared.
/// </summary>
public static class WindowPictures
{
    private static readonly TimeSpan PictureWait = TimeSpan.FromSeconds(1.5);
    /// <summary>Every capture has a graphics device of its own; a few at a time are fast and light.</summary>
    private static readonly SemaphoreSlim Slots = new(3);

    /// <summary>
    /// The window as it looks now, scaled to fit; null when it gives no picture (minimized, for example). Call it on the
    /// screen's thread: only the bitmap is made there, the rest is done on others.
    /// </summary>
    public static async Task<BitmapSource?> TakeAsync(IntPtr window, int maxWidth, int maxHeight, CancellationToken cancel)
    {
        if (await ReadAsync(window, maxWidth, maxHeight, cancel) is not { } small) return null;
        var picture = BitmapSource.Create(small.Width, small.Height, 96, 96, PixelFormats.Bgr32, null, small.Pixels, small.Width * 4);
        picture.Freeze();
        return picture;
    }

    private sealed record Pixels32(byte[] Pixels, int Width, int Height);

    private static Task<Pixels32?> ReadAsync(IntPtr window, int maxWidth, int maxHeight, CancellationToken cancel) => Task.Run(async () =>
    {
        await Slots.WaitAsync(cancel);
        try
        {
            using var capture = new WindowCapture(window, showCursor: false);
            capture.Start();
            var clock = Stopwatch.StartNew();
            while (capture.Frames.Sequence == 0 && capture.IsRunning && clock.Elapsed < PictureWait) await Task.Delay(15, cancel);
            Pixels32? picture = null;
            long seen = 0;
            capture.Frames.TryRead(ref seen, (pixels, width, height) => picture = Shrink(pixels, width, height, maxWidth, maxHeight));
            return picture;
        }
        finally
        {
            Slots.Release();
        }
    }, cancel);

    /// <summary>The size that fits, with the same shape. Never larger than the window itself.</summary>
    private static (int Width, int Height) ShrunkSize(int width, int height, int maxWidth, int maxHeight)
    {
        var scale = Math.Min(1, Math.Min((double)maxWidth / width, (double)maxHeight / height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Scales down by averaging all the pixels under each new one, so small text stays recognizable.</summary>
    private static Pixels32 Shrink(byte[] pixels, int width, int height, int maxWidth, int maxHeight)
    {
        var (w, h) = ShrunkSize(width, height, maxWidth, maxHeight);
        var small = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            int top = (int)((long)y * height / h), bottom = Math.Max(top + 1, (int)((long)(y + 1) * height / h));
            for (var x = 0; x < w; x++)
            {
                int left = (int)((long)x * width / w), right = Math.Max(left + 1, (int)((long)(x + 1) * width / w));
                long b = 0, g = 0, r = 0;
                for (var sy = top; sy < bottom; sy++)
                {
                    var at = (sy * width + left) * 4;
                    for (var sx = left; sx < right; sx++, at += 4)
                    {
                        b += pixels[at];
                        g += pixels[at + 1];
                        r += pixels[at + 2];
                    }
                }
                var count = (bottom - top) * (right - left);
                var to = (y * w + x) * 4;
                small[to] = (byte)(b / count);
                small[to + 1] = (byte)(g / count);
                small[to + 2] = (byte)(r / count);
                small[to + 3] = 255;
            }
        }
        return new Pixels32(small, w, h);
    }

    /// <summary>
    /// The window's own icon, else its program's; null when there is none. Call it on the screen's thread; asking the
    /// program, which can be busy, is done on another.
    /// </summary>
    public static async Task<ImageSource?> IconOfAsync(IntPtr window, string exePath)
    {
        var (icon, ours) = await Task.Run(() => FindIcon(window, exePath));
        return icon == 0 ? null : ToImage(icon, destroy: ours);
    }

    private static readonly Dictionary<string, ImageSource?> ProgramIcons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icon in a program's file, read once; null when it has none.</summary>
    public static ImageSource? IconOf(string exePath)
    {
        if (ProgramIcons.TryGetValue(exePath, out var known)) return known;
        // The larger one looks right on the panel; ExtractIconEx gives only 32 pixels.
        return ProgramIcons[exePath] = PrivateExtractIcons(exePath, 0, 64, 64, out var icon, out _, 1, 0) is > 0 and < uint.MaxValue && icon != 0 ? ToImage(icon, destroy: true) : null;
    }

    private static (IntPtr Icon, bool Ours) FindIcon(IntPtr window, string exePath)
    {
        foreach (var kind in new[] { IconBig, IconSmall2, IconSmall })
            if (SendMessageTimeout(window, WmGetIcon, kind, 0, SmtoAbortIfHung, 100, out var icon) != 0 && icon != 0)
                return (icon, false);
        var classIcon = GetClassLongPtr(window, GclpHIcon);
        if (classIcon != 0) return (classIcon, false);
        return exePath.Length > 0 && ExtractIconEx(exePath, 0, out var own, 0, 1) is > 0 and < uint.MaxValue ? (own, true) : (0, false);
    }

    private static ImageSource? ToImage(IntPtr icon, bool destroy)
    {
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is COMException or ArgumentException or IOException)
        {
            return null; // the program closed its icon meanwhile
        }
        finally
        {
            if (destroy) DestroyIcon(icon);
        }
    }

    /// <summary>"Google Chrome" for chrome.exe; the file's name without ".exe" when the program does not say.</summary>
    public static string ProgramName(WindowInfo window, string exePath)
    {
        var name = "";
        try
        {
            if (exePath.Length > 0) name = FileVersionInfo.GetVersionInfo(exePath).FileDescription?.Trim() ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not readable: the file's name will do.
        }
        var file = Path.GetFileNameWithoutExtension(window.ExeName);
        return name.Length == 0 || name.Equals(window.ExeName, StringComparison.OrdinalIgnoreCase) ? file : name;
    }

    private const int WmGetIcon = 0x7F, IconSmall = 0, IconBig = 1, IconSmall2 = 2, GclpHIcon = -14;
    private const uint SmtoAbortIfHung = 2;

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PrivateExtractIconsW")]
    private static extern uint PrivateExtractIcons(string path, int index, int width, int height, out IntPtr icon, out uint id, uint count, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    private static extern uint ExtractIconEx(string path, int index, out IntPtr large, IntPtr small, uint count);
}
