using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.App.Services;

/// <summary>
/// The built-in engine's picture: the live scene drawn on a canvas of the studio's size (1920×1080), from the
/// windows and the camera the engine captures, with the pen's ink drawn straight over the windows it was drawn on.
/// The audience view window shows this stage; the control panel's preview shows the same stage, live.
/// <para>
/// Items are placed the way OBS places them: a window is scaled to fit its box and centred in it (so a window of
/// the box's size lands 1:1), a camera fills its box, and the list order is the stacking order.
/// </para>
/// <para>
/// The teaching tools work on this picture only, never on the teacher's screen. From back to front: the scene or the
/// whiteboard (enlarged by Zoom), the spotlight and the circle around the mouse, the camera corner (never enlarged),
/// the pressed keys, the cards (timer, message, link, name), and the break screen over everything.
/// </para>
/// </summary>
public sealed class StageCompositor
{
    private readonly StudioController _studio;
    private readonly InkOverlayWindow _ink;
    private readonly Canvas _stage;
    /// <summary>The scene and the whiteboard, enlarged together by Zoom.</summary>
    private readonly Canvas _world = new();
    private readonly Canvas _scene = new();
    private readonly Canvas _board = new() { Visibility = Visibility.Collapsed };
    /// <summary>Camera corners: they keep their place and size while the scene is enlarged.</summary>
    private readonly Canvas _corners = new() { IsHitTestVisible = false };
    private readonly MatrixTransform _cornersMove = new();
    private readonly AlertsLayer _alerts = new();
    private readonly ScaleTransform _worldScale = new();
    private readonly TranslateTransform _worldMove = new();
    private readonly ZoomCamera _zoom = new();
    private readonly PointerLayer _pointer = new();
    private readonly KeysLayer _keys = new();
    private readonly CardsLayer _cards = new();
    private readonly BreakLayer _break = new();
    private readonly List<ItemView> _views = [];
    private readonly List<ItemView> _boardViews = [];
    private long _lastFrame;
    private StageCover _cover;
    private IntPtr _underMouse;
    private long _underMouseAt;
    private bool _leftDown, _rightDown;
    private readonly VisualBrush _previewBrush;
    private readonly RectangleGeometry _previewArea;
    private string _signature = "";
    private bool _running;

    public StageCompositor(StudioController studio, InkOverlayWindow ink)
    {
        _studio = studio;
        _ink = ink;
        _stage = new Canvas
        {
            Background = Brushes.Black,
            ClipToBounds = true,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(_stage, BitmapScalingMode.HighQuality);
        _world.RenderTransform = new TransformGroup { Children = { _worldScale, _worldMove } };
        _corners.RenderTransform = _cornersMove;
        _world.Children.Add(_scene);
        _world.Children.Add(_board);
        foreach (var layer in new[] { _world, _pointer.Element, _corners, _keys.Element, _cards.Element, _break.Element, _alerts.Element }) _stage.Children.Add(layer);
        // The whole stage, exactly: not the bounds of whatever it shows at the moment.
        _previewBrush = new VisualBrush(_stage) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute };
        _previewArea = new RectangleGeometry();
        Preview = new DrawingImage(new GeometryDrawing(_previewBrush, null, _previewArea));
        SizeStage();

        _studio.LayoutChanged += () => OnUi(Rebuild);
        _studio.ProgramSceneChanged += _ => OnUi(Rebuild);
        _studio.Live.FeedsChanged += () => OnUi(Rebind);
    }

    /// <summary>The picture itself (the audience view hosts it).</summary>
    public FrameworkElement Stage => _stage;

    /// <summary>The same picture, live, for the control panel's preview.</summary>
    public ImageSource Preview { get; }

    /// <summary>Screen refreshes in which a new picture from a window or the camera was drawn.</summary>
    public long PicturesDrawn { get; private set; }

    public bool IsRunning => _running;

    // ------------------------------------------------------------------ teaching tools

    /// <summary>Viewers see a circle around the mouse and a ring for every click.</summary>
    public bool ShowPointer { get; set; }

    /// <summary>Everything but the place around the mouse is darkened for the viewers.</summary>
    public bool Spotlight { get; set; }

