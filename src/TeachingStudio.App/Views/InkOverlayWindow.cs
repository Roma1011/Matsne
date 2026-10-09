using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;
using ShapePath = System.Windows.Shapes.Path;

namespace TeachingStudio.App.Views;

/// <summary>Pages of ink: over the windows of the screen, or on the whiteboard.</summary>
public enum InkPage { Screen, Whiteboard /* and further pages of the whiteboard: Whiteboard + 1, + 2, … */ }

/// <summary>
/// Teaching Studio's drawing layer: one transparent window over the whole desktop, always on top. OBS captures it as
/// the annotation source and lays the part that covers each window over that window in every scene, so ink drawn on
/// the slide lands on the same spot of the slide for students.
/// <para>
/// It never takes the keyboard focus, so PowerPoint, the editor and a presentation clicker keep working while you
/// draw. While the pen is off every click passes through it; while the pen is on, clicks on Teaching Studio's own
/// windows and on the taskbar still pass through, so the drawing tools stay usable. The mouse wheel always goes to the
/// window under the mouse: it turns slides and scrolls pages while the pen is on.
/// Unlike the control panel it is not hidden from screen capture: OBS has to see it.
/// </para>
/// <para>
/// Only while text is being typed does the layer take the keyboard; it gives it back to the window that had it.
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

    /// <summary>Colour of the selection frame and handles around a selected shape.</summary>
    private static readonly Brush SelectionBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)));

    private readonly WindowEnumerator _windows;
    private readonly InkCanvas _canvas;
    /// <summary>The shape while it is being dragged out; it becomes a stroke when the mouse is released.</summary>
    private readonly ShapePath _preview;
    /// <summary>Dashed frame and handles of the selected shape, drawn above the ink.</summary>
    private readonly ShapePath _selectionFrame;
    private readonly ShapePath _selectionHandles;
    /// <summary>Strokes drawn with a shape tool and what they are; a stroke keeps its entry through undo and redo.</summary>
    private readonly Dictionary<Stroke, ShapeState> _shapes = [];
    private readonly DispatcherTimer _hitTimer;
    /// <summary>Runs while the layer is open for the wheel: first until the window below is ready, then until it closes.</summary>
    private readonly DispatcherTimer _wheelTimer;
    /// <summary>Wheel turns that wait until the window below is ready for them.</summary>
    private readonly List<(uint Action, int Delta)> _wheelWaiting = [];
    /// <summary>What can be undone and redone on the page that is shown.</summary>
    private Stack<InkChange> _undo = new();
    private Stack<InkChange> _redo = new();
    private InkPage _page = InkPage.Screen;
    private readonly Dictionary<InkPage, (StrokeCollection Strokes, Stack<InkChange> Undo, Stack<InkChange> Redo)> _otherPages = [];
    /// <summary>The box text is typed in, on a canvas of its own above the ink.</summary>
    private readonly TextBox _editor;
    private TextStroke? _editedText;
    private IntPtr _keyboardBefore;
    /// <summary>The text being dragged to another place, and where it was.</summary>
    private TextStroke? _movedText;
    private Point _movedFrom;
    /// <summary>Strokes that wait for the pause after which they disappear, and those that are disappearing now.</summary>
    private readonly List<Stroke> _fadeWaiting = [];
    /// <summary>Strokes drawn with disappearing ink: they go away again when undo or redo brings them back.</summary>
    private readonly HashSet<Stroke> _temporary = [];
    private readonly List<(Stroke Stroke, Color Color, DateTime Start)> _fadingAway = [];
    private readonly DispatcherTimer _fadeTimer;
    private DateTime _lastStroke;
    private readonly int _processId = Environment.ProcessId;
    /// <summary>Kept in a field: Windows calls it for as long as the hook is set.</summary>
    private readonly MouseHookProc _onMouse;
    private IntPtr _mouseHook;

    private IntPtr _handle;
    private bool _drawing;
    private bool _passThrough;
    private bool _replaying;
    private InkTool _tool = InkTool.Pen;
    private Color _color = Colors.Red;
    private double _width = 5;
    /// <summary>The selected shape: its handles move and resize it until a click elsewhere, Esc or another tool.</summary>
    private Stroke? _selected;
    private ShapeDrag _drag;
    private Stroke? _dragStroke;
    private ShapeState? _dragBefore;
    private Point _dragFrom;
    private int _dragHandle;
    private Vector _dragGrab;

    private enum ShapeDrag { None, Draw, Move, Resize }

    /// <summary>A shape as drawn: dragged from A to B (a line or arrow runs from A to B, the tip at B).</summary>
    private sealed record ShapeState(InkTool Tool, Point A, Point B, Color Color, double Width);

    /// <summary>Strokes added and removed, or one shape changed (moved, resized, recoloured) from Before to After.</summary>
    private sealed record InkChange(
        StrokeCollection Added, StrokeCollection Removed, Stroke? Edited = null, ShapeState? Before = null, ShapeState? After = null);

    public InkOverlayWindow(WindowEnumerator windows)
    {
        _windows = windows;
        _onMouse = OnMouse;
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
        _canvas.Cursor = Cursors.Cross;
        _canvas.PreviewMouseLeftButtonDown += OnShapeMouseDown;
        _canvas.PreviewMouseMove += OnShapeMouseMove;
        _canvas.PreviewMouseLeftButtonUp += OnShapeMouseUp;
        _canvas.LostMouseCapture += (_, _) => EndDrag();

        _preview = new ShapePath
        {
            Visibility = Visibility.Collapsed,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        };
        _selectionFrame = new ShapePath
        {
            Visibility = Visibility.Collapsed, Stroke = SelectionBrush, StrokeThickness = 1.25, StrokeDashArray = new DoubleCollection { 4, 3 },
        };
        _selectionHandles = new ShapePath
        {
            Visibility = Visibility.Collapsed, Fill = Brushes.White, Stroke = SelectionBrush, StrokeThickness = 1.5,
        };
        // Above the ink (InkCanvas draws its strokes over its own children), never in the way of the mouse.
        var overlay = new Canvas { IsHitTestVisible = false, Children = { _preview, _selectionFrame, _selectionHandles } };
        _editor = new TextBox
        {
            Visibility = Visibility.Collapsed, AcceptsReturn = true, Background = CatchMouse, Padding = new Thickness(0), MinWidth = 12,
            FontFamily = TextStroke.Family, FontWeight = TextStroke.Weight, Template = BareTextBox(),
            ContextMenu = null, // it would take the keyboard, and that finishes the text
        };
        _editor.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() => { if (!_editor.IsKeyboardFocused) EndText(); });
        _editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            EndText();
        };
        Content = new Grid { Children = { _canvas, overlay, new Canvas { Children = { _editor } } } };
        ApplyTool();
        _fadeTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(33) };
        _fadeTimer.Tick += (_, _) => StepFade();

        _hitTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        _hitTimer.Tick += (_, _) => UpdatePassThrough();
        _wheelTimer = new DispatcherTimer(DispatcherPriority.Input);
        _wheelTimer.Tick += (_, _) => OnWheelTimer();

        SourceInitialized += OnSourceInitialized;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    /// <summary>Raised when strokes are added or removed (undo, redo and clear availability changed).</summary>
    public event Action? InkChanged;

    public IntPtr Handle => _handle;

    /// <summary>The ink and the shape being drawn, as one visual: the built-in engine draws it into the students' view.</summary>
    public Visual? InkVisual => _handle == IntPtr.Zero ? null : Content as Visual;

    /// <summary>
    /// The part of the drawing layer that lies over a screen rectangle (physical pixels), in the layer's own
    /// coordinates; null while the layer is not on screen.
    /// </summary>
    public Rect? ScreenToInk(ScreenRect rect)
    {
        if (_handle == IntPtr.Zero || Content is not UIElement content || PresentationSource.FromVisual(content) is null) return null;
        try
        {
            var topLeft = content.PointFromScreen(new Point(rect.X, rect.Y));
            var bottomRight = content.PointFromScreen(new Point(rect.X + rect.Width, rect.Y + rect.Height));
            return new Rect(topLeft, bottomRight);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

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
            if (!value)
            {
                EndText();
                EndDrag();
                Deselect();
            }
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
                StopWheel();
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

    /// <summary>
    /// Sets the tool, colour and width. With a shape selected (just drawn or clicked), a new colour or width also
    /// changes that shape, as in Snipping Tool; another tool lets go of it.
    /// </summary>
    public void SetPen(InkTool tool, Color color, double width)
    {
        EndText();
        var toolChanged = tool != _tool;
        _tool = tool;
        _color = color;
        _width = Math.Clamp(width, 1, 60);
        if (toolChanged)
        {
            EndDrag();
            Deselect();
        }
        else if (_selected is { } stroke && _shapes.TryGetValue(stroke, out var before))
        {
            var after = before with { Color = color, Width = _width };
            if (after != before)
            {
                ApplyShape(stroke, after);
                Remember(stroke, before, after);
            }
        }
        ApplyTool();
    }

    /// <summary>The tool draws shapes (rectangle, ellipse, line, arrow) by dragging.</summary>
    public static bool IsShapeTool(InkTool tool) => tool is InkTool.Rectangle or InkTool.Ellipse or InkTool.Line or InkTool.Arrow;

    /// <summary>A shape is selected (it shows its frame and handles).</summary>
    public bool HasSelectedShape => _selected is not null;

    /// <summary>Raised when a shape gets selected or lets go (Delete works only while one is selected).</summary>
    public event Action? ShapeSelectionChanged;

    /// <summary>Lets go of the selected shape (Esc).</summary>
    public void ClearSelection() => Deselect();

    /// <summary>Deletes the selected shape (Delete); Ctrl+Z brings it back.</summary>
    public void DeleteSelectedShape()
    {
        if (_selected is not { } stroke) return;
        EndDrag();
        Deselect();
        if (_canvas.Strokes.Contains(stroke)) _canvas.Strokes.Remove(stroke);
    }

    public void Undo()
    {
        EndText();
        if (_undo.Count == 0) return;
        EndDrag();
        var change = _undo.Pop();
        if (change.Edited is { } shape && change.Before is { } before) ApplyShape(shape, before);
        else Replay(add: change.Removed, remove: change.Added);
        _redo.Push(change);
        InkChanged?.Invoke();
    }

    public void Redo()
    {
        EndText();
        if (_redo.Count == 0) return;
        EndDrag();
        var change = _redo.Pop();
        if (change.Edited is { } shape && change.After is { } after) ApplyShape(shape, after);
        else Replay(add: change.Added, remove: change.Removed);
        _undo.Push(change);
        InkChanged?.Invoke();
    }

    /// <summary>Removes all ink; one undo brings it back.</summary>
    public void Clear()
    {
        EndText(keep: false);
        EndDrag();
        if (_canvas.Strokes.Count > 0) _canvas.Strokes.Clear();
    }

    /// <summary>
    /// Shows another page of ink: the whiteboard has one of its own, with its own undo. The page that was shown is
    /// kept as it is.
    /// </summary>
    public InkPage Page
    {
        get => _page;
        set
        {
            if (_page == value) return;
            EndText();
            EndDrag();
            Deselect();
            FinishFading();
            _otherPages[_page] = (_canvas.Strokes, _undo, _redo);
            _page = value;
            if (!_otherPages.Remove(value, out var next)) next = ([], new(), new());
            _canvas.Strokes.StrokesChanged -= OnStrokesChanged;
            _canvas.Strokes = next.Strokes;
            _canvas.Strokes.StrokesChanged += OnStrokesChanged;
            (_undo, _redo) = (next.Undo, next.Redo);
            InkChanged?.Invoke();
        }
    }

    /// <summary>
    /// Takes the page's ink along when what it was drawn on moved from one place of the layer to another (the
    /// whiteboard's window was dragged or resized). Undo and redo keep working at the new place.
    /// </summary>
    public void MoveInk(Rect from, Rect to)
    {
        if (from.Width <= 0 || to.Width <= 0) return;
        EndText();
        EndDrag();
        var scale = to.Width / from.Width;
        var matrix = new Matrix(scale, 0, 0, scale, to.X - from.X * scale, to.Y - from.Y * scale);
        if (matrix.IsIdentity) return;

        var changes = _undo.Concat(_redo).ToList();
        var strokes = _canvas.Strokes.Concat(changes.SelectMany(c => c.Added.Concat(c.Removed))).ToHashSet();
        foreach (var stroke in strokes)
        {
            if (_shapes.TryGetValue(stroke, out var shape)) ApplyShape(stroke, Moved(shape)!);
            else stroke.Transform(matrix, applyToStylusTip: scale != 1);
        }
        _undo = MovedStack(_undo);
        _redo = MovedStack(_redo);

        ShapeState? Moved(ShapeState? s) => s is null ? null : s with { A = matrix.Transform(s.A), B = matrix.Transform(s.B), Width = s.Width * scale };
        Stack<InkChange> MovedStack(Stack<InkChange> stack) => new(stack.Reverse().Select(c => c with { Before = Moved(c.Before), After = Moved(c.After) }));
    }

    /// <summary>What is drawn over a window disappears by itself after a pause. Text and the whiteboard stay.</summary>
    public bool Fades { get; set; }

    /// <summary>How long the pause is.</summary>
    public TimeSpan FadeAfter { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// A window of Teaching Studio that is drawn on (the whiteboard's board) instead of clicked through: asked with
    /// the window and the screen point.
    /// </summary>
    public Func<IntPtr, int, int, bool>? IsDrawnOn { get; set; }

    /// <summary>The front-most window at a screen point, not counting this layer.</summary>
    public IntPtr WindowAt(int x, int y) => WindowUnder(new POINT { X = x, Y = y });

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
        _fadeTimer.Stop();
        StopWheel();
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

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL)
        {
            handled = true;
            PassWheelOn(msg, (short)((long)wParam >> 16));
            return IntPtr.Zero;
        }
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
            : IsShapeTool(_tool) || _tool == InkTool.Text ? InkCanvasEditingMode.None
            : InkCanvasEditingMode.Ink;
        // Shapes show a crosshair, and resize or move arrows over the handles and the selected shape.
        _canvas.UseCustomCursor = _drawing && (IsShapeTool(_tool) || _tool == InkTool.Text);
        if (_tool == InkTool.Text) _canvas.Cursor = Cursors.IBeam;
    }

    private void OnStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_selected is not null && e.Removed.Contains(_selected)) Deselect();
        if (_replaying) return;
        _undo.Push(new InkChange(new StrokeCollection(e.Added), new StrokeCollection(e.Removed)));
        _redo.Clear();
        if (Fades && _page == InkPage.Screen) LetFade(e.Added.Where(s => s is not TextStroke).ToList());
        InkChanged?.Invoke();
    }

    // ------------------------------------------------------------------ ink that disappears by itself

    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(600);

    private void LetFade(List<Stroke> strokes)
    {
        if (strokes.Count == 0) return;
        _temporary.UnionWith(strokes);
        _fadeWaiting.AddRange(strokes.Except(_fadeWaiting));
        _lastStroke = DateTime.UtcNow;
        _fadeTimer.Start();
    }

    /// <summary>
    /// All strokes disappear together, once nothing has been drawn for a while: the first letters of a word stay
    /// until the last one is written.
    /// </summary>
    private void StepFade()
    {
        var now = DateTime.UtcNow;
        if (_canvas.IsMouseCaptureWithin || _canvas.IsStylusCaptureWithin || _drag != ShapeDrag.None || _selected is not null) _lastStroke = now;
        if (_fadeWaiting.Count > 0 && now - _lastStroke >= FadeAfter)
        {
            _fadingAway.AddRange(_fadeWaiting.Where(_canvas.Strokes.Contains).Select(s => (s, s.DrawingAttributes.Color, now)));
            _fadeWaiting.Clear();
        }
        if (_fadingAway.Count > 0)
        {
            foreach (var (stroke, color, start) in _fadingAway)
            {
                var left = Math.Clamp(1 - (now - start) / FadeTime, 0, 1);
                stroke.DrawingAttributes.Color = Color.FromArgb((byte)(color.A * left), color.R, color.G, color.B);
            }
            var gone = _fadingAway.Where(f => now - f.Start >= FadeTime).ToList();
            if (gone.Count > 0)
            {
                _fadingAway.RemoveAll(gone.Contains);
                Forget(gone.Select(g => g.Stroke));
            }
        }
        if (_fadeWaiting.Count == 0 && _fadingAway.Count == 0) _fadeTimer.Stop();
    }

    /// <summary>Lets what is waiting or disappearing go at once (the page changes).</summary>
    private void FinishFading()
    {
        Forget(_fadeWaiting.Concat(_fadingAway.Select(f => f.Stroke)).ToList());
        _fadeWaiting.Clear();
        _fadingAway.Clear();
        _fadeTimer.Stop();
    }

    /// <summary>Removes strokes for good: Ctrl+Z does not bring back what was meant to disappear.</summary>
    private void Forget(IEnumerable<Stroke> strokes)
    {
        var gone = strokes.ToHashSet();
        if (gone.Count == 0) return;
        Replay(add: [], remove: new StrokeCollection(gone));
        foreach (var stroke in gone) _shapes.Remove(stroke);
        _temporary.ExceptWith(gone);
        _undo = Without(_undo, gone);
        _redo = Without(_redo, gone);
        InkChanged?.Invoke();
    }

    private static Stack<InkChange> Without(Stack<InkChange> changes, HashSet<Stroke> gone)
    {
        var kept = new Stack<InkChange>();
        foreach (var change in changes.Reverse())
        {
            if (change.Edited is { } edited)
            {
                if (!gone.Contains(edited)) kept.Push(change);
                continue;
            }
            var added = new StrokeCollection(change.Added.Where(s => !gone.Contains(s)));
            var removed = new StrokeCollection(change.Removed.Where(s => !gone.Contains(s)));
            if (added.Count + removed.Count > 0) kept.Push(new InkChange(added, removed));
        }
        return kept;
    }

    // ------------------------------------------------------------------ text

    /// <summary>Text is being typed (Esc ends it; Ctrl+Z and Ctrl+Y belong to the text meanwhile).</summary>
    public bool IsTyping => _editor.Visibility == Visibility.Visible;

    /// <summary>Raised when typing starts or ends.</summary>
    public event Action? TypingChanged;

    /// <summary>The text box, for tests.</summary>
    public TextBox TextEditor => _editor;

    /// <summary>
    /// Starts typing at a point of the layer, or on the text that is already there. The layer takes the keyboard
    /// until the text is finished: Esc, a click elsewhere, another tool or another window.
    /// </summary>
    public void BeginText(Point at)
    {
        EndText();
        var existing = TextAt(at);
        _editedText = existing;
        var size = existing?.FontSize ?? TextStroke.SizeFor(_width);
        var color = existing?.DrawingAttributes.Color ?? _color;
        var top = existing?.At ?? new Point(at.X, at.Y - size * 0.66);
        _editor.FontSize = size;
        _editor.Foreground = _editor.CaretBrush = Frozen(new SolidColorBrush(color));
        _editor.Text = existing?.Text ?? "";
        _editor.IsUndoEnabled = false; // what the box held before is not undone into this text
        _editor.IsUndoEnabled = true;
        _editor.CaretIndex = _editor.Text.Length;
        Canvas.SetLeft(_editor, top.X);
        Canvas.SetTop(_editor, top.Y);
        _editor.Visibility = Visibility.Visible;
        if (existing is not null) existing.DrawingAttributes.Color = Colors.Transparent; // the box shows it meanwhile
        TakeKeyboard();
        TypingChanged?.Invoke();
    }

    /// <summary>Puts the typed text on the layer (or drops it) and gives the keyboard back.</summary>
    public void EndText(bool keep = true)
    {
        if (!IsTyping) return;
        var text = _editor.Text.TrimEnd();
        var at = new Point(Canvas.GetLeft(_editor), Canvas.GetTop(_editor));
        if (_editor.IsLoaded && _editor.GetRectFromCharacterIndex(0) is { IsEmpty: false } first && !double.IsInfinity(first.X))
            at += new Vector(first.X, first.Y); // where the first letter really is inside the box
        var color = ((SolidColorBrush)_editor.Foreground).Color;
        var edited = _editedText;
        _editedText = null;
        _editor.Visibility = Visibility.Collapsed;
        if (edited is not null)
        {
            edited.DrawingAttributes.Color = color;
            at = edited.At;
        }
        if (keep && text != edited?.Text)
        {
            var stroke = text.Length == 0 ? null : TextStroke.Create(text, at, _editor.FontSize, color, VisualTreeHelper.GetDpi(_canvas).PixelsPerDip);
            if (edited is not null && _canvas.Strokes.Contains(edited))
            {
                if (stroke is null) _canvas.Strokes.Remove(edited);
                else _canvas.Strokes.Replace(edited, [stroke]);
            }
            else if (stroke is not null) _canvas.Strokes.Add(stroke);
        }
        GiveKeyboardBack();
        TypingChanged?.Invoke();
    }

    private TextStroke? TextAt(Point at) => _canvas.Strokes.OfType<TextStroke>().LastOrDefault(t =>
    {
        var bounds = t.GetBounds();
        bounds.Inflate(6, 2);
        return bounds.Contains(at);
    });

    /// <summary>A press on a text: dragging moves it, a click alone opens it for typing. Elsewhere: new text.</summary>
    private void OnTextMouseDown(Point at)
    {
        var wasTyping = IsTyping;
        EndText();
        if (TextAt(at) is { } text)
        {
            _movedText = text;
            _movedFrom = text.At;
            _dragFrom = at;
            _canvas.CaptureMouse();
        }
        else if (!wasTyping) BeginText(at); // the click that finishes one text does not start the next
    }

    private void MoveText(Point at)
    {
        if (_movedText is not { } text) return;
        var by = _movedFrom + (at - _dragFrom) - text.At;
        var move = Matrix.Identity;
        move.Translate(by.X, by.Y);
        text.Transform(move, applyToStylusTip: false);
    }

    private void EndMoveText(Point? at)
    {
        if (_movedText is not { } text) return;
        _movedText = null;
        if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
        var to = text.At;
        var clicked = (to - _movedFrom).Length < 4;
        // Back first: the move is remembered as one change, so one Ctrl+Z undoes it.
        var back = Matrix.Identity;
        back.Translate(_movedFrom.X - to.X, _movedFrom.Y - to.Y);
        text.Transform(back, applyToStylusTip: false);
        if (!_canvas.Strokes.Contains(text)) return;
        if (!clicked) _canvas.Strokes.Replace(text, [text.MovedTo(to)]);
        else if (at is { } point) BeginText(point);
    }

    private void TakeKeyboard()
    {
        if (_handle == IntPtr.Zero) return;
        _keyboardBefore = GetForegroundWindow();
        var ex = (long)GetWindowLongPtr(_handle, GWL_EXSTYLE);
        SetWindowLongPtr(_handle, GWL_EXSTYLE, (IntPtr)(ex & ~WS_EX_NOACTIVATE));
        Activate();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!IsTyping) return;
            _editor.Focus();
            Keyboard.Focus(_editor);
        });
    }

    private void GiveKeyboardBack()
    {
        if (_handle == IntPtr.Zero) return;
        var ex = (long)GetWindowLongPtr(_handle, GWL_EXSTYLE);
        SetWindowLongPtr(_handle, GWL_EXSTYLE, (IntPtr)(ex | WS_EX_NOACTIVATE));
        // Not when the teacher has gone to another window already.
        if (GetForegroundWindow() == _handle && _keyboardBefore != IntPtr.Zero && _keyboardBefore != _handle) SetForegroundWindow(_keyboardBefore);
        _keyboardBefore = IntPtr.Zero;
    }

    /// <summary>A text box that is nothing but its text: no frame, no background of the theme.</summary>
    private static ControlTemplate BareTextBox()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetBinding(BackgroundProperty, new System.Windows.Data.Binding(nameof(Background)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        return new ControlTemplate(typeof(TextBox)) { VisualTree = host };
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
            LetFade(back.Where(_temporary.Contains).ToList());
        }
        finally
        {
            _replaying = false;
        }
    }

    // ------------------------------------------------------------------ shapes

    private const double HandleRadius = 5.5;
    /// <summary>How close the mouse has to be to a handle to grab it.</summary>
    private const double HandleReach = 11;

    private void OnShapeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_drawing && _tool == InkTool.Text)
        {
            e.Handled = true;
            OnTextMouseDown(e.GetPosition(_canvas));
            return;
        }
        if (!_drawing || !IsShapeTool(_tool) || _drag != ShapeDrag.None) return;
        e.Handled = true;
        var at = e.GetPosition(_canvas);
        _dragFrom = at;

        if (_selected is { } selected && _shapes.TryGetValue(selected, out var state))
        {
            var handle = HandleAt(state, at);
            if (handle >= 0)
            {
                // The grab offset keeps the shape's corner exactly where it was relative to the mouse.
                BeginDrag(ShapeDrag.Resize, selected, state, handle, HandlePoints(state)[handle] - at);
                return;
            }
            if (IsOnShape(selected, state, at, inside: true))
            {
                BeginDrag(ShapeDrag.Move, selected, state);
                return;
            }
        }

        Deselect();
        // Pressing on the line of another shape selects it; dragging right away moves it.
        var hit = _canvas.Strokes.LastOrDefault(s => _shapes.TryGetValue(s, out var st) && IsOnShape(s, st, at, inside: false));
        if (hit is not null)
        {
            Select(hit);
            BeginDrag(ShapeDrag.Move, hit, _shapes[hit]);
            return;
        }

        _preview.Stroke = new SolidColorBrush(_color);
        _preview.StrokeThickness = _width;
        _preview.Data = null;
        _preview.Visibility = Visibility.Visible;
        BeginDrag(ShapeDrag.Draw, null, null);
    }

    private void OnShapeMouseMove(object sender, MouseEventArgs e)
    {
        if (_drawing && _tool == InkTool.Text)
        {
            var over = e.GetPosition(_canvas);
            if (_movedText is not null) MoveText(over);
            else _canvas.Cursor = TextAt(over) is null ? Cursors.IBeam : Cursors.SizeAll;
            return;
        }
        if (!_drawing || !IsShapeTool(_tool)) return;
        var at = e.GetPosition(_canvas);
        if (_drag == ShapeDrag.None)
        {
            _canvas.Cursor = CursorAt(at);
            return;
        }
        e.Handled = true;
        DragTo(at);
    }

    private void OnShapeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_movedText is not null)
        {
            e.Handled = true;
            EndMoveText(e.GetPosition(_canvas));
            return;
        }
        if (_drag == ShapeDrag.None) return;
        e.Handled = true;
        EndDrag(e.GetPosition(_canvas));
    }

    private void BeginDrag(ShapeDrag drag, Stroke? stroke, ShapeState? before, int handle = -1, Vector grab = default)
    {
        _drag = drag;
        _dragStroke = stroke;
        _dragBefore = before;
        _dragHandle = handle;
        _dragGrab = grab;
        _canvas.CaptureMouse();
    }

    private void DragTo(Point at)
    {
        switch (_drag)
        {
            case ShapeDrag.Draw:
                _preview.Data = ToGeometry(ShapePoints(_tool, _dragFrom, Constrain(_tool, _dragFrom, at), _width));
                break;
            case ShapeDrag.Move when _dragStroke is { } stroke && _dragBefore is { } before:
                var by = at - _dragFrom;
                ApplyShape(stroke, before with { A = before.A + by, B = before.B + by });
                break;
            case ShapeDrag.Resize when _dragStroke is { } stroke && _dragBefore is { } before:
                ApplyShape(stroke, Resize(before, _dragHandle, at + _dragGrab));
                break;
        }
    }

    /// <summary>
    /// Ends a drag: a new shape is added (and stays selected), a move or resize is remembered for Ctrl+Z. Without a
    /// point (the mouse was taken away, the pen turned off) a shape being drawn is dropped and a move is kept.
    /// </summary>
    private void EndDrag(Point? at = null)
    {
        EndMoveText(null);
        if (_drag == ShapeDrag.None) return;
        if (at is { } point) DragTo(point);
        var (drag, stroke, before) = (_drag, _dragStroke, _dragBefore);
        _drag = ShapeDrag.None;
        _dragStroke = null;
        _dragBefore = null;
        if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();

        if (drag == ShapeDrag.Draw)
        {
            _preview.Visibility = Visibility.Collapsed;
            _preview.Data = null;
            if (at is not { } end) return;
            end = Constrain(_tool, _dragFrom, end);
            if ((end - _dragFrom).Length < 4) return; // a click, not a drag

            var state = new ShapeState(_tool, _dragFrom, end, _color, _width);
            var shape = new Stroke(ToStylusPoints(state), new DrawingAttributes
            {
                Color = _color, Width = _width, Height = _width, FitToCurve = false, IgnorePressure = true, StylusTip = StylusTip.Ellipse,
            });
            _shapes[shape] = state;
            _canvas.Strokes.Add(shape);
            // A shape that is about to disappear is not moved or resized: no frame around it.
            if (!Fades || _page != InkPage.Screen) Select(shape);
            return;
        }
        if (stroke is not null && before is not null && _shapes.TryGetValue(stroke, out var after) && after != before)
            Remember(stroke, before, after);
    }

    private void Remember(Stroke stroke, ShapeState before, ShapeState after)
    {
        _undo.Push(new InkChange([], [], stroke, before, after));
        _redo.Clear();
        InkChanged?.Invoke();
    }

    /// <summary>Redraws a shape stroke from its state (points, colour, width) and moves the handles with it.</summary>
    private void ApplyShape(Stroke stroke, ShapeState state)
    {
        _shapes[stroke] = state;
        stroke.StylusPoints = ToStylusPoints(state);
        var attributes = stroke.DrawingAttributes;
        if (attributes.Color != state.Color) attributes.Color = state.Color;
        if (attributes.Width != state.Width)
        {
            attributes.Width = state.Width;
            attributes.Height = state.Width;
        }
        if (stroke == _selected) UpdateSelection();
    }

    private void Select(Stroke stroke)
    {
        if (_selected == stroke) return;
        _selected = stroke;
        UpdateSelection();
        ShapeSelectionChanged?.Invoke();
    }

    private void Deselect()
    {
        if (_selected is null) return;
        _selected = null;
        UpdateSelection();
        ShapeSelectionChanged?.Invoke();
    }

    private void UpdateSelection()
    {
        if (_selected is null || !_shapes.TryGetValue(_selected, out var state))
        {
            _selectionFrame.Visibility = Visibility.Collapsed;
            _selectionHandles.Visibility = Visibility.Collapsed;
            return;
        }
        var pad = Pad(state);
        if (IsLine(state.Tool)) _selectionFrame.Visibility = Visibility.Collapsed;
        else
        {
            var frame = new Rect(state.A, state.B);
            frame.Inflate(pad, pad);
            _selectionFrame.Data = new RectangleGeometry(frame);
            _selectionFrame.Visibility = Visibility.Visible;
        }
        var dots = new GeometryGroup();
        foreach (var point in HandlePoints(state, pad)) dots.Children.Add(new EllipseGeometry(point, HandleRadius, HandleRadius));
        _selectionHandles.Data = dots;
        _selectionHandles.Visibility = Visibility.Visible;
    }

    private Cursor CursorAt(Point at)
    {
        if (_selected is { } selected && _shapes.TryGetValue(selected, out var state))
        {
            var handle = HandleAt(state, at);
            if (handle >= 0)
                return IsLine(state.Tool) ? Cursors.SizeAll
                    : (handle % 4) switch { 0 => Cursors.SizeNWSE, 1 => Cursors.SizeNS, 2 => Cursors.SizeNESW, _ => Cursors.SizeWE };
            if (IsOnShape(selected, state, at, inside: true)) return Cursors.SizeAll;
        }
        return _canvas.Strokes.Any(s => _shapes.TryGetValue(s, out var st) && IsOnShape(s, st, at, inside: false)) ? Cursors.Hand : Cursors.Cross;
    }

    private static bool IsLine(InkTool tool) => tool is InkTool.Line or InkTool.Arrow;

    /// <summary>Space between a rectangle or ellipse and its selection frame (lines have handles on their ends).</summary>
    private static double Pad(ShapeState state) => IsLine(state.Tool) ? 0 : state.Width / 2 + 4;

    /// <summary>
    /// Handles of a shape: a line or arrow has one on each end (A, B); a rectangle or ellipse has eight on its frame,
    /// clockwise from the top-left corner (even numbers are corners), <paramref name="pad"/> outside the shape.
    /// </summary>
    private static List<Point> HandlePoints(ShapeState state, double pad = 0)
    {
        if (IsLine(state.Tool)) return [state.A, state.B];
        var r = new Rect(state.A, state.B);
        r.Inflate(pad, pad);
        double cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
        return [r.TopLeft, new(cx, r.Top), r.TopRight, new(r.Right, cy), r.BottomRight, new(cx, r.Bottom), r.BottomLeft, new(r.Left, cy)];
    }

    private static int HandleAt(ShapeState state, Point at)
    {
        var handles = HandlePoints(state, Pad(state));
        var found = -1;
        var nearest = HandleReach;
        for (var i = 0; i < handles.Count; i++)
        {
            var distance = (handles[i] - at).Length;
            if (distance > nearest) continue;
            found = i;
            nearest = distance;
        }
        return found;
    }

    /// <summary>On the shape's line; with <paramref name="inside"/>, anywhere inside a rectangle's or ellipse's frame.</summary>
    private static bool IsOnShape(Stroke stroke, ShapeState state, Point at, bool inside)
    {
        if (inside && !IsLine(state.Tool))
        {
            var frame = new Rect(state.A, state.B);
            frame.Inflate(Pad(state) + 2, Pad(state) + 2);
            if (frame.Contains(at)) return true;
        }
        return stroke.HitTest(at, Math.Max(12, state.Width + 8));
    }

    /// <summary>
    /// The shape with handle <paramref name="handle"/> dragged to <paramref name="to"/>: a corner keeps the opposite
    /// corner in place (Shift: square or circle), a side moves only that side, a line end keeps the other end (Shift: 45°).
    /// </summary>
    private static ShapeState Resize(ShapeState state, int handle, Point to)
    {
        if (IsLine(state.Tool))
            return handle == 0 ? state with { A = Constrain(state.Tool, state.B, to) } : state with { B = Constrain(state.Tool, state.A, to) };
        if (handle % 2 == 0)
        {
            var anchor = HandlePoints(state)[(handle + 4) % 8];
            return state with { A = anchor, B = Constrain(state.Tool, anchor, to) };
        }
        var r = new Rect(state.A, state.B);
        double left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;
        switch (handle)
        {
            case 1: top = to.Y; break;
            case 3: right = to.X; break;
            case 5: bottom = to.Y; break;
            default: left = to.X; break;
        }
        return state with { A = new Point(left, top), B = new Point(right, bottom) };
    }

    /// <summary>Shift: squares, circles, and lines and arrows at multiples of 45°.</summary>
    private static Point Constrain(InkTool tool, Point start, Point end)
    {
        if ((GetAsyncKeyState(VK_SHIFT) & 0x8000) == 0) return end;
        var d = end - start;
        if (!IsLine(tool))
        {
            var side = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
            return new Point(start.X + (d.X < 0 ? -side : side), start.Y + (d.Y < 0 ? -side : side));
        }
        var angle = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
        return start + new Vector(Math.Cos(angle), Math.Sin(angle)) * d.Length;
    }

    private static StylusPointCollection ToStylusPoints(ShapeState state) =>
        new(ShapePoints(state.Tool, state.A, state.B, state.Width).Select(p => new StylusPoint(p.X, p.Y)));

    /// <summary>The outline of a shape dragged from <paramref name="a"/> to <paramref name="b"/>, as one line through points.</summary>
    public static List<Point> ShapePoints(InkTool tool, Point a, Point b, double width)
    {
        switch (tool)
        {
            case InkTool.Rectangle:
                return [a, new Point(b.X, a.Y), b, new Point(a.X, b.Y), a];
            case InkTool.Ellipse:
            {
                var c = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                double rx = Math.Abs(b.X - a.X) / 2, ry = Math.Abs(b.Y - a.Y) / 2;
                var n = Math.Clamp((int)((rx + ry) / 3), 32, 180);
                return Enumerable.Range(0, n + 1)
                    .Select(i => 2 * Math.PI * i / n)
                    .Select(t => new Point(c.X + rx * Math.Cos(t), c.Y + ry * Math.Sin(t)))
                    .ToList();
            }
            case InkTool.Arrow:
            {
                var v = b - a;
                var length = v.Length;
                if (length < 1) return [a, b];
                v /= length;
                var head = Math.Min(Math.Max(14, width * 4), length * 0.45);
                var back = b - v * head;
                var side = new Vector(-v.Y, v.X) * head * 0.55;
                // Shaft, then the two sides of the head: one stroke, so one undo and one selection.
                return [a, b, back + side, b, back - side];
            }
            default:
                return [a, b];
        }
    }

    private static Geometry ToGeometry(List<Point> points)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(points.Skip(1).ToList(), true, true);
        }
        geometry.Freeze();
        return geometry;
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
        CatchOrPass();
    }

    private void CatchOrPass()
    {
        if (!GetCursorPos(out var p)) return;
        var under = WindowUnder(p);
        var clickable = under != IntPtr.Zero && (OwnedByThisApp(under) || ShellClasses.Contains(ClassOf(under)));
        SetPassThrough(clickable && IsDrawnOn?.Invoke(under, p.X, p.Y) != true);
    }

    /// <summary>
    /// The wheel turned over the layer while the pen is on: opens the layer, waits until the window underneath knows
    /// that the mouse is over it, and turns the wheel again, so Windows itself hands it over. The layer then stays
    /// open until the wheel rests, and further turns go to that window without passing here.
    /// <para>Why not simpler: Chrome ignores a wheel message sent to it while another window lies under the mouse, and
    /// WPF windows (Visual Studio, for example) ignore the wheel until a mouse move has told them that the mouse is
    /// over them, which Windows delivers only after a wheel turn sent at the same moment.</para>
    /// Not during a stroke, which it would cut.
    /// </summary>
    private void PassWheelOn(int msg, int delta)
    {
        if (!_drawing || delta == 0 || GetMessageExtraInfo() == OwnInput) return;
        if (IsDown(VK_LBUTTON) || IsDown(VK_RBUTTON) || IsDown(VK_MBUTTON)) return;
        _wheelWaiting.Add((msg == WM_MOUSEWHEEL ? MOUSEEVENTF_WHEEL : MOUSEEVENTF_HWHEEL, delta));
        if (_mouseHook != IntPtr.Zero)
        {
            // Already open (a touchpad keeps sending one gesture to the window where it began).
            if (_wheelTimer.Interval == WheelRest) OnWheelTimer();
            return;
        }
        _hitTimer.Stop();
        WatchMouse(true);
        SetPassThrough(true);
        // Where it already is: this is the mouse move the window underneath waits for.
        if (GetCursorPos(out var p)) SetCursorPos(p.X, p.Y);
        RestartWheelTimer(WheelReady);
    }

    private void OnWheelTimer()
    {
        if (_wheelWaiting.Count == 0)
        {
            StopWheel();
            UpdatePassThrough();
            _hitTimer.Start();
            return;
        }
        foreach (var (action, delta) in _wheelWaiting) SendMouse(action, delta);
        _wheelWaiting.Clear();
        RestartWheelTimer(WheelRest);
    }

    private void RestartWheelTimer(TimeSpan interval)
    {
        _wheelTimer.Stop();
        _wheelTimer.Interval = interval;
        _wheelTimer.Start();
    }

    private void StopWheel()
    {
        _wheelTimer.Stop();
        _wheelWaiting.Clear();
        WatchMouse(false);
    }

    /// <summary>A mouse action of this layer's own, marked so it is told apart from the teacher's.</summary>
    private static void SendMouse(uint action, int data = 0)
    {
        var input = new INPUT { Type = INPUT_MOUSE, Mouse = new MOUSEINPUT { Data = data, Flags = action, ExtraInfo = OwnInput } };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// Only while the layer is open for the wheel. A further turn keeps it open. A mouse press is held back, the layer
    /// closes, and the press is made again, now on the layer; otherwise a press right after (or during) scrolling
    /// would reach PowerPoint and turn the slide instead of drawing.
    /// </summary>
    private void WatchMouse(bool watch)
    {
        if (watch == (_mouseHook != IntPtr.Zero)) return;
        if (watch) _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _onMouse, GetModuleHandle(null), 0);
        else
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        var press = (int)message switch
        {
            WM_LBUTTONDOWN => MOUSEEVENTF_LEFTDOWN,
            WM_RBUTTONDOWN => MOUSEEVENTF_RIGHTDOWN,
            WM_MBUTTONDOWN => MOUSEEVENTF_MIDDLEDOWN,
            _ => 0u,
        };
        if (code >= 0 && (int)message is WM_MOUSEWHEEL or WM_MOUSEHWHEEL && _wheelWaiting.Count == 0) RestartWheelTimer(WheelRest);
        if (code < 0 || press == 0 || !_drawing || Marshal.PtrToStructure<MSLLHOOKSTRUCT>(data).ExtraInfo == OwnInput)
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
        {
            StopWheel();
            CatchOrPass();
            SendMouse(press);
            if (_drawing) _hitTimer.Start();
        });
        return 1;
    }

    private void SetPassThrough(bool pass)
    {
        if (_handle == IntPtr.Zero || pass == _passThrough) return;
        var ex = (long)GetWindowLongPtr(_handle, GWL_EXSTYLE);
        ex = pass ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(_handle, GWL_EXSTYLE, (IntPtr)(IsTyping ? ex : ex | WS_EX_NOACTIVATE));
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
    private const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E;
    private const uint INPUT_MOUSE = 0, MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x1000;
    private const int WH_MOUSE_LL = 14, WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    /// <summary>How long the window underneath gets to notice the mouse, and how long after the last turn the layer closes.</summary>
    private static readonly TimeSpan WheelReady = TimeSpan.FromMilliseconds(20), WheelRest = TimeSpan.FromMilliseconds(300);
    /// <summary>Marks what this layer sends itself, so a wheel turn that comes back is not passed on again.</summary>
    private static readonly IntPtr OwnInput = 0x54535748;
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
    private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04, VK_SHIFT = 0x10;
    private const int DWMWA_CLOAKED = 14;
    private static readonly IntPtr HwndTopmost = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>INPUT with its largest member (the mouse), so the size is right on 64-bit and 32-bit Windows.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint Type; public MOUSEINPUT Mouse; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int X, Y, Data; public uint Flags, Time; public IntPtr ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public POINT At; public uint Data, Flags, Time; public IntPtr ExtraInfo; }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    private delegate IntPtr MouseHookProc(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetMessageExtraInfo();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int hook, MouseHookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);
}
