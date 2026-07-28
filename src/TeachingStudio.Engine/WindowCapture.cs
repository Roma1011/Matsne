using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// Captures one window with Windows Graphics Capture, the API OBS uses for window capture: only that
/// window's own pixels, also while other windows cover it, never the desktop or notifications.
/// Frames arrive in <see cref="Frames"/>, cropped to the client area like OBS's "client area" option.
/// </summary>
public sealed unsafe class WindowCapture : IDisposable
{
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid IID_IDirect3D11CaptureFramePoolStatics2 = new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
    private static readonly Guid IID_IGraphicsCaptureSession2 = new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
    private static readonly Guid IID_IGraphicsCaptureSession3 = new("f2cdd966-22ae-5ea1-9596-3a289344c3be");
    private static readonly Guid IID_IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private readonly Thread _thread;
    private volatile bool _stop;

    public WindowCapture(IntPtr window, bool showCursor = true, bool clientAreaOnly = true)
    {
        Window = window;
        ShowCursor = showCursor;
        ClientAreaOnly = clientAreaOnly;
        _thread = new Thread(Run) { IsBackground = true, Name = "Window capture" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public IntPtr Window { get; }
    public bool ShowCursor { get; }
    public bool ClientAreaOnly { get; }
    public FrameSlot Frames { get; } = new();

    /// <summary>Why capturing stopped, in words; null while it runs.</summary>
    public string? Error { get; private set; }

    /// <summary>Milliseconds the last frame took to copy from the GPU (average of the last 30).</summary>
    public double CopyMilliseconds { get; private set; }

    public void Start() => _thread.Start();

    public void Dispose()
    {
        _stop = true;
        if (_thread.IsAlive) _thread.Join(2000);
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
        var (device, context) = D3D11.CreateDevice();
        IntPtr winrtDevice = 0, item = 0, pool = 0, session = 0, staging = 0;
        uint stagingWidth = 0, stagingHeight = 0;
        timeBeginPeriod(1); // sleep in 1 ms steps instead of 15.6 ms while waiting for frames
        try
        {
            winrtDevice = D3D11.ToWinRTDevice(device);

            var interop = WinRT.GetFactory("Windows.Graphics.Capture.GraphicsCaptureItem", IID_IGraphicsCaptureItemInterop);
            try
            {
                var iid = IID_IGraphicsCaptureItem;
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(interop)[3])(interop, Window, &iid, &item),
                    "Capturing this window");
            }
            finally
            {
                Marshal.Release(interop);
            }

            SizeInt32 size;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)Com.Vtbl(item)[7])(item, &size), "Reading the window size");

            var statics = WinRT.GetFactory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", IID_IDirect3D11CaptureFramePoolStatics2);
            try
            {
                // CreateFreeThreaded: frames can be taken from this thread without a dispatcher.
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, IntPtr*, int>)Com.Vtbl(statics)[6])(
                    statics, winrtDevice, (int)D3D11.FormatBgra8, 2, size, &pool), "Creating the frame pool");
            }
            finally
            {
                Marshal.Release(statics);
            }

            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Com.Vtbl(pool)[10])(pool, item, &session), "Starting a capture session");
            SetFlag(session, IID_IGraphicsCaptureSession2, ShowCursor); // IsCursorCaptureEnabled
            SetFlag(session, IID_IGraphicsCaptureSession3, false);      // IsBorderRequired: no yellow frame on the teacher's screen
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(session)[6])(session), "Starting the capture");

            var poolSize = size;
            var copyTimes = new Queue<double>();
            var watch = new Stopwatch();
            while (!_stop)
            {
                // Take the newest frame; older ones waiting in the pool are dropped.
                IntPtr frame = 0, next;
                while (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(pool)[7])(pool, &next) >= 0 && next != 0)
                {
                    if (frame != 0) Marshal.Release(frame);
                    frame = next;
                }
                if (frame == 0)
                {
                    if (!IsWindow(Window))
                    {
                        Error = "The window was closed.";
                        return;
                    }
                    Thread.Sleep(1);
                    continue;
                }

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
                    var width = (uint)Math.Min(content.Width, (int)desc.Width);
                    var height = (uint)Math.Min(content.Height, (int)desc.Height);
                    var box = (ClientAreaOnly ? ClientBox(Window, width, height) : null) ?? new Box { Right = width, Bottom = height, Back = 1 };
                    var w = box.Right - box.Left;
                    var h = box.Bottom - box.Top;
                    if (w > 0 && h > 0)
                    {
                        watch.Restart();
                        if (staging == 0 || stagingWidth != w || stagingHeight != h)
                        {
                            Com.Release(ref staging);
                            staging = D3D11.CreateStagingTexture(device, w, h);
                            (stagingWidth, stagingHeight) = (w, h);
                        }
                        D3D11.CopyRegion(context, staging, texture, box);
                        var mapped = D3D11.Map(context, staging);
                        try
                        {
                            Frames.Write((byte*)mapped.Data, (int)mapped.RowPitch, (int)w, (int)h);
                        }
                        finally
                        {
                            D3D11.Unmap(context, staging);
                        }
                        copyTimes.Enqueue(watch.Elapsed.TotalMilliseconds);
                        if (copyTimes.Count > 30) copyTimes.Dequeue();
                        CopyMilliseconds = copyTimes.Average();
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
        }
        finally
        {
            timeEndPeriod(1);
            Close(session);
            Close(pool);
            Com.Release(ref session);
            Com.Release(ref pool);
            Com.Release(ref staging);
            Com.Release(ref item);
            Com.Release(ref winrtDevice);
            Com.Release(ref context);
            Com.Release(ref device);
        }
    }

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
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref Point point);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out Rect value, int size);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