    /// <summary>How much the viewers' picture is enlarged around the mouse; 1 is off.</summary>
    public double Zoom
    {
        get => _zoom.Target;
        set => _zoom.ZoomTo(value, MouseOnCanvas(), CanvasSize);
    }

    /// <summary>The enlargement and the part of the canvas viewers see right now, for tests.</summary>
    public (double Scale, Point Origin) ZoomState => (_zoom.Scale, _zoom.Origin);

    /// <summary>What viewers see instead of the live scene.</summary>
    public StageCover Cover
    {
        get => _cover;
        set
        {
            if (_cover == value) return;
            _cover = value;
            _break.IsShown = value == StageCover.Break;
            var board = value == StageCover.Whiteboard;
            _board.Visibility = board ? Visibility.Visible : Visibility.Collapsed;
            _scene.Visibility = board ? Visibility.Hidden : Visibility.Visible;
            _keys.Clear();
            if (_running) Refresh();
        }
    }

    /// <summary>Texts of the break screen (the countdown as mm:ss).</summary>
    public void SetBreak(string title, string time, string note) => _break.Show(title, time, note);

    /// <summary>The whiteboard whose ink is drawn while it covers the scene, and its paper.</summary>
    public void SetWhiteboard(IWhiteboard board, Brush paper)
    {
        _board.Children.Clear();
        _boardViews.Clear();
        var view = new BoardView(board, new Box(0, 0, _stage.Width, _stage.Height), paper);
        _boardViews.Add(view);
        _boardViews.Add(new InkView(view, _ink));
        foreach (var item in _boardViews) _board.Children.Add(item.Element);
    }

    /// <summary>The exercise timer over the picture, or null for none.</summary>
    public void ShowTimer(TimerCard? card) => _cards.ShowTimer(card);

    /// <summary>A message at the bottom of the picture, or null for none.</summary>
    public void ShowMessage(string? text) => _cards.ShowMessage(text);

    /// <summary>A link with its QR code at the bottom right (left when the camera is there), or null for none.</summary>
    public void ShowLink(string? link, string title)
    {
        var camera = _studio.CameraCorner;
        _cards.ShowLink(link, title, onTheLeft: camera is not null && camera.X + camera.W / 2 > _stage.Width / 2 && camera.Y + camera.H / 2 > _stage.Height / 2);
    }

    /// <summary>
    /// Shows the camera at another place, or in another size, while the mouse holds it. Its place is saved only when the
    /// mouse lets go, so nothing is laid out again meanwhile and the camera's picture keeps running.
    /// </summary>
    public void ShowCameraAt(Box from, Box to)
    {
        var (x, y) = (to.W / from.W, to.H / from.H);
        _cornersMove.Matrix = new Matrix(x, 0, 0, y, to.X - from.X * x, to.Y - from.Y * y);
    }

    /// <summary>Shows the camera at its saved place again.</summary>
    public void ShowCameraInPlace() => _cornersMove.Matrix = Matrix.Identity;

    /// <summary>A picked name in the middle of the picture, or null for none.</summary>
    public void ShowName(string? name, string title) => _cards.ShowName(name, title);

    /// <summary>Tells viewers about a new follower, a subscription and the like; one after the other when several come.</summary>
    public void ShowAlert(AlertCard card) => _alerts.Show(card);
    /// <summary>An alert that stays, to see where alerts are; null takes it away.</summary>
    public void ShowSampleAlert(AlertCard? card) => _alerts.ShowSample(card);
    /// <summary>The alert on show, for tests; null when there is none.</summary>
    public AlertCard? AlertShown => _alerts.Shown;
    /// <summary>The cards on show, for tests.</summary>
    public string CardsShown => _cards.Shown;

    /// <summary>The picture as viewers see it at this moment, in full size.</summary>
    public BitmapSource Snapshot()
    {
        Refresh();
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var draw = visual.RenderOpen()) draw.DrawImage(Preview, new Rect(CanvasSize));
        var picture = new RenderTargetBitmap((int)_stage.Width, (int)_stage.Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        // Opaque: programs that ignore transparency would show a black or white veil.
        var opaque = new FormatConvertedBitmap(picture, PixelFormats.Bgr24, null, 0);
        opaque.Freeze();
        return opaque;
    }

