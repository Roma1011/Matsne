using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.Views;

/// <summary>The whiteboard's window, as the students' picture needs it.</summary>
public interface IWhiteboard
{
    IntPtr Handle { get; }
    /// <summary>Where the board (without the buttons) is on the screen, in physical pixels; null while it is not open.</summary>
    ScreenRect? BoardOnScreen { get; }
}

/// <summary>
/// The whiteboard the teacher draws on. Students see only the board, drawn straight into their picture; the buttons
/// above it are the teacher's alone. The ink is the pen's usual drawing layer, on a page of its own, so what is drawn
/// here never lies over the slides, and is still here when the board is opened again.
/// </summary>
public sealed class WhiteboardWindow : Window, IWhiteboard
{
    public const string WindowTitle = "Teaching Studio — whiteboard";
    public static readonly Color White = Color.FromRgb(0xFF, 0xFF, 0xFF);
    public static readonly Color Dark = Color.FromRgb(0x12, 0x18, 0x24);

    private readonly Border _board;
    private readonly Button _white, _dark;
    private bool _allowClose;

    public WhiteboardWindow()
    {
        Title = WindowTitle;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/TeachingStudio;component/Assets/TeachingStudio.ico"));
        Style = (Style)Application.Current.FindResource("StudioWindow");
        Width = 1100;
        Height = 700;
        MinWidth = 640;
        MinHeight = 420;
        // Opened over the slides while PowerPoint keeps the keyboard.
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CaptureGuard.Attach(this);

        _white = ToolButton("White", () => PaperChosen?.Invoke(false));
        _dark = ToolButton("Dark", () => PaperChosen?.Invoke(true));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _white, _dark, ToolButton("Clear", () => ClearRequested?.Invoke()) } };
        var back = ToolButton("Close whiteboard", Close);
        back.Style = (Style)FindResource("AccentToolButton");
        var hint = new TextBlock
        {
            Text = "Students see only the board below.", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
            Style = (Style)FindResource("Muted"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        };
        var strip = new DockPanel { Margin = new Thickness(4, 7, 10, 7), LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Left);
        DockPanel.SetDock(back, Dock.Right);
        strip.Children.Add(buttons);
        strip.Children.Add(back);
        strip.Children.Add(hint);

        _board = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var room = new Grid { Background = Brushes.Black, Children = { _board } };
        room.SizeChanged += (_, e) =>
        {
            // The board has the shape of the students' picture.
            var width = Math.Min(e.NewSize.Width, e.NewSize.Height * 16 / 9);
            _board.Width = width;
            _board.Height = width * 9 / 16;
        };
        _board.SizeChanged += (_, _) => BoardMoved?.Invoke();
        LocationChanged += (_, _) => BoardMoved?.Invoke();
        // A minimized board has no place on the screen to take the ink from: minimizing it closes it.
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Dispatcher.BeginInvoke(() => Dismissed?.Invoke()); };
        var layout = new DockPanel();
        DockPanel.SetDock(strip, Dock.Top);
        layout.Children.Add(strip);
        layout.Children.Add(room);
        Content = layout;
    }

    /// <summary>White (false) or dark (true) paper was chosen on the board.</summary>
    public event Action<bool>? PaperChosen;
    public event Action? ClearRequested;
    /// <summary>The window was dragged or resized.</summary>
    public event Action? BoardMoved;
    /// <summary>The teacher closed the board; it only hides, so its ink and place are kept.</summary>
    public event Action? Dismissed;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public ScreenRect? BoardOnScreen
    {
        get
        {
            if (!IsVisible || WindowState == WindowState.Minimized || _board.ActualWidth < 1 || PresentationSource.FromVisual(_board) is null) return null;
            var a = _board.PointToScreen(new Point(0, 0));
            var b = _board.PointToScreen(new Point(_board.ActualWidth, _board.ActualHeight));
            return new ScreenRect((int)Math.Round(a.X), (int)Math.Round(a.Y), (int)Math.Round(b.X - a.X), (int)Math.Round(b.Y - a.Y));
        }
    }

    public void SetPaper(bool dark)
    {
        _board.Background = new SolidColorBrush(dark ? Dark : White);
        foreach (var (button, active) in new[] { (_white, !dark), (_dark, dark) })
            button.Style = (Style)FindResource(active ? "AccentToolButton" : "ToolButton");
    }

    /// <summary>
    /// Opens the board in front of the other windows without taking the keyboard. The first time it lies over
    /// <paramref name="over"/> (the window students saw until now), as large as the screen allows; later, where it was.
    /// </summary>
    public void Open(ScreenRect? over)
    {
        var first = Handle == IntPtr.Zero;
        if (first && over is { } o) Place(o);
        Show();
        if (IsIconic(Handle)) ShowWindow(Handle, SW_SHOWNOACTIVATE); // it was minimized when it was closed
        if (first && over is { } again) Place(again); // a screen with other scaling resized it as it arrived
        BringToFront();
    }

    /// <summary>In front of the other windows, without taking the keyboard from the one that has it.</summary>
    public void BringToFront()
    {
        if (!IsVisible) return;
        // Windows ignores a plain "to the top" from an app in the background.
        foreach (var place in new[] { HwndTopmost, HwndNotTopmost })
            SetWindowPos(Handle, place, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void Place(ScreenRect over)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var monitors = DisplayMonitors.GetAll();
        var monitor = monitors.FirstOrDefault(m => m.Bounds.Contains(over.Center)) ?? monitors.FirstOrDefault(m => m.IsPrimary);
        if (monitor is null) return;
        var area = monitor.WorkArea;
        var scale = monitor.Dpi / 96.0;
        // The buttons and the title bar above the board, and the window's borders.
        var (frameW, frameH) = ((int)(16 * scale), (int)(88 * scale));
        var width = Math.Min(Math.Max(over.Width, (int)(960 * scale)), Math.Min(area.Width - frameW, (area.Height - frameH) * 16 / 9));
        var (w, h) = (width + frameW, width * 9 / 16 + frameH);
        var x = Math.Clamp(over.Center.X - w / 2, area.X, Math.Max(area.X, area.Right - w));
        var y = Math.Clamp(over.Center.Y - h / 2, area.Y, Math.Max(area.Y, area.Bottom - h));
        SetWindowPos(handle, IntPtr.Zero, x, y, w, h, SWP_NOACTIVATE | SWP_NOZORDER);
    }

    /// <summary>Closes for good (Teaching Studio ends).</summary>
    public void CloseForGood()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_allowClose) return;
        e.Cancel = true;
        // Hiding during Close is not allowed: afterwards.
        Dispatcher.BeginInvoke(() => Dismissed?.Invoke());
    }

    private Button ToolButton(string text, Action click)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("ToolButton"), Focusable = false };
        button.Click += (_, _) => click();
        return button;
    }

    private static readonly IntPtr HwndTopmost = new(-1), HwndNotTopmost = new(-2);
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    private const int SW_SHOWNOACTIVATE = 4;

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
