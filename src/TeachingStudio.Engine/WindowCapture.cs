using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// Captures one window with Windows Graphics Capture, the API OBS uses for window capture: only that
/// window's own pixels, also while other windows cover it, never the desktop or notifications.
/// Frames arrive in <see cref="Frames"/>, cropped to the client area like OBS's "client area" option and then by
/// <see cref="SetCrop"/> (PowerPoint's black bars, for example).
/// <para>
/// Every new frame is first copied on the GPU, which costs the CPU nothing. Only while <see cref="Active"/> (the
/// window is on air) is it also read back into <see cref="Frames"/>, up to some 70 times a second; otherwise at most once a second.
/// Switching a window on air therefore shows its newest picture at once, even when it has not changed since.
/// </para>
/// </summary>
public sealed unsafe class WindowCapture : IDisposable
{
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid IID_IDirect3D11CaptureFramePoolStatics2 = new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
    private static readonly Guid IID_IGraphicsCaptureSession2 = new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
    private static readonly Guid IID_IGraphicsCaptureSession3 = new("f2cdd966-22ae-5ea1-9596-3a289344c3be");
    private static readonly Guid IID_IGraphicsCaptureSession5 = new("67c0ea62-1f85-5061-925a-239be0ac09cb");
    private static readonly Guid IID_IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    /// <summary>
    /// Newer versions of Windows leave out every picture that comes less than 1/60 second after the one before, so that of a
    /// window drawn 60 times a second only some 45 arrive. This is the shortest time between two pictures instead, in 100 ns units.
    /// </summary>
    private const long ShortestInterval = 10_000;
    /// <summary>On air, a window is read back at most this often: a little more than 60 times a second, however fast it is drawn.</summary>
    private const long OnAirReadMilliseconds = 14;
    /// <summary>For a video, which takes the pictures one after the other, however unevenly they come.</summary>
    private const long VideoReadMilliseconds = 7, HalvedVideoReadMilliseconds = 28;
    /// <summary>A window that is not on air is read back at most this often.</summary>
    private const long IdleReadMilliseconds = 1000;
    /// <summary>
    /// After the window changed its size, Windows sends a picture of the new size only when the program paints again,
    /// which a still window may never do. After this time without one, a fresh picture is fetched.
    /// </summary>
    private const long FreshPictureMilliseconds = 100;
    /// <summary>A picture that still does not have the window's size after so many attempts is taken as it is.</summary>
    private const int FreshPictureAttempts = 3;

    private readonly Thread _thread;
    private readonly bool _forVideo;
    private volatile bool _stop;
    private volatile bool _active = true;
    private volatile bool _isHalved;
    private volatile CropValues _crop = new(0, 0, 0, 0);

    private sealed record CropValues(int Left, int Top, int Right, int Bottom);

    /// <param name="window">The window.</param>
    /// <param name="showCursor">The mouse pointer is in the picture.</param>
    /// <param name="clientAreaOnly">Without its title bar and borders.</param>
    /// <param name="forVideo">Every picture counts, not only the newest: <see cref="Frames"/> keeps three.</param>
    public WindowCapture(IntPtr window, bool showCursor = true, bool clientAreaOnly = true, bool forVideo = false) : this(window, showCursor, clientAreaOnly, forVideo, null) { }

    /// <param name="card">The pictures stay on this graphics card, in <see cref="CardPictures"/>, and <see cref="Frames"/> stays empty.</param>
    /// <param name="isPart">The window is one part of a larger picture: every picture is kept, with its time, so that it can be matched with the others.</param>
    internal WindowCapture(IntPtr window, GraphicsCard card, bool isPart = false) : this(window, showCursor: false, clientAreaOnly: true, forVideo: true, card, isPart) { }