    /// <summary>Shows a key combination to the viewers for a moment.</summary>
    public void ShowKeys(IReadOnlyList<string> keys) => _keys.Show(keys, DateTime.UtcNow);

    public IEnumerable<string> KeysShown => _keys.Texts;

    /// <summary>Viewers see this window now, so the key combinations pressed in it may be shown.</summary>
    public bool IsShown(IntPtr window) =>
        _cover == StageCover.None && _views.OfType<WindowView>().Any(v => !v.Drawn.IsEmpty && BelongsTo(v.Window, window));

    /// <summary>Switches every tool off (the engine stops, or OBS takes over).</summary>
    public void ResetTools()
    {
        ShowPointer = false;
        ResetView();
        _keys.Clear();
        _cards.Clear();
        _alerts.Clear();
        Cover = StageCover.None;
    }

    /// <summary>The whole picture, fully lit, at once (viewers see something else now).</summary>
    public void ResetView()
    {
        Spotlight = false;
        _zoom.Reset();
        ApplyZoom();
    }

    /// <summary>Where the mouse is on the screen, whether its buttons are down, and the window under it; replaced in tests.</summary>
    public Func<(int X, int Y)?> MouseAt { get; set; } = () => GetCursorPos(out var p) ? (p.X, p.Y) : null;
    public Func<(bool Left, bool Right)> MouseButtons { get; set; } = () => (IsDown(VK_LBUTTON), IsDown(VK_RBUTTON));
    public Func<int, int, IntPtr>? WindowAt { get; set; }

    private Size CanvasSize => new(_stage.Width, _stage.Height);

    private void UpdateTools()
    {
        var ticks = Stopwatch.GetTimestamp();
        var seconds = _lastFrame == 0 ? 0 : (ticks - _lastFrame) / (double)Stopwatch.Frequency;
        _lastFrame = ticks;
        var now = DateTime.UtcNow;
        _keys.Update(now);
        _keys.Lift(_cards.BottomTaken);

        Point? mouse = null;
        if (ShowPointer || Spotlight || _zoom.Target > 1) mouse = MouseOnCanvas();
        if (_zoom.Step(mouse, CanvasSize, seconds)) ApplyZoom();

        Point? seen = null;
        if (mouse is { } m)
        {
            var at = new Point(m.X * _worldScale.ScaleX + _worldMove.X, m.Y * _worldScale.ScaleY + _worldMove.Y);
            if (at.X >= 0 && at.Y >= 0 && at.X <= _stage.Width && at.Y <= _stage.Height) seen = at;
        }
        if (ShowPointer)
        {
            var (left, right) = MouseButtons();
            // Not while the pen is on: every stroke begins with a press.
            if (seen is { } at && !_ink.IsDrawing)
            {
                if (left && !_leftDown) _pointer.Click(at, right: false, now);
                if (right && !_rightDown) _pointer.Click(at, right: true, now);
            }
            (_leftDown, _rightDown) = (left, right);
        }
        _pointer.Update(seen, ShowPointer, Spotlight, now);
    }

    private void ApplyZoom()
    {
        var (scale, origin) = (_zoom.Scale, _zoom.Origin);
        _worldScale.ScaleX = _worldScale.ScaleY = scale;
        // Whole pixels, so text stays as sharp as it can be.
        _worldMove.X = Math.Round(-origin.X * scale);
        _worldMove.Y = Math.Round(-origin.Y * scale);
    }

    /// <summary>
    /// The mouse in canvas coordinates, or null while it is not over something viewers see. Another program's window
    /// may lie over a captured one: the mouse on that window is none of the viewers' business.
    /// </summary>
    private Point? MouseOnCanvas()
    {
        if (_cover == StageCover.Break || MouseAt() is not { } p) return null;
        foreach (var surface in (_cover == StageCover.Whiteboard ? _boardViews : _views).OfType<ISurface>().Reverse())
        {
            if (surface.Drawn.IsEmpty || surface.OnScreen() is not { } shown || shown.Width <= 0 || shown.Height <= 0) continue;
            if (p.X < shown.X || p.Y < shown.Y || p.X >= shown.Right || p.Y >= shown.Bottom) continue;
            var under = WindowUnderMouse(p.X, p.Y);
            // The whiteboard is a window of ShowBright; its other windows may lie over it.
            if (surface is BoardView ? under != surface.Window : !BelongsTo(surface.Window, under)) continue;
            return new Point(
                surface.Box.X + surface.Drawn.X + (p.X - shown.X) / (double)shown.Width * surface.Drawn.Width,
                surface.Box.Y + surface.Drawn.Y + (p.Y - shown.Y) / (double)shown.Height * surface.Drawn.Height);
        }
        return null;
    }

