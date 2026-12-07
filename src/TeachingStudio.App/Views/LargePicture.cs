using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.App.Views;

/// <summary>
/// The same picture as in the audience view, drawn larger than Full HD, for a stream or a recording in 1440p or 4K.
/// Texts, ink and windows are drawn in that size and not enlarged afterwards, so they are as sharp as they can be.
/// <para>
/// It is drawn in windows that nobody sees: Windows calls them cloaked, keeps drawing them and lets them be captured.
/// It draws nothing beyond the edge of a screen though, so a picture larger than the screen gets several windows.
/// </para>
/// </summary>
internal sealed class LargePicture
{
    private readonly List<Part> _parts = [];

    public LargePicture(FrameworkElement stage, int width, int height)
    {
        var screen = Screen();
        foreach (var part in Split(width, height, screen.Width, screen.Height))
        {
            var window = new Part(stage, part, new Size(width, height));
            window.Show();
            _parts.Add(window);
        }
        Source = PictureSource.Of([.. _parts.Select(p => new PicturePart(p.Handle, p.Place.X, p.Place.Y, p.Place.Width, p.Place.Height))]);
    }

    /// <summary>What the video is made from.</summary>
    public PictureSource Source { get; }

    public void Close()
    {
        foreach (var part in _parts) part.Close();
    }

    /// <summary>The largest screen: the fewer windows, the better.</summary>
    private static ScreenRect Screen() =>
        DisplayMonitors.GetAll().Select(m => m.Bounds).OrderByDescending(b => (long)b.Width * b.Height).FirstOrDefault(new ScreenRect(0, 0, 1920, 1080));

    /// <summary>Cuts a picture into equal parts that each fit on the screen, on even pixels.</summary>
    internal static IReadOnlyList<ScreenRect> Split(int width, int height, int screenWidth, int screenHeight)
    {
        var (columns, rows) = (Cut(width, screenWidth), Cut(height, screenHeight));
        return [.. rows.SelectMany(r => columns.Select(c => new ScreenRect(c.From, r.From, c.Length, r.Length)))];

        static List<(int From, int Length)> Cut(int length, int fits)
        {
            var count = (length + fits - 1) / Math.Max(1, fits);
            var cuts = Enumerable.Range(0, count + 1).Select(i => i == count ? length : (int)((long)length * i / count) & ~1).ToList();
            return [.. cuts.Zip(cuts.Skip(1), (from, to) => (from, to - from))];
        }
    }

    private sealed class Part : Window
    {
        public Part(FrameworkElement stage, ScreenRect place, Size picture)
        {
            Place = place;
            Title = "ShowBright: picture for the video";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            IsHitTestVisible = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = Brushes.Black;
            var (x, y) = (stage.Width / picture.Width, stage.Height / picture.Height);
            var brush = new VisualBrush(stage)
            {
                Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(place.X * x, place.Y * y, place.Width * x, place.Height * y),
            };
            var shown = new Rectangle { Fill = brush };
            RenderOptions.SetBitmapScalingMode(shown, BitmapScalingMode.HighQuality);
            Content = shown;
        }

        public ScreenRect Place { get; }
        public IntPtr Handle => new WindowInteropHelper(this).Handle;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            const int exStyle = -20, cloak = 13;
            const long toolWindow = 0x80, noActivate = 0x08000000, transparent = 0x20;
            SetWindowLongPtr(Handle, exStyle, (IntPtr)((long)GetWindowLongPtr(Handle, exStyle) | toolWindow | noActivate | transparent));
            var on = 1;
            _ = DwmSetWindowAttribute(Handle, cloak, ref on, sizeof(int));
            HwndSource.FromHwnd(Handle)?.AddHook(OnMessage);
            PutOnScreen();
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            PutOnScreen(); // a screen with other scaling changes the size as the window arrives
        }

        private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int displayChange = 0x007E, dpiChanged = 0x02E0;
            // Screens were added, removed or arranged differently.
            if (message is displayChange or dpiChanged) Dispatcher.BeginInvoke(PutOnScreen);
            return IntPtr.Zero;
        }

        private void PutOnScreen()
        {
            if (Handle == IntPtr.Zero) return;
            var screen = Screen();
            const uint noActivate = 0x10;
            SetWindowPos(Handle, 1 /* behind all others */, screen.X, screen.Y, Place.Width, Place.Height, noActivate);
        }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