    private WindowCapture(IntPtr window, bool showCursor, bool clientAreaOnly, bool forVideo, GraphicsCard? card, bool isPart = false)
    {
        _card = card;
        _isPart = isPart;
        CardPictures = card is null ? null : new CardPictures(card, isPart ? 8 : 3);
        Frames = new FrameSlot(forVideo ? 3 : 1);
        _forVideo = forVideo;
        Window = window;
        ShowCursor = showCursor;
        ClientAreaOnly = clientAreaOnly;
        _thread = new Thread(Run) { IsBackground = true, Name = "Window capture", Priority = forVideo ? ThreadPriority.AboveNormal : ThreadPriority.Normal };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    private readonly GraphicsCard? _card;
    private readonly bool _isPart;

    /// <summary>The newest pictures, when they stay on the graphics card.</summary>
    internal CardPictures? CardPictures { get; }

    private long ReadMilliseconds =>
        _isPart ? 0 : !_active ? IdleReadMilliseconds : !_forVideo ? OnAirReadMilliseconds : IsHalved ? HalvedVideoReadMilliseconds : VideoReadMilliseconds;

    /// <summary>The video takes only every second picture just now (see <see cref="Pace"/>), so fewer are read.</summary>
    internal bool IsHalved { get => _isHalved; set => _isHalved = value; }

    /// <summary>The window is on air: every new frame is read into <see cref="Frames"/> at once.</summary>
    public bool Active
    {
        get => _active;
        set => _active = value;
    }

    /// <summary>Pixels cut off each side of the client area; applies to the newest picture at once.</summary>
    public void SetCrop(int left, int top, int right, int bottom)
    {
        var crop = new CropValues(Math.Max(0, left), Math.Max(0, top), Math.Max(0, right), Math.Max(0, bottom));
        if (crop != _crop) _crop = crop;
    }

    /// <summary>The capture thread is still running (it ends when the window closes or capturing fails).</summary>
    public bool IsRunning => _thread.IsAlive && Error is null;

    public IntPtr Window { get; }
    public bool ShowCursor { get; }
    public bool ClientAreaOnly { get; }
    public FrameSlot Frames { get; }

    /// <summary>Why capturing stopped, in words; null while it runs.</summary>
    public string? Error { get; private set; }

    /// <summary>Milliseconds the last frame took to copy from the GPU (average of the last 30).</summary>
    public double CopyMilliseconds { get; private set; }

    public void Start() => _thread.Start();

    public void Dispose()
    {
        _stop = true;
        if (_thread.IsAlive) _thread.Join(2000);
        CardPictures?.Dispose();
    }

    private void Run()
    {
        try
        {
            Capture();
        }
        catch (Exception e)
        {
            Error = e is CaptureException ? "Window capture: " + e.Message : "Window capture stopped: " + e.Message;
        }
    }

    private void Capture()
    {
        WinRT.InitializeThread();
        var (device, context) = _card is null ? D3D11.CreateDevice() : (_card.Device, _card.Context);
        IntPtr winrtDevice = 0, item = 0, pool = 0, session = 0, staging = 0, latest = 0;
        uint stagingWidth = 0, stagingHeight = 0, latestWidth = 0, latestHeight = 0;
        FineTimer.Begin(); // sleep in 1 ms steps instead of 15.6 ms while waiting for frames
        try
        {
            winrtDevice = D3D11.ToWinRTDevice(device);
            OpenSession(winrtDevice, out item, out pool, out session, out var poolSize);

            long waitingSince = -1; // since when the picture does not have the window's size; -1: it does
            var attempts = 0;
            var copyTimes = new Queue<double>();
            var watch = new Stopwatch();
            var clock = Stopwatch.StartNew();
            var lastRead = long.MinValue / 2;
            var dirty = false;
            long drawnAt = 0;
            CropValues? readCrop = null;
            while (!_stop)
            {
                // Take the newest frame; older ones waiting in the pool are dropped.
                IntPtr frame = 0, next;
                while (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(pool)[7])(pool, &next) >= 0 && next != 0)
                {
                    if (frame != 0) Marshal.Release(frame);
                    frame = next;
                }
                if (frame == 0 && !IsWindow(Window))
                {
                    Error = "The window was closed.";
                    return;
                }

                // A new session always begins with the window's picture as it is now. (A minimized window has none.)
                if (frame == 0 && waitingSince >= 0 && clock.ElapsedMilliseconds - waitingSince >= FreshPictureMilliseconds && !IsIconic(Window))
                {
                    CloseSession(ref item, ref pool, ref session);
                    OpenSession(winrtDevice, out item, out pool, out session, out poolSize);
                    waitingSince = clock.ElapsedMilliseconds;
                    attempts++;
                    if (attempts > FreshPictureAttempts) waitingSince = -1;
                }

                if (frame != 0)
                {
                    SizeInt32 content;
                    IntPtr surface = 0, access = 0, texture = 0;
                    try
                    {
                        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)Com.Vtbl(frame)[8])(frame, &content), "Reading the frame size");
                        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(frame)[6])(frame, &surface), "Reading the frame");
                        access = Com.Query(surface, IID_IDirect3DDxgiInterfaceAccess, "Reading the frame");
                        var iid = IID_ID3D11Texture2D;
                        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(access)[3])(access, &iid, &texture), "Reading the frame");

                        var desc = D3D11.GetDesc(texture);
                        if (content.Width != poolSize.Width || content.Height != poolSize.Height) attempts = 0;
                        // Not the window's picture: only its icon-sized frame (while it is minimized or restored) or a
                        // corner of it (it grew, and this frame still has the old size). The picture before stays.
                        var partial = IsIconic(Window) || IsMuchSmaller((int)desc.Width, (int)desc.Height, content.Width, content.Height)
                            || (WindowSize(Window) is var (windowWidth, windowHeight) && IsMuchSmaller(content.Width, content.Height, windowWidth, windowHeight));
                        var whole = !partial && content.Width == poolSize.Width && content.Height == poolSize.Height;
                        waitingSince = whole || attempts > FreshPictureAttempts ? -1 : clock.ElapsedMilliseconds;
                        if (whole) attempts = 0;

                        var width = (uint)Math.Min(content.Width, (int)desc.Width);
                        var height = (uint)Math.Min(content.Height, (int)desc.Height);
                        var box = (ClientAreaOnly ? ClientBox(Window, width, height) : null) ?? new Box { Right = width, Bottom = height, Back = 1 };
                        var w = box.Right - box.Left;
                        var h = box.Bottom - box.Top;
                        if (w > 0 && h > 0 && (!partial || waitingSince < 0))
                        {
                            // GPU to GPU: the newest client area, kept until it is read back.
                            if (latest == 0 || latestWidth != w || latestHeight != h)
                            {
                                Com.Release(ref latest);
                                latest = D3D11.CreateGpuTexture(device, w, h);
                                (latestWidth, latestHeight) = (w, h);
                            }
                            D3D11.CopyRegion(context, latest, texture, box);
                            dirty = true;
                            long time = 0; // SystemRelativeTime
                            _ = ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Com.Vtbl(frame)[7])(frame, &time);
                            drawnAt = time;
                        }
                    }
                    finally
                    {
                        Com.Release(ref texture);
                        Com.Release(ref access);
                        Com.Release(ref surface);
                        Marshal.Release(frame);
                    }

                    // The window was resized: let the pool hand out frames of the new size.
                    if (content.Width != poolSize.Width || content.Height != poolSize.Height)
                    {
                        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, int>)Com.Vtbl(pool)[6])(
                            pool, winrtDevice, (int)D3D11.FormatBgra8, 2, content), "Resizing the frame pool");
                        poolSize = content;
                    }
                }

                // Read the newest picture back for the screen: at once while on air (or when the crop changed),
                // otherwise at most once a second.
                var crop = _crop;
                var due = (dirty && clock.ElapsedMilliseconds - lastRead >= ReadMilliseconds) || (latest != 0 && crop != readCrop);
                if (due && latest != 0)
                {
                    var left = (uint)Math.Min(crop.Left, (int)latestWidth - 1);
                    var top = (uint)Math.Min(crop.Top, (int)latestHeight - 1);
                    var right = (uint)Math.Max(left + 1, (int)latestWidth - crop.Right);
                    var bottom = (uint)Math.Max(top + 1, (int)latestHeight - crop.Bottom);
                    var w = right - left;
                    var h = bottom - top;
                    watch.Restart();
                    lastRead = clock.ElapsedMilliseconds;
                    if (CardPictures is { } onCard)
                    {
                        onCard.Write(latest, new Box { Left = left, Top = top, Right = right, Bottom = bottom, Back = 1 }, drawnAt);
                        (dirty, readCrop) = (false, crop);
                        continue;
                    }
                    if (staging == 0 || stagingWidth != w || stagingHeight != h)
                    {
                        Com.Release(ref staging);
                        staging = D3D11.CreateStagingTexture(device, w, h);
                        (stagingWidth, stagingHeight) = (w, h);
                    }
                    D3D11.CopyRegion(context, staging, latest, new Box { Left = left, Top = top, Right = right, Bottom = bottom, Back = 1 });
                    var mapped = D3D11.Map(context, staging);
                    try
                    {
                        Frames.Write((byte*)mapped.Data, (int)mapped.RowPitch, (int)w, (int)h);
                    }
                    finally
                    {
                        D3D11.Unmap(context, staging);
                    }
                    dirty = false;
                    readCrop = crop;
                    copyTimes.Enqueue(watch.Elapsed.TotalMilliseconds);
                    if (copyTimes.Count > 30) copyTimes.Dequeue();
                    CopyMilliseconds = copyTimes.Average();
                }

                // Waiting for the next frame: 1 ms steps on air, a little longer for windows that are not shown.
                if (frame == 0) Thread.Sleep(_active ? 1 : 4);
            }
        }
        finally
        {
            FineTimer.End();
            CloseSession(ref item, ref pool, ref session);
            Com.Release(ref staging);
            Com.Release(ref latest);
            Com.Release(ref winrtDevice);
            if (_card is null)
            {
                Com.Release(ref context);
                Com.Release(ref device);
            }
        }
    }

    private void OpenSession(IntPtr winrtDevice, out IntPtr item, out IntPtr pool, out IntPtr session, out SizeInt32 size)
    {
        IntPtr newItem = 0, newPool = 0, newSession = 0;
        SizeInt32 newSize;
        try
        {
            var interop = WinRT.GetFactory("Windows.Graphics.Capture.GraphicsCaptureItem", IID_IGraphicsCaptureItemInterop);
            try
            {
                var iid = IID_IGraphicsCaptureItem;
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(interop)[3])(interop, Window, &iid, &newItem),
                    "Capturing this window");
            }
            finally
            {
                Marshal.Release(interop);
            }

            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)Com.Vtbl(newItem)[7])(newItem, &newSize), "Reading the window size");

            var statics = WinRT.GetFactory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", IID_IDirect3D11CaptureFramePoolStatics2);
            try
            {
                // CreateFreeThreaded: frames can be taken from this thread without a dispatcher.
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, IntPtr*, int>)Com.Vtbl(statics)[6])(
                    statics, winrtDevice, (int)D3D11.FormatBgra8, 2, newSize, &newPool), "Creating the frame pool");
            }
            finally
            {
                Marshal.Release(statics);
            }

            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Com.Vtbl(newPool)[10])(newPool, newItem, &newSession), "Starting a capture session");
            SetFlag(newSession, IID_IGraphicsCaptureSession2, ShowCursor); // IsCursorCaptureEnabled
            SetFlag(newSession, IID_IGraphicsCaptureSession3, false);      // IsBorderRequired: no yellow frame on the teacher's screen
            if (Com.TryQuery(newSession, IID_IGraphicsCaptureSession5) is var pace && pace != 0) // MinUpdateInterval; older versions of Windows have no limit
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Vtbl(pace)[7])(pace, ShortestInterval);
                Marshal.Release(pace);
            }
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(newSession)[6])(newSession), "Starting the capture");
        }
        catch
        {
            CloseSession(ref newItem, ref newPool, ref newSession);
            throw;
        }
        (item, pool, session, size) = (newItem, newPool, newSession, newSize);
    }

    private static void CloseSession(ref IntPtr item, ref IntPtr pool, ref IntPtr session)
    {
        Close(session);
        Close(pool);
        Com.Release(ref session);
        Com.Release(ref pool);
        Com.Release(ref item);
    }

    /// <summary>More than rounding or a step of resizing by hand: a tenth or more is missing.</summary>
    private static bool IsMuchSmaller(int width, int height, int thanWidth, int thanHeight) => width * 10L < thanWidth * 9L || height * 10L < thanHeight * 9L;

    /// <summary>The window's size on the screen without its invisible borders, as in the captured frames; null when unknown.</summary>
    private static (int Width, int Height)? WindowSize(IntPtr window) =>
        DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var frame, Marshal.SizeOf<Rect>()) == 0
            ? (frame.Right - frame.Left, frame.Bottom - frame.Top)
            : null;

    /// <summary>The part of the captured frame that is the client area (OBS's "client area" option).</summary>
    private static Box? ClientBox(IntPtr window, uint width, uint height)
    {
        if (!GetClientRect(window, out var client) || client.Left != 0 || client.Top != 0 || client.Right <= 0 || client.Bottom <= 0) return null;
        if (DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var frame, Marshal.SizeOf<Rect>()) != 0) return null;
        var origin = new Point();
        if (!ClientToScreen(window, ref origin)) return null;
        var left = (uint)Math.Max(0, origin.X - frame.Left);
        var top = (uint)Math.Max(0, origin.Y - frame.Top);
        if (left >= width || top >= height) return null;
        var right = left + Math.Min(width - left, (uint)client.Right);
        var bottom = top + Math.Min(height - top, (uint)client.Bottom);
        return new Box { Left = left, Top = top, Right = right, Bottom = bottom, Back = 1 };
    }

    private static void SetFlag(IntPtr session, Guid iid, bool value)
    {
        var p = Com.TryQuery(session, iid);
        if (p == 0) return; // older Windows: the default applies
        ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)Com.Vtbl(p)[7])(p, value ? (byte)1 : (byte)0);
        Marshal.Release(p);
    }

    private static void Close(IntPtr obj)
    {
        if (obj == 0) return;
        var closable = Com.TryQuery(obj, IID_IClosable);
        if (closable == 0) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(closable)[6])(closable);
        Marshal.Release(closable);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref Point point);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out Rect value, int size);
}