    /// <summary>Looked up at most 30 times a second: it goes through all open windows.</summary>
    private IntPtr WindowUnderMouse(int x, int y)
    {
        if (WindowAt is not null) return WindowAt(x, y);
        var now = Environment.TickCount64;
        if (now - _underMouseAt < 33) return _underMouse;
        _underMouseAt = now;
        return _underMouse = _ink.WindowAt(x, y);
    }

    /// <summary>
    /// The window itself, or a menu, list or dialog of it (windows of their own that it owns). Not another window of
    /// the same program: the browser that shows a page to the viewers may have Meet in its other window.
    /// </summary>
    private static bool BelongsTo(IntPtr window, IntPtr other)
    {
        if (window == IntPtr.Zero || other == IntPtr.Zero) return false;
        for (var w = other; w != IntPtr.Zero; w = GetWindow(w, GW_OWNER))
            if (w == window) return true;
        // Windows' own menus have no owner: the same thread is as close as it gets.
        var name = new StringBuilder(16);
        return GetClassName(other, name, name.Capacity) > 0 && name.ToString() == "#32768" &&
               GetWindowThreadProcessId(window, out _) == GetWindowThreadProcessId(other, out _);
    }

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02;
    private const uint GW_OWNER = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

    // ------------------------------------------------------------------ running

    public void Start()
    {
        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += OnRendering;
        _signature = "";
        Rebuild();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
        ResetTools();
        ClearScene();
        _lastFrame = 0;
        _signature = "";
    }

    /// <summary>Copies the newest pictures in now (tests and the first frame after a scene switch).</summary>
    public bool Refresh()
    {
        var changed = false;
        foreach (var view in _views) changed |= view.Update();
        if (_cover == StageCover.Whiteboard) foreach (var view in _boardViews) view.Update();
        UpdateTools();
        if (changed) PicturesDrawn++;
        if (_stage.Parent is null)
        {
            // Not in the audience view: lay it out here, so the preview still shows it.
            _stage.Measure(new Size(_stage.Width, _stage.Height));
            _stage.Arrange(new Rect(0, 0, _stage.Width, _stage.Height));
        }
        return changed;
    }

    private void OnRendering(object? sender, EventArgs e) => Refresh();

    private void OnUi(Action action)
    {
        if (_stage.Dispatcher.CheckAccess()) action();
        else _stage.Dispatcher.BeginInvoke(action);
    }

    private void SizeStage()
    {
        var canvas = _studio.Config.Canvas;
        _stage.Width = Math.Max(16, canvas.Width);
        _stage.Height = Math.Max(16, canvas.Height);
        foreach (var layer in new[] { _world, _scene, _board, _corners })
        {
            layer.Width = _stage.Width;
            layer.Height = _stage.Height;
        }
        _pointer.Size(_stage.Width, _stage.Height);
        _keys.Size(_stage.Width, _stage.Height);
        _cards.Size(_stage.Width, _stage.Height);
        _alerts.Place(_studio.Config.Alerts.BoxOn(canvas), canvas.Width);
        _break.Size(_stage.Width, _stage.Height);
        var area = new Rect(0, 0, _stage.Width, _stage.Height);
        if (_previewBrush.Viewbox != area) _previewBrush.Viewbox = area;
        if (_previewArea.Rect != area) _previewArea.Rect = area;
    }

