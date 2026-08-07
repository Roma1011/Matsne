using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TeachingStudio.App.Views;

/// <summary>
/// The students' view of the built-in engine: the 1920×1080 picture, scaled to the window (1:1 when its content is
/// 1920×1080 screen pixels, which Teaching Studio sets up). Google Meet shares this window (Present now → A window).
/// Unlike the control panel it is never hidden from screen capture, since being shared is its purpose. It holds
/// nothing else: no desktop, no other window, no notifications.
/// </summary>
public sealed class StudentOutputWindow : Window
{
    public const string WindowTitle = "Teaching Studio — students' view";

    private readonly Viewbox _host;

    public StudentOutputWindow(FrameworkElement stage)
    {
        Title = WindowTitle;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/TeachingStudio;component/Assets/TeachingStudio.ico"));
        Background = Brushes.Black;
        Width = 960;
        Height = 540;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // Meet lists windows that have a taskbar button.
        ShowInTaskbar = true;
        _host = new Viewbox { Stretch = Stretch.Uniform, Child = stage };
        Content = _host;
        // The stage goes back to the engine (and keeps feeding the preview) when this window closes.
        Closed += (_, _) => _host.Child = null;
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>Meet shows a minimized window as a frozen picture.</summary>
    public bool IsMinimized => WindowState == WindowState.Minimized;
}
