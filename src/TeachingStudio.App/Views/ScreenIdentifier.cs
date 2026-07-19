using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.Views;

/// <summary>Shows a large number in the middle of every screen for a few seconds, like Windows' Identify.</summary>
public static class ScreenIdentifier
{
    private static readonly List<Window> Open = [];

    public static void Show(IReadOnlyList<(int Number, MonitorInfo Monitor)> screens, double seconds = 3)
    {
        CloseAll();
        foreach (var (number, monitor) in screens)
        {
            var window = new IdentifyWindow(number, monitor);
            Open.Add(window);
            window.Show();
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            CloseAll();
        };
        timer.Start();
    }

    private static void CloseAll()
    {
        foreach (var window in Open.ToList()) window.Close();
        Open.Clear();
    }

    private sealed class IdentifyWindow : Window
    {
        private readonly MonitorInfo _monitor;

        public IdentifyWindow(int number, MonitorInfo monitor)
        {
            _monitor = monitor;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Opacity = 0; // shown once it sits in the middle of its screen
            Title = $"Screen {number}";

            var accent = (Brush)Application.Current.FindResource("AccentBrush");
            var muted = (Brush)Application.Current.FindResource("MutedBrush");
            var text = (Brush)Application.Current.FindResource("TextBrush");
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(new TextBlock
            {
                Text = number.ToString(), FontSize = 120, FontWeight = FontWeights.Bold, Foreground = text,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -16, 0, -8),
            });
            panel.Children.Add(new TextBlock
            {
                Text = monitor.Name, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = text,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            panel.Children.Add(new TextBlock
            {
                Text = $"{monitor.Bounds.Width} × {monitor.Bounds.Height} · {monitor.ScalePercent} %", FontSize = 14, Foreground = muted,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0),
            });
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x15, 0x19, 0x22)),
                BorderBrush = accent, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(28),
                Padding = new Thickness(56, 28, 56, 32), Child = panel, MinWidth = 300,
            };
            MouseDown += (_, _) => Close();
            CaptureGuard.Attach(this);
            ContentRendered += (_, _) =>
            {
                Center();
                // A screen with other scaling resizes the window as it arrives there: centre again afterwards.
                Dispatcher.BeginInvoke(() =>
                {
                    Center();
                    Opacity = 1;
                }, DispatcherPriority.ApplicationIdle);
            };
        }

        private void Center()
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || !GetWindowRect(handle, out var r)) return;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            var (cx, cy) = _monitor.Bounds.Center;
            SetWindowPos(handle, IntPtr.Zero, cx - w / 2, cy - h / 2, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