    /// <summary>Lays the live scene out again, when anything that shows has changed (not for a new pen colour).</summary>
    private void Rebuild()
    {
        if (!_running) return;
        var config = _studio.Config;
        var scene = _studio.LiveScene;
        var items = scene is null ? [] : scene.Items
            .Where(scene.IsItemVisible)
            .Select(item => (Item: item, Source: config.FindSource(item.SourceId), Box: scene.PlacementOf(item)))
            .Where(x => x.Source is { Enabled: true })
            .ToList();

        var signature = new StringBuilder(FormattableString.Invariant($"{config.Canvas.Width}x{config.Canvas.Height}|{scene?.Key}|{config.CameraShape}"));
        foreach (var (item, source, box) in items)
            signature.Append(FormattableString.Invariant($"|{source!.Id}:{source.Kind}:{source.Adapter}:{item.OverlayOf}:{box.X},{box.Y},{box.W},{box.H}:{source.Mirror}:{source.Color}:{source.PictureFile}:{item.CameraCorner}"));
        if (signature.ToString() == _signature) return;
        _signature = signature.ToString();

        SizeStage();
        ClearScene();
        var windows = new Dictionary<string, WindowView>();
        foreach (var (item, source, box) in items)
        {
            ItemView? view = source!.Kind switch
            {
                SourceKind.Color => new ColorView(box, source.Color),
                SourceKind.Camera => new CameraView(source.Id, box, source.Mirror, item.CameraCorner ? config.CameraShape : CameraShape.Rounded,
                    fullFrame: item.CameraCorner ? box.W >= config.Canvas.Width && box.H >= config.Canvas.Height : box.H >= config.Canvas.Height),
                SourceKind.Picture => new PictureView(box, source.PictureFile),
                SourceKind.Window when source.Adapter == SourceAdapter.ScreenOverlay =>
                    item.OverlayOf is not null && StudioDefaults.IsBuiltInInk(source) && windows.TryGetValue(item.OverlayOf, out var target)
                        ? new InkView(target, _ink)
                        : null,
                SourceKind.Window => new WindowView(source.Id, box),
                _ => null,
            };
            if (view is null) continue;
            if (view is WindowView w) windows[source.Id] = w;
            _views.Add(view);
            (item.CameraCorner ? _corners : _scene).Children.Add(view.Element);
        }
        Rebind();
    }

    private void ClearScene()
    {
        _scene.Children.Clear();
        _corners.Children.Clear();
        _views.Clear();
    }

    /// <summary>Points every item at its current capture (a window or camera was started, replaced or stopped).</summary>
    private void Rebind()
    {
        if (!_running) return;
        foreach (var view in _views) view.Bind(_studio.Live);
        // Fill the new items before the next frame is drawn, so a scene switch never shows an empty frame.
        Refresh();
    }

    // ------------------------------------------------------------------ items

    private abstract class ItemView
    {
        public abstract UIElement Element { get; }
        public virtual void Bind(LiveCapture live) { }
        /// <summary>Copies a newer picture in; true when it changed.</summary>
        public virtual bool Update() => false;
    }

    /// <summary>Something on the teacher's screen that is drawn in the viewers' picture, and that ink can lie on.</summary>
    private interface ISurface
    {
        IntPtr Window { get; }
        Box Box { get; }
        /// <summary>Where it is drawn inside its box; empty while there is nothing to draw.</summary>
        Rect Drawn { get; }
        /// <summary>The part of the screen that is drawn there (physical pixels).</summary>
        ScreenRect? OnScreen();
    }

    /// <summary>Copies the newest frame of a capture into a bitmap (Bgr32: windows that leave alpha at 0 stay opaque).</summary>
    private sealed class FrameBitmap
    {
        private FrameSlot? _source;
        private long _seen;

        public WriteableBitmap? Bitmap { get; private set; }
        public int Width => Bitmap?.PixelWidth ?? 0;
        public int Height => Bitmap?.PixelHeight ?? 0;

        public void SetSource(FrameSlot? source)
        {
            if (ReferenceEquals(source, _source)) return;
            _source = source;
            _seen = 0;
            Bitmap = null;
        }

        public bool Update()
        {
            if (_source is null) return false;
            return _source.TryRead(ref _seen, (pixels, width, height) =>
            {
                if (Bitmap is null || Bitmap.PixelWidth != width || Bitmap.PixelHeight != height)
                    Bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                Bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
            });
        }
    }

    private sealed class ColorView : ItemView
    {
        public ColorView(Box box, string color)
        {
            var brush = TryParse(color) is { } c ? new SolidColorBrush(c) : Brushes.Black;
            var rectangle = new Rectangle { Width = box.W, Height = box.H, Fill = brush };
            Canvas.SetLeft(rectangle, box.X);
            Canvas.SetTop(rectangle, box.Y);
            Element = rectangle;
        }

