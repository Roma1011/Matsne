using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.Live;

public enum Scene
{
    Window,
    WindowAndCamera,
    Camera,
}

/// <summary>Shows the newest frame of a <see cref="FrameSlot"/> in an Image, scaled with high-quality filtering.</summary>
public sealed class FrameView
{
    private WriteableBitmap? _bitmap;
    private FrameSlot? _source;
    private long _seen;

    public FrameView()
    {
        RenderOptions.SetBitmapScalingMode(Image, BitmapScalingMode.HighQuality);
    }

    public Image Image { get; } = new() { Stretch = Stretch.Uniform };

    public FrameSlot? Source
    {
        get => _source;
        set
        {
            _source = value;
            _seen = 0;
            _bitmap = null;
            Image.Source = null;
        }
    }

    /// <summary>Copies a newer frame in, if there is one; true when the picture changed.</summary>
    public bool Update()
    {
        if (_source is null) return false;
        return _source.TryRead(ref _seen, (pixels, width, height) =>
        {
            if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
            {
                // Bgr32: the alpha byte is ignored, so windows that leave it at 0 don't turn transparent.
                _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                Image.Source = _bitmap;
            }
            _bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        });
    }
}

/// <summary>
/// The students' picture: a 1920×1080 stage, scaled to the window. Google Meet shares this window.
/// Unlike the control panel it is not hidden from capture, since sharing it is its purpose.
/// </summary>
public sealed class StudentWindow : Window
{
    public const int StageWidth = 1920, StageHeight = 1080;
    private const double CornerWidth = 416, CornerHeight = 234, CornerMargin = 28, CornerRadius = 14;

    private readonly FrameView _windowView = new();
    private readonly FrameView _cameraView = new();
    private readonly Border _corner;
    private Scene _scene;

    public StudentWindow()
    {
        Title = "Teaching Studio — students' view";
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/TeachingStudioLive;component/Assets/TeachingStudio.ico"));
        Background = Brushes.Black;
        Width = 960;
        Height = 540;
        UseLayoutRounding = true;

        _cameraView.Image.Stretch = Stretch.UniformToFill;
        _cameraView.Image.RenderTransformOrigin = new Point(0.5, 0.5);
        _corner = new Border { Child = _cameraView.Image, ClipToBounds = true, Background = Brushes.Black };
        Stage = new Grid
        {
            Width = StageWidth,
            Height = StageHeight,
            Background = Brushes.Black,
            ClipToBounds = true,
            Children = { _windowView.Image, _corner },
        };
        Content = new Viewbox { Child = Stage, Stretch = Stretch.Uniform };
        SetScene(Scene.Window);

        CompositionTarget.Rendering += OnRendering;
        Closed += (_, _) => CompositionTarget.Rendering -= OnRendering;
    }

    /// <summary>The 1920×1080 composition itself (for tests: render it to a picture).</summary>
    public Grid Stage { get; }

    /// <summary>Screen refreshes in which the picture changed.</summary>
    public long FramesDrawn { get; private set; }

    public Scene Scene => _scene;

    public void SetSources(FrameSlot? window, FrameSlot? camera)
    {
        if (_windowView.Source != window) _windowView.Source = window;
        if (_cameraView.Source != camera) _cameraView.Source = camera;
    }

    public bool MirrorCamera
    {
        set => _cameraView.Image.RenderTransform = value ? new ScaleTransform(-1, 1) : Transform.Identity;
    }

    public void SetScene(Scene scene)
    {
        _scene = scene;
        _windowView.Image.Visibility = scene == Scene.Camera ? Visibility.Collapsed : Visibility.Visible;
        _corner.Visibility = scene == Scene.Window ? Visibility.Collapsed : Visibility.Visible;
        if (scene == Scene.WindowAndCamera)
        {
            _corner.Width = CornerWidth;
            _corner.Height = CornerHeight;
            _corner.Margin = new Thickness(CornerMargin);
            _corner.HorizontalAlignment = HorizontalAlignment.Right;
            _corner.VerticalAlignment = VerticalAlignment.Bottom;
            _corner.Clip = new RectangleGeometry(new Rect(0, 0, CornerWidth, CornerHeight), CornerRadius, CornerRadius);
        }
        else
        {
            _corner.Width = StageWidth;
            _corner.Height = StageHeight;
            _corner.Margin = new Thickness(0);
            _corner.HorizontalAlignment = HorizontalAlignment.Stretch;
            _corner.VerticalAlignment = VerticalAlignment.Stretch;
            _corner.Clip = null;
        }
    }

    /// <summary>Sizes the window so its content is exactly <paramref name="width"/>×<paramref name="height"/> screen pixels.</summary>
    public (int Width, int Height) SetContentPixels(int width, int height)
    {
        var handle = new WindowInteropHelper(this).Handle;
        return handle == IntPtr.Zero ? (0, 0) : WindowGeometry.SetClientSize(handle, width, height);
    }

    /// <summary>Copies new frames in; called by WPF once per screen refresh.</summary>
    public bool Refresh()
    {
        var changed = _windowView.Update() | _cameraView.Update();
        if (changed) FramesDrawn++;
        return changed;
    }

    private void OnRendering(object? sender, EventArgs e) => Refresh();
}
