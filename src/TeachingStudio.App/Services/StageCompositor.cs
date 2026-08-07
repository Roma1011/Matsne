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
/// The students' view window shows this stage; the control panel's preview shows the same stage, live.
/// <para>
/// Items are placed the way OBS places them: a window is scaled to fit its box and centred in it (so a window of
/// the box's size lands 1:1), a camera fills its box, and the list order is the stacking order.
/// </para>
/// </summary>
public sealed class StageCompositor
{
    private readonly StudioController _studio;
    private readonly InkOverlayWindow _ink;
    private readonly Canvas _stage;
    private readonly List<ItemView> _views = [];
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
        // The whole stage, exactly: not the bounds of whatever it shows at the moment.
        _previewBrush = new VisualBrush(_stage) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute };
        _previewArea = new RectangleGeometry();
        Preview = new DrawingImage(new GeometryDrawing(_previewBrush, null, _previewArea));
        SizeStage();

        _studio.LayoutChanged += () => OnUi(Rebuild);
        _studio.ProgramSceneChanged += _ => OnUi(Rebuild);
        _studio.Live.FeedsChanged += () => OnUi(Rebind);
    }

    /// <summary>The picture itself (the students' view hosts it).</summary>
    public FrameworkElement Stage => _stage;

    /// <summary>The same picture, live, for the control panel's preview.</summary>
    public ImageSource Preview { get; }

    /// <summary>Screen refreshes in which a new picture from a window or the camera was drawn.</summary>
    public long PicturesDrawn { get; private set; }

    public bool IsRunning => _running;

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
        _stage.Children.Clear();
        _views.Clear();
        _signature = "";
    }

    /// <summary>Copies the newest pictures in now (tests and the first frame after a scene switch).</summary>
    public bool Refresh()
    {
        var changed = false;
        foreach (var view in _views) changed |= view.Update();
        if (changed) PicturesDrawn++;
        if (_stage.Parent is null)
        {
            // Not in the students' view: lay it out here, so the preview still shows it.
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

        var signature = new StringBuilder(FormattableString.Invariant($"{config.Canvas.Width}x{config.Canvas.Height}|{scene?.Key}"));
        foreach (var (item, source, box) in items)
            signature.Append(FormattableString.Invariant($"|{source!.Id}:{source.Kind}:{source.Adapter}:{item.OverlayOf}:{box.X},{box.Y},{box.W},{box.H}:{source.Mirror}:{source.Color}"));
        if (signature.ToString() == _signature) return;
        _signature = signature.ToString();

        SizeStage();
        _stage.Children.Clear();
        _views.Clear();
        var windows = new Dictionary<string, WindowView>();
        foreach (var (item, source, box) in items)
        {
            ItemView? view = source!.Kind switch
            {
                SourceKind.Color => new ColorView(box, source.Color),
                SourceKind.Camera => new CameraView(source.Id, box, source.Mirror),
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
            _stage.Children.Add(view.Element);
        }
        Rebind();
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

    /// <summary>A window, scaled to fit its box and centred in it; 1:1 when the picture has the box's size.</summary>
    private sealed class WindowView : ItemView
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
        public Canvas Container => _clip;
        public WindowFeed? Feed { get; private set; }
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

    /// <summary>The camera, filling its box (rounded corners when it is a corner), mirrored if set.</summary>
    private sealed class CameraView : ItemView
    {
        private readonly string _sourceId;
        private readonly Border _border;
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly FrameBitmap _frame = new();

        public CameraView(string sourceId, Box box, bool mirror)
        {
            _sourceId = sourceId;
            _image.RenderTransformOrigin = new Point(0.5, 0.5);
            if (mirror) _image.RenderTransform = new ScaleTransform(-1, 1);
            var fullFrame = box.W >= 1280;
            var radius = fullFrame ? 0 : Math.Round(Math.Min(box.W, box.H) * 0.06);
            _border = new Border
            {
                Width = box.W, Height = box.H, ClipToBounds = true, Child = _image, Visibility = Visibility.Hidden,
                Clip = radius > 0 ? new RectangleGeometry(new Rect(0, 0, box.W, box.H), radius, radius) : null,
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
    /// scaled onto where the picture is drawn, so ink on the slide lands on the same spot of the slide for students.
    /// </summary>
    private sealed class InkView : ItemView
    {
        private readonly WindowView _target;
        private readonly InkOverlayWindow _ink;
        private readonly Rectangle _rectangle = new() { Visibility = Visibility.Hidden, IsHitTestVisible = false };
        private readonly VisualBrush _brush;
        private readonly Canvas _clip;
        private Rect _placed = Rect.Empty;
        private Rect _viewbox = Rect.Empty;

        public InkView(WindowView target, InkOverlayWindow ink)
        {
            _target = target;
            _ink = ink;
            _brush = new VisualBrush { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            _rectangle.Fill = _brush;
            var box = target.Container;
            _clip = new Canvas { Width = box.Width, Height = box.Height, ClipToBounds = true, IsHitTestVisible = false, Children = { _rectangle } };
            Canvas.SetLeft(_clip, Canvas.GetLeft(box));
            Canvas.SetTop(_clip, Canvas.GetTop(box));
        }

        public override UIElement Element => _clip;

        public override bool Update()
        {
            var drawn = _target.Drawn;
            var feed = _target.Feed;
            var client = feed is null || drawn.IsEmpty ? null : WindowGeometry.GetClientScreenRect(feed.Window);
            var visual = _ink.InkVisual;
            if (client is not { } c || visual is null)
            {
                _rectangle.Visibility = Visibility.Hidden;
                return false;
            }
            // On screen, exactly what the window's picture shows: its client area minus the crop.
            var crop = feed!.Crop;
            var shown = new ScreenRect(c.X + crop.Left, c.Y + crop.Top, c.Width - crop.Left - crop.Right, c.Height - crop.Top - crop.Bottom);
            if (shown.Width <= 0 || shown.Height <= 0 || _ink.ScreenToInk(shown) is not { } viewbox)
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
