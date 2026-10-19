using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.Views;

/// <summary>
/// The students' view of the built-in engine: the 1920×1080 picture, scaled to the window (1:1 when its content is
/// 1920×1080 screen pixels, which ShowBright sets up). Google Meet shares this window (Present now → A window).
/// Unlike the control panel it is never hidden from screen capture, since being shared is its purpose. It holds
/// nothing else: no desktop, no other window, no notifications.
/// <para>
/// It never stays minimized. Windows does not draw a minimized window, so Meet would keep showing the last picture
/// while the teacher turns slides and draws. Minimizing puts it behind the other windows instead: out of the way, and
/// still live in Meet. Its taskbar button brings it back to the front.
/// </para>
/// </summary>
public sealed class StudentOutputWindow : Window
{
    public const string WindowTitle = "ShowBright — students' view";

    private const int WM_SYSCOMMAND = 0x0112;
    private const long SC_MINIMIZE = 0xF020;

    private readonly Viewbox _host;

    /// <param name="corner">The camera in the picture, which can be moved with the mouse here too.</param>
    public StudentOutputWindow(FrameworkElement stage, CameraCornerViewModel corner)
    {
        Title = WindowTitle;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/ShowBright;component/Assets/ShowBright.ico"));
        Background = Brushes.Black;
        Width = 960;
        Height = 540;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // Meet lists windows that have a taskbar button.
        ShowInTaskbar = true;
        _host = new Viewbox { Stretch = Stretch.Uniform, Child = stage };
        Content = _host;
        _ = new CameraDrag(_host, () => corner);
        // The stage goes back to the engine (and keeps feeding the preview) when this window closes.
        Closed += (_, _) => _host.Child = null;
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>Meet shows a minimized window as a frozen picture.</summary>
    public bool IsMinimized => WindowState == WindowState.Minimized;

    /// <summary>The teacher minimized the window: it went behind the other windows and stays live.</summary>
    public event Action? PutBehind;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(Handle)?.AddHook(OnMessage);
    }

    /// <summary>The minimize button, the taskbar button and the window menu all ask for it with this message.</summary>
    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // The low four bits are used by Windows itself.
        if (message != WM_SYSCOMMAND || ((long)wParam & 0xFFF0) != SC_MINIMIZE) return IntPtr.Zero;
        handled = true;
        StepBehind();
        return IntPtr.Zero;
    }

    /// <summary>Show desktop (Win+D) and Win+M minimize windows without asking them: undo it right away.</summary>
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (IsMinimized) Dispatcher.BeginInvoke(DispatcherPriority.Send, () => { if (IsMinimized) StepBehind(); });
    }

    private void StepBehind()
    {
        WindowGeometry.PutBehindOthers(Handle);
        PutBehind?.Invoke();
    }
}
