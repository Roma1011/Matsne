using TeachingStudio.Core.Obs;
using TeachingStudio.Engine;

namespace TeachingStudio.Core.Studio;

/// <summary>One window source as the built-in engine captures it.</summary>
public sealed class WindowFeed
{
    internal WindowFeed(WindowCapture capture, bool cursor)
    {
        Capture = capture;
        Cursor = cursor;
    }

    internal WindowCapture Capture { get; }
    internal bool Cursor { get; }
    internal DateTime Started { get; } = DateTime.UtcNow;

    public IntPtr Window => Capture.Window;
    public FrameSlot Frames => Capture.Frames;
    /// <summary>What is cut off the window's client area (PowerPoint's black bars plus the source's own crop).</summary>
    public Crop Crop { get; internal set; }
    /// <summary>Why capturing stopped, in words; null while it runs.</summary>
    public string? Error => Capture.Error;
}

/// <summary>One camera source as the built-in engine captures it.</summary>
public sealed class CameraFeed
{
    private long _lastSequence;
    private DateTime _lastCount = DateTime.UtcNow;

    internal CameraFeed(CameraCapture capture)
    {
        Capture = capture;
    }

    internal CameraCapture Capture { get; }
    internal DateTime Started { get; } = DateTime.UtcNow;

    public FrameSlot Frames => Capture.Frames;
    /// <summary>The camera that was opened; null while it is still being found.</summary>
    public string? CameraName => Capture.Camera?.Name;
    /// <summary>The chosen camera is not connected, so another connected one is shown.</summary>
    public bool IsSubstitute => Capture.IsSubstitute;
    /// <summary>The camera's own format, for example "1920×1080 NV12 30 fps".</summary>
    public string? Format => Capture.Format;
    public string? Error => Capture.Error;
    /// <summary>The background is blurred. No picture is shown without the blur while this is on.</summary>
    public bool Blur => Capture.Blur;
    /// <summary>Why the blur cannot run (and the camera shows nothing); null while it can.</summary>
    public string? BlurError => Capture.BlurError;

    /// <summary>Pictures per second since the last call (cameras slow down in dim light).</summary>
    public double MeasureFps()
    {
        var now = DateTime.UtcNow;
        var sequence = Frames.Sequence;
        var seconds = (now - _lastCount).TotalSeconds;
        var fps = seconds > 0.2 ? (sequence - _lastSequence) / seconds : 0;
        _lastSequence = sequence;
        _lastCount = now;
        return fps;
    }
}

/// <summary>
/// The captures of the built-in engine: one per window source whose window is open, and the camera while a live
/// scene shows it. Windows that are not on air keep being captured on the GPU, so switching scenes is instant.
/// All methods are called on the UI thread; the captures run on threads of their own.
/// </summary>
public sealed class LiveCapture : IDisposable
{
    /// <summary>A camera no scene shows any more is released after this long (quick scene switches keep it on).</summary>
    private static readonly TimeSpan CameraReleaseDelay = TimeSpan.FromSeconds(3);
    /// <summary>A camera that failed (busy in another app, unplugged), or a window whose capture failed, is tried again this often.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(10);

    private readonly Dictionary<string, WindowFeed> _windows = new();
    private readonly Dictionary<string, CameraFeed> _cameras = new();
    private readonly Dictionary<string, DateTime> _cameraUnwantedSince = new();
    /// <summary>The camera that has been giving pictures since the source was last switched on.</summary>
    private readonly Dictionary<string, string> _cameraShown = new();

    /// <summary>A feed was started, replaced or stopped: what the students' view shows has to be looked up again.</summary>
    public event Action? FeedsChanged;

    public WindowFeed? WindowOf(string sourceId) => _windows.GetValueOrDefault(sourceId);

    public CameraFeed? CameraOf(string sourceId) => _cameras.GetValueOrDefault(sourceId);

    /// <summary>Captures <paramref name="window"/> for a source (or keeps capturing it) with this crop and cursor setting.</summary>
    public void ShowWindow(string sourceId, IntPtr window, Crop crop, bool cursor)
    {
        // The same window is kept; one whose capture failed is tried again now and then, not on every pass.
        if (_windows.TryGetValue(sourceId, out var feed) && feed.Window == window && feed.Cursor == cursor &&
            (feed.Capture.IsRunning || DateTime.UtcNow - feed.Started < RetryInterval))
        {
            if (feed.Crop != crop) SetCrop(feed, crop);
            return;
        }
        var active = feed?.Capture.Active ?? false;
        if (feed is not null) Stop(feed);
        var capture = new WindowCapture(window, cursor) { Active = active };
        feed = new WindowFeed(capture, cursor);
        SetCrop(feed, crop);
        _windows[sourceId] = feed;
        capture.Start();
        FeedsChanged?.Invoke();
    }