        public override UIElement Element { get; }

        private static Color? TryParse(string text)
        {
            try { return (Color)ColorConverter.ConvertFromString(text); }
            catch (FormatException) { return null; }
        }
    }

    /// <summary>A picture from a file, whole and centred; empty when the file is gone.</summary>
    private sealed class PictureView : ItemView
    {
        public PictureView(Box box, string? file)
        {
            var image = new Image { Width = box.W, Height = box.H, Stretch = Stretch.Uniform, Source = PictureFiles.Of(file) };
            Canvas.SetLeft(image, box.X);
            Canvas.SetTop(image, box.Y);
            Element = image;
        }

        public override UIElement Element { get; }
    }

    /// <summary>A window, scaled to fit its box and centred in it; 1:1 when the picture has the box's size.</summary>
    private sealed class WindowView : ItemView, ISurface
    {
        private readonly string _sourceId;
        private readonly Box _box;
        private readonly Canvas _clip;
        private readonly Image _image = new() { Stretch = Stretch.Fill };
        private readonly FrameBitmap _frame = new();

        public WindowView(string sourceId, Box box)
        {
            _sourceId = sourceId;
            _box = box;
            _clip = new Canvas { Width = box.W, Height = box.H, ClipToBounds = true, Children = { _image } };
            Canvas.SetLeft(_clip, box.X);
            Canvas.SetTop(_clip, box.Y);
            _image.Visibility = Visibility.Hidden;
        }

        public override UIElement Element => _clip;
        public Box Box => _box;
        public IntPtr Window => Feed?.Window ?? IntPtr.Zero;
        public WindowFeed? Feed { get; private set; }

        /// <summary>On screen, exactly what the window's picture shows: its client area minus the crop.</summary>
        public ScreenRect? OnScreen()
        {
            if (Feed is null || WindowGeometry.GetClientScreenRect(Feed.Window) is not { } c) return null;
            var crop = Feed.Crop;
            return new ScreenRect(c.X + crop.Left, c.Y + crop.Top, c.Width - crop.Left - crop.Right, c.Height - crop.Top - crop.Bottom);
        }

        /// <summary>Where the picture is drawn inside the box (box coordinates); empty until there is a picture.</summary>
        public Rect Drawn { get; private set; } = Rect.Empty;

        public override void Bind(LiveCapture live)
        {
            Feed = live.WindowOf(_sourceId);
            _frame.SetSource(Feed?.Frames);
            if (Feed is null) Show(null);
        }

        public override bool Update()
        {
            if (!_frame.Update()) return false;
            Show(_frame.Bitmap);
            return true;
        }

        private void Show(WriteableBitmap? bitmap)
        {
            if (bitmap is null)
            {
                _image.Source = null;
                _image.Visibility = Visibility.Hidden;
                Drawn = Rect.Empty;
                return;
            }
            if (!ReferenceEquals(_image.Source, bitmap)) _image.Source = bitmap;
            var scale = Math.Min(_box.W / bitmap.PixelWidth, _box.H / bitmap.PixelHeight);
            var w = Math.Round(bitmap.PixelWidth * scale);
            var h = Math.Round(bitmap.PixelHeight * scale);
            var drawn = new Rect(Math.Round((_box.W - w) / 2), Math.Round((_box.H - h) / 2), w, h);
            if (drawn != Drawn)
            {
                Drawn = drawn;
                _image.Width = w;
                _image.Height = h;
                Canvas.SetLeft(_image, drawn.X);
                Canvas.SetTop(_image, drawn.Y);
            }
            _image.Visibility = Visibility.Visible;
        }
    }

    /// <summary>The whiteboard: paper over the whole picture. The ink on it is taken from the whiteboard's window.</summary>
    private sealed class BoardView(IWhiteboard board, Box box, Brush paper) : ItemView, ISurface
    {
        public override UIElement Element { get; } = new Rectangle { Width = box.W, Height = box.H, Fill = paper };
        public IntPtr Window => board.Handle;
        public Box Box => box;
        public Rect Drawn => new(0, 0, box.W, box.H);
        public ScreenRect? OnScreen() => board.BoardOnScreen;
    }

