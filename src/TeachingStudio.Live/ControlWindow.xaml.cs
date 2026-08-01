using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.Live;

public partial class ControlWindow : Window
{
    private sealed record WindowChoice(WindowInfo? Info)
    {
        public override string ToString() => Info is null ? "(no window)" : $"{Info.ExeName} — {Info.Title}{(Info.IsMinimized ? "  (minimized)" : "")}";
    }

    private sealed record CameraChoice(CameraInfo? Info)
    {
        public override string ToString() => Info?.Name ?? "(no camera)";
    }

    private sealed record SizeChoice(string Name, int Width, int Height)
    {
        public override string ToString() => Name;
    }

    private readonly WindowEnumerator _windows = new();
    private readonly DispatcherTimer _statsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Process _process = Process.GetCurrentProcess();
    private WindowCapture? _window;
    private CameraCapture? _camera;
    private StudentWindow? _view;
    private bool _ready;

    // Per-second statistics.
    private long _lastWindowFrames, _lastCameraFrames, _lastDrawn;
    private TimeSpan _lastCpu;
    private DateTime _lastSample = DateTime.UtcNow;

    public ControlWindow()
    {
        InitializeComponent();
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/TeachingStudioLive;component/Assets/TeachingStudio.ico"));
        SizeList.ItemsSource = new[]
        {
            new SizeChoice("1920×1080 pixels", 1920, 1080),
            new SizeChoice("1280×720 pixels", 1280, 720),
            new SizeChoice("960×540 pixels", 960, 540),
        };
        SizeList.SelectedIndex = 0;
        CameraList.ItemsSource = new[] { new CameraChoice(null) };
        CameraList.SelectedIndex = 0;

        // The control panel itself never shows up in Meet, OBS or screenshots.
        SourceInitialized += (_, _) => WindowGeometry.ExcludeFromCapture(new WindowInteropHelper(this).Handle);
        Loaded += async (_, _) =>
        {
            RefreshWindows();
            _ready = true;
            await LoadCamerasAsync();
        };
        Closed += (_, _) =>
        {
            _statsTimer.Stop();
            _view?.Close();
            _window?.Dispose();
            _camera?.Dispose();
        };
        _statsTimer.Tick += (_, _) => UpdateStats();
        _statsTimer.Start();
        _lastCpu = _process.TotalProcessorTime;
    }

    public Scene SelectedScene =>
        SceneCamera.IsChecked == true ? Scene.Camera : SceneWindowCamera.IsChecked == true ? Scene.WindowAndCamera : Scene.Window;

    private void RefreshWindows()
    {
        var selected = (WindowList.SelectedItem as WindowChoice)?.Info?.Handle;
        var own = Environment.ProcessId;
        var choices = new List<WindowChoice> { new(null) };
        choices.AddRange(_windows.GetWindows().Where(w => w.ProcessId != own).Select(w => new WindowChoice(w)));
        WindowList.ItemsSource = choices;
        WindowList.SelectedItem = choices.FirstOrDefault(c => c.Info?.Handle == selected) ?? choices[0];
    }

    private async Task LoadCamerasAsync()
    {
        try
        {
            var cameras = await Task.Run(CameraCapture.List);
            CameraList.ItemsSource = new[] { new CameraChoice(null) }.Concat(cameras.Select(c => new CameraChoice(c))).ToList();
            CameraList.SelectedIndex = 0;
        }
        catch (Exception e)
        {
            StatsText.Text = "Cameras could not be listed: " + e.Message;
        }
    }

    private void StartWindowCapture()
    {
        _window?.Dispose();
        _window = null;
        if (WindowList.SelectedItem is WindowChoice { Info: { } info })
        {
            _window = new WindowCapture(info.Handle, CursorBox.IsChecked == true, ClientAreaBox.IsChecked == true);
            _window.Start();
        }
        _lastWindowFrames = 0;
        ConnectView();
    }

    private void StartCamera()
    {
        _camera?.Dispose();
        _camera = null;
        if (CameraList.SelectedItem is CameraChoice { Info: { } info })
        {
            _camera = new CameraCapture(info);
            _camera.Start();
        }
        _lastCameraFrames = 0;
        ConnectView();
    }

    private void ConnectView()
    {
        if (_view is null) return;
        _view.SetSources(_window?.Frames, _camera?.Frames);
        _view.SetScene(SelectedScene);
        _view.MirrorCamera = MirrorBox.IsChecked == true;
    }

    private void OnRefreshWindows(object sender, RoutedEventArgs e) => RefreshWindows();

    private void OnWindowChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready) StartWindowCapture();
    }

    private void OnCameraChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready) StartCamera();
    }

    private void OnCaptureOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_ready) StartWindowCapture();
    }

    private void OnSceneChanged(object sender, RoutedEventArgs e) => ConnectView();

    private void OnMirrorChanged(object sender, RoutedEventArgs e) => ConnectView();

    private void OnSizeChanged(object sender, SelectionChangedEventArgs e) => SizeView();

    private void OnToggleView(object sender, RoutedEventArgs e)
    {
        if (_view is not null)
        {
            _view.Close();
            return;
        }
        _view = new StudentWindow();
        _view.Closed += (_, _) =>
        {
            _view = null;
            ViewButton.Content = "Open students' view";
        };
        ConnectView();
        _view.Show();
        SizeView();
        ViewButton.Content = "Close students' view";
        _lastDrawn = 0;
    }

    private void SizeView()
    {
        if (_view is null || SizeList.SelectedItem is not SizeChoice size) return;
        _view.SetContentPixels(size.Width, size.Height);
    }

    private void UpdateStats()
    {
        var now = DateTime.UtcNow;
        var seconds = Math.Max(0.001, (now - _lastSample).TotalSeconds);
        _lastSample = now;
        _process.Refresh();
        var cpu = _process.TotalProcessorTime;
        var cpuPercent = (cpu - _lastCpu).TotalSeconds / seconds / Environment.ProcessorCount * 100;
        _lastCpu = cpu;

        var lines = new List<string>();
        if (_window is null) lines.Add("Window   none");
        else
        {
            var frames = _window.Frames.Sequence;
            var (w, h) = _window.Frames.Size;
            lines.Add(_window.Error ?? $"Window   {w}×{h}, {(frames - _lastWindowFrames) / seconds:0} new frames/s, copy {_window.CopyMilliseconds:0.0} ms");
            _lastWindowFrames = frames;
        }
        if (_camera is null) lines.Add("Camera   none");
        else
        {
            var frames = _camera.Frames.Sequence;
            lines.Add(_camera.Error ?? $"Camera   {_camera.Format ?? "starting…"}, {(frames - _lastCameraFrames) / seconds:0} frames/s");
            _lastCameraFrames = frames;
        }
        if (_view is null) lines.Add("Students' view closed");
        else
        {
            var drawn = _view.FramesDrawn;
            var handle = new WindowInteropHelper(_view).Handle;
            var size = WindowGeometry.GetClientScreenRect(handle);
            lines.Add($"View     {size?.Width}×{size?.Height} px, {(drawn - _lastDrawn) / seconds:0} pictures/s");
            _lastDrawn = drawn;
        }
        lines.Add($"CPU      {cpuPercent:0.0}% of the PC, {_process.WorkingSet64 / 1_048_576} MB memory");
        StatsText.Text = string.Join(Environment.NewLine, lines);
    }
}
