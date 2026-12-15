using System.Windows;
using System.Windows.Interop;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.Services;

/// <summary>
/// Keeps ShowBright's own windows out of every screen capture (OBS, Google Meet, screenshots),
/// so a wrongly shared screen can never show the control panel. Windows 10 2004+ (WDA_EXCLUDEFROMCAPTURE).
/// </summary>
public static class CaptureGuard
{
    public static bool Enabled { get; set; } = true;

    public static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) => Apply(window);
    }

    public static void Apply(Window window)
    {
        // The drawing layer is what OBS captures for the ink; hiding it would black out the annotations. The
        // audience view is what Meet shares.
        if (window is Views.InkOverlayWindow or Views.StudentOutputWindow) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero) WindowGeometry.ExcludeFromCapture(handle, Enabled);
    }

    /// <summary>Hides all windows of ShowBright from now on, or shows them, also in those that are open.</summary>
    public static void Hide(bool hide)
    {
        Enabled = hide;
        foreach (Window window in Application.Current.Windows) Apply(window);
    }
}