    public void StopWindow(string sourceId)
    {
        if (!_windows.Remove(sourceId, out var feed)) return;
        Stop(feed);
        FeedsChanged?.Invoke();
    }

    /// <summary>
    /// Marks the window sources the live scene shows: their every new picture is read at once; the others are read
    /// at most once a second.
    /// </summary>
    public void SetOnAir(IReadOnlySet<string> sourceIds)
    {
        foreach (var (id, feed) in _windows) feed.Capture.Active = sourceIds.Contains(id);
    }

    /// <summary>
    /// Opens the camera of a camera source while it is <paramref name="wanted"/> (a live scene shows it), with the
    /// camera whose name contains <paramref name="nameHint"/>; releases it a few seconds after it is no longer wanted.
    /// A camera that failed is tried again every <see cref="RetryInterval"/>.
    /// <para>
    /// When the chosen camera is not connected as the camera is switched on, the first connected one is used, as OBS
    /// does in Set up studio. But a camera that was showing and then stops (pulled out to be off screen, say) is never
    /// replaced by another one: only the same camera, or the chosen one, comes back until it is switched on again.
    /// The same holds for a camera that is only <paramref name="paused"/> (a break): it was not switched off.
    /// </para>
    /// </summary>
    public void SetCamera(string sourceId, string? nameHint, bool wanted, bool blur = false, bool paused = false)
    {
        var now = DateTime.UtcNow;
        _cameras.TryGetValue(sourceId, out var feed);
        if (!wanted)
        {
            if (!paused) _cameraShown.Remove(sourceId);
            else if (feed is { CameraName: { } showing } && feed.Frames.Sequence > 0) _cameraShown[sourceId] = showing;
            if (feed is null) return;
            if (!_cameraUnwantedSince.TryGetValue(sourceId, out var since)) _cameraUnwantedSince[sourceId] = since = now;
            if (now - since >= CameraReleaseDelay || feed.Error is not null) StopCamera(sourceId);
            return;
        }

        _cameraUnwantedSince.Remove(sourceId);
        var hint = string.IsNullOrWhiteSpace(nameHint) ? null : nameHint.Trim();
        if (feed is not null)
        {
            var sameCamera = string.Equals(feed.Capture.NameHint, hint, StringComparison.OrdinalIgnoreCase);
            if (sameCamera && (feed.Capture.IsRunning || now - feed.Started < RetryInterval))
            {
                feed.Capture.Blur = blur;
                return;
            }
            if (!sameCamera) _cameraShown.Remove(sourceId);
            else if (feed.Frames.Sequence > 0 && feed.CameraName is { } name) _cameraShown[sourceId] = name;
            StopCamera(sourceId);
        }
        var shown = _cameraShown.GetValueOrDefault(sourceId);
        var capture = new CameraCapture(hint, substitute: name => shown is null || name.Equals(shown, StringComparison.OrdinalIgnoreCase))
        {
            Blur = blur,
        };
        _cameras[sourceId] = new CameraFeed(capture);
        capture.Start();
        FeedsChanged?.Invoke();
    }

    public void StopCamera(string sourceId)
    {
        _cameraUnwantedSince.Remove(sourceId);
        if (!_cameras.Remove(sourceId, out var feed)) return;
        // Closing a camera can wait for its next picture; the screen does not wait for that.
        Task.Run(feed.Capture.Dispose);
        FeedsChanged?.Invoke();
    }

    /// <summary>Stops the captures of sources that no longer exist.</summary>
    public void Retain(IEnumerable<string> sourceIds)
    {
        var keep = sourceIds.ToHashSet();
        foreach (var id in _windows.Keys.Where(id => !keep.Contains(id)).ToList()) StopWindow(id);
        foreach (var id in _cameras.Keys.Where(id => !keep.Contains(id)).ToList()) StopCamera(id);
    }

    public void StopAll()
    {
        foreach (var id in _windows.Keys.ToList()) StopWindow(id);
        foreach (var id in _cameras.Keys.ToList()) StopCamera(id);
    }

    public void Dispose() => StopAll();

    private static void SetCrop(WindowFeed feed, Crop crop)
    {
        feed.Crop = crop;
        feed.Capture.SetCrop(crop.Left, crop.Top, crop.Right, crop.Bottom);
    }

    private static void Stop(WindowFeed feed) => feed.Capture.Dispose();
}