    /// <summary>The camera, filling its box (in the chosen shape when it is a corner), mirrored if set.</summary>
    private sealed class CameraView : ItemView
    {
        private readonly string _sourceId;
        private readonly Border _border;
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly FrameBitmap _frame = new();

        /// <param name="fullFrame">The camera is the picture itself, not a card on it: no rounded corners.</param>
        public CameraView(string sourceId, Box box, bool mirror, CameraShape shape, bool fullFrame)
        {
            _sourceId = sourceId;
            _image.RenderTransformOrigin = new Point(0.5, 0.5);
            if (mirror) _image.RenderTransform = new ScaleTransform(-1, 1);
            var radius = fullFrame || shape == CameraShape.Square ? 0 : Math.Round(Math.Min(box.W, box.H) * 0.06);
            var circle = Math.Min(box.W, box.H) / 2;
            _border = new Border
            {
                Width = box.W, Height = box.H, ClipToBounds = true, Child = _image, Visibility = Visibility.Hidden,
                Clip = !fullFrame && shape == CameraShape.Circle ? new EllipseGeometry(new Point(box.W / 2, box.H / 2), circle, circle)
                    : radius > 0 ? new RectangleGeometry(new Rect(0, 0, box.W, box.H), radius, radius) : null,
            };
            Canvas.SetLeft(_border, box.X);
            Canvas.SetTop(_border, box.Y);
        }

        public override UIElement Element => _border;

        public override void Bind(LiveCapture live)
        {
            _frame.SetSource(live.CameraOf(_sourceId)?.Frames);
            if (_frame.Bitmap is null)
            {
                _image.Source = null;
                _border.Visibility = Visibility.Hidden; // no grey box while the camera starts
            }
        }

        public override bool Update()
        {
            if (!_frame.Update()) return false;
            if (!ReferenceEquals(_image.Source, _frame.Bitmap)) _image.Source = _frame.Bitmap;
            _border.Visibility = Visibility.Visible;
            return true;
        }
    }

    /// <summary>
    /// The pen's ink over one window: the part of the drawing layer that lies over that window's picture on screen,
    /// scaled onto where the picture is drawn, so ink on the slide lands on the same spot of the slide for viewers.
    /// </summary>
    private sealed class InkView : ItemView
    {
        private readonly ISurface _target;
        private readonly InkOverlayWindow _ink;
        private readonly Rectangle _rectangle = new() { Visibility = Visibility.Hidden, IsHitTestVisible = false };
        private readonly VisualBrush _brush;
        private readonly Canvas _clip;
        private Rect _placed = Rect.Empty;
        private Rect _viewbox = Rect.Empty;

        public InkView(ISurface target, InkOverlayWindow ink)
        {
            _target = target;
            _ink = ink;
            _brush = new VisualBrush { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            _rectangle.Fill = _brush;
            var box = target.Box;
            _clip = new Canvas { Width = box.W, Height = box.H, ClipToBounds = true, IsHitTestVisible = false, Children = { _rectangle } };
            Canvas.SetLeft(_clip, box.X);
            Canvas.SetTop(_clip, box.Y);
        }

        public override UIElement Element => _clip;

        public override bool Update()
        {
            var drawn = _target.Drawn;
            var visual = _ink.InkVisual;
            if (drawn.IsEmpty || visual is null || _target.OnScreen() is not { } shown ||
                shown.Width <= 0 || shown.Height <= 0 || _ink.ScreenToInk(shown) is not { } viewbox)
            {
                _rectangle.Visibility = Visibility.Hidden;
                return false;
            }
            if (!ReferenceEquals(_brush.Visual, visual)) _brush.Visual = visual;
            if (viewbox != _viewbox)
            {
                _viewbox = viewbox;
                _brush.Viewbox = viewbox;
            }
            if (drawn != _placed)
            {
                _placed = drawn;
                _rectangle.Width = drawn.Width;
                _rectangle.Height = drawn.Height;
                Canvas.SetLeft(_rectangle, drawn.X);
                Canvas.SetTop(_rectangle, drawn.Y);
            }
            _rectangle.Visibility = Visibility.Visible;
            return false;
        }
    }
}
