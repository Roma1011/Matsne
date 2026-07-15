using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.Views;

/// <summary>
/// Teaching Studio's drawing layer: one transparent window over the whole desktop, always on top. OBS captures it as
/// the annotation source and lays the part that covers each window over that window in every scene, so ink drawn on
/// the slide lands on the same spot of the slide for students.
/// <para>
/// It never takes the keyboard focus, so PowerPoint, the editor and a presentation clicker keep working while you
/// draw. While the pen is off every click passes through it; while the pen is on, clicks on Teaching Studio's own
/// windows and on the taskbar still pass through, so the drawing tools stay usable.
/// Unlike the control panel it is not hidden from screen capture: OBS has to see it.
/// </para>
/// </summary>
public sealed class InkOverlayWindow : Window
{
    /// <summary>
    /// Nearly invisible fill that makes the whole layer catch the mouse while drawing (Windows lets clicks through
    /// fully transparent pixels of a layered window). 1/255 black is not visible on the student output.
    /// </summary>
    private static readonly Brush CatchMouse = Frozen(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));

    /// <summary>Windows of the shell that stay clickable while drawing (taskbar, its overflow, Start and flyouts).</summary>
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "#32768",
    };

    private readonly WindowEnumerator _windows;
    private readonly InkCanvas _canvas;
    private readonly DispatcherTimer _hitTimer;
    private readonly Stack<InkChange> _undo = new();
    private readonly Stack<InkChange> _redo = new();
    private readonly int _processId = Environment.ProcessId;

    private IntPtr _handle;
    private bool _drawing;
    private bool _passThrough;
    private bool _replaying;
    private InkTool _tool = InkTool.Pen;
    private Color _color = Colors.Red;
    private double _width = 5;

    private sealed record InkChange(StrokeCollection Added, StrokeCollection Removed);

    public InkOverlayWindow(WindowEnumerator windows)
    {
        _windows = windows;
        Title = StudioDefaults.InkWindowTitle;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        // No hidden owner window (which ShowInTaskbar=false would add): OBS captures it like any top-level window.
        // WS_EX_NOACTIVATE without WS_EX_APPWINDOW keeps it off the taskbar and out of Alt+Tab anyway.
        ShowInTaskbar = true;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = false;

        _canvas = new InkCanvas
        {
            Background = Brushes.Transparent,
            EditingMode = InkCanvasEditingMode.None,
            Focusable = false,
            EraserShape = new EllipseStylusShape(18, 18),
        };
        _canvas.Strokes.StrokesChanged += OnStrokesChanged;
        Content = _canvas;
        ApplyTool();

        _hitTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        _hitTimer.Tick += (_, _) => UpdatePassThrough();

        SourceInitialized += OnSourceInitialized;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    /// <summary>Raised when strokes are added or removed (undo, redo and clear availability changed).</summary>
    public event Action? InkChanged;

    public IntPtr Handle => _handle;
    public bool HasInk => _canvas.Strokes.Count > 0;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Pen on: the layer catches the mouse and draws. Pen off: the ink stays, every click passes through.</summary>
    public bool IsDrawing
    {
        get => _drawing;
        set
        {
            if (_drawing == value) return;
            _drawing = value;
            if (value) _canvas.Visibility = Visibility.Visible;
            _canvas.Background = value ? CatchMouse : Brushes.Transparent;
            ApplyTool();
            if (value)
            {
                KeepOnTop();
                _hitTimer.Start();
                UpdatePassThrough();
            }
            else
            {
                _hitTimer.Stop();
                SetPassThrough(true);
            }
        }
    }

    /// <summary>Hides the ink from you and from the students without deleting it.</summary>
    public bool IsInkVisible
    {
        get => _canvas.Visibility == Visibility.Visible;
        set => _canvas.Visibility = value || _drawing ? Visibility.Visible : Visibility.Hidden;
    }

    public void SetPen(InkTool tool, Color color, double width)
    {
        _tool = tool;
        _color = color;
        _width = Math.Clamp(width, 1, 60);
        ApplyTool();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var change = _undo.Pop();
        Replay(add: change.Removed, remove: change.Added);
        _redo.Push(change);
        InkChanged?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var change = _redo.Pop();
        Replay(add: change.Added, remove: change.Removed);
        _undo.Push(change);
        InkChanged?.Invoke();
    }

    /// <summary>Removes all ink; one undo brings it back.</summary>
    public void Clear()
    {
        if (_canvas.Strokes.Count > 0) _canvas.Strokes.Clear();
    }

    // ------------------------------------------------------------------ window

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _handle = new WindowInteropHelper(this).Handle;
        var ex = (long)GetWindowLongPtr(_handle, GWL_EXSTYLE);
        ex = (ex | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT) & ~(WS_EX_APPWINDOW | WS_EX_TOOLWINDOW);
        SetWindowLongPtr(_handle, GWL_EXSTYLE, (IntPtr)ex);
        _passThrough = true;
        HwndSource.FromHwnd(_handle)?.AddHook(WndProc);
        // The control panel hides itself from capture; this layer must stay visible to OBS.
        WindowGeometry.ExcludeFromCapture(_handle, false);
        _windows.IncludeOwnLayer(_handle);
        PlaceOverDesktop();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        PlaceOverDesktop();
    }

    /// <summary>
    /// Only Teaching Studio's own shutdown closes the layer (it ignores this cancel); a stray close message from
    /// another tool would otherwise take the ink away from OBS for the rest of the lesson.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        e.Cancel = !AllowClose;
        base.OnClosing(e);
    }

    /// <summary>Lets <see cref="Window.Close"/> close the layer (tests); the app's shutdown closes it regardless.</summary>
    public bool AllowClose { get; set; }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _hitTimer.Stop();
        if (_handle != IntPtr.Zero) _windows.ForgetOwnLayer(_handle);
        base.OnClosed(e);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(PlaceOverDesktop);

    /// <summary>Covers every monitor, in physical pixels (the layer's screen position is what OBS crops by).</summary>
    private void PlaceOverDesktop()
    {
        if (_handle == IntPtr.Zero) return;
        var x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        SetWindowPos(_handle, HwndTopmost, x, y, w, h, SWP_NOACTIVATE);
    }

    private void KeepOnTop()
    {
        if (_handle != IntPtr.Zero) SetWindowPos(_handle, HwndTopmost, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            // Drawing never takes the focus from PowerPoint or the editor.
            handled = true;
            return (IntPtr)MA_NOACTIVATE;
        }
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------ pen

    private void ApplyTool()
    {
        var highlighter = _tool == InkTool.Highlighter;
        _canvas.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = _color,
            Width = highlighter ? _width * 4 : _width,
            Height = highlighter ? _width * 4 : _width,
            IsHighlighter = highlighter,
            StylusTip = highlighter ? StylusTip.Rectangle : StylusTip.Ellipse,
            FitToCurve = true,
            IgnorePressure = highlighter,
        };
        _canvas.EditingMode = !_drawing ? InkCanvasEditingMode.None
            : _tool == InkTool.Eraser ? InkCanvasEditingMode.EraseByStroke
            : InkCanvasEditingMode.Ink;
    }

    private void OnStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_replaying) return;
        _undo.Push(new InkChange(new StrokeCollection(e.Added), new StrokeCollection(e.Removed)));
        _redo.Clear();
        InkChanged?.Invoke();
    }

    private void Replay(StrokeCollection add, StrokeCollection remove)
    {
        _replaying = true;
        try
        {
            var gone = new StrokeCollection(remove.Where(_canvas.Strokes.Contains));
            if (gone.Count > 0) _canvas.Strokes.Remove(gone);
            var back = new StrokeCollection(add.Where(s => !_canvas.Strokes.Contains(s)));
            if (back.Count > 0) _canvas.Strokes.Add(back);
        }
        finally
        {
            _replaying = false;
        }
    }

    // ------------------------------------------------------------------ clicks through to Teaching Studio and the taskbar

    /// <summary>
    /// While the pen is on, the layer lets the mouse through wherever the window right under it belongs to Teaching
    /// Studio (control panel, Sources, Settings, their menus) or to the taskbar, and catches it everywhere else.
    /// It never switches during a stroke or a click.
    /// </summary>
    private void UpdatePassThrough()
    {
        if (!_drawing || _handle == IntPtr.Zero) return;
        if (IsDown(VK_LBUTTON) || IsDown(VK_RBUTTON) || IsDown(VK_MBUTTON)) return;
        if (!GetCursorPos(out var p)) return;
        var under = WindowUnder(p);
        SetPassThrough(under != IntPtr.Zero && (OwnedByThisApp(under) || ShellClasses.Contains(ClassOf(under))));
    }

    private void SetPassThrough(bool pass)
    {
        if (_handle == IntPtr.Zero || pass == _passThrough) return;
        var ex = (long)GetWindowLongPtr(_handle, GWL_EXSTYLE);
        ex = pass ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(_handle, GWL_EXSTYLE, (IntPtr)(ex | WS_EX_NOACTIVATE));
        _passThrough = pass;
    }

    /// <summary>The front-most window at a screen point, not counting this layer or other click-through windows.</summary>
    private IntPtr WindowUnder(POINT p)
    {
        var found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (h == _handle || !IsWindowVisible(h) || IsIconic(h)) return true;
            if (((long)GetWindowLongPtr(h, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0) return true;
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            if (!GetWindowRect(h, out var r) || p.X < r.Left || p.X >= r.Right || p.Y < r.Top || p.Y >= r.Bottom) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private bool OwnedByThisApp(IntPtr hWnd)
    {
        GetWindowThreadProcessId(hWnd, out var pid);
        return pid == _processId;
    }

    private static string ClassOf(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        return GetClassName(hWnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    // ------------------------------------------------------------------ Win32

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
    private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04;
    private const int DWMWA_CLOAKED = 14;
    private static readonly IntPtr HwndTopmost = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);
}
