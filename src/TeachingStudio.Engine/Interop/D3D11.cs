using System.Runtime.InteropServices;

namespace TeachingStudio.Engine.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct SizeInt32
{
    public int Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Texture2DDesc
{
    public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MappedSubresource
{
    public IntPtr Data;
    public uint RowPitch, DepthPitch;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Box
{
    public uint Left, Top, Front, Right, Bottom, Back;
}

/// <summary>The few Direct3D 11 calls the capture needs: a device, copies of a frame on the GPU and for the CPU, Map/Unmap.</summary>
internal static unsafe class D3D11
{
    public const uint FormatBgra8 = 87; // DXGI_FORMAT_B8G8R8A8_UNORM, also DirectXPixelFormat.B8G8R8A8UIntNormalized

    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_IDirect3DDevice = new("a37624ab-8d5f-4650-9d3e-9eae3d9bc670");
    private static readonly Guid IID_ID3D10Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");

    /// <summary>A hardware device (WARP when there is no usable GPU) that WGC may use from its own threads.</summary>
    public static (IntPtr Device, IntPtr Context) CreateDevice()
    {
        const int Hardware = 1, Warp = 5;
        const uint BgraSupport = 0x20, SdkVersion = 7;
        var hr = D3D11CreateDevice(IntPtr.Zero, Hardware, IntPtr.Zero, BgraSupport, IntPtr.Zero, 0, SdkVersion, out var device, out _, out var context);
        if (hr < 0) hr = D3D11CreateDevice(IntPtr.Zero, Warp, IntPtr.Zero, BgraSupport, IntPtr.Zero, 0, SdkVersion, out device, out _, out context);
        Com.Check(hr, "Creating the Direct3D device");

        Protect(device);
        return (device, context);
    }

    /// <summary>A device of a real graphics card that can also process video. Throws when there is none.</summary>
    public static (IntPtr Device, IntPtr Context) CreateVideoDevice()
    {
        Com.Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20 | 0x800 /* BGRA and video */, IntPtr.Zero, 0, 7, out var device, out _, out var context), "Creating the Direct3D device");
        Protect(device);
        return (device, context);
    }

    private static void Protect(IntPtr device)
    {
        var multithread = Com.TryQuery(device, IID_ID3D10Multithread);
        if (multithread == IntPtr.Zero) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Com.Vtbl(multithread)[5])(multithread, 1); // SetMultithreadProtected
        Marshal.Release(multithread);
    }

    /// <summary>The same device as the WinRT IDirect3DDevice that Windows.Graphics.Capture takes.</summary>
    public static IntPtr ToWinRTDevice(IntPtr device)
    {
        var dxgi = Com.Query(device, IID_IDXGIDevice, "Reading the DXGI device");
        try
        {
            Com.Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable), "Wrapping the Direct3D device");
            try
            {
                return Com.Query(inspectable, IID_IDirect3DDevice, "Wrapping the Direct3D device");
            }
            finally
            {
                Marshal.Release(inspectable);
            }
        }
        finally
        {
            Marshal.Release(dxgi);
        }
    }

    /// <summary>A copy of a frame the CPU can read (after <see cref="Map"/>).</summary>
    public static IntPtr CreateStagingTexture(IntPtr device, uint width, uint height) =>
        CreateTexture(device, width, height, usage: 3 /* D3D11_USAGE_STAGING */, cpuAccess: 0x20000 /* D3D11_CPU_ACCESS_READ */);

    /// <summary>A copy of a frame that stays on the GPU (copying into it costs the CPU nothing).</summary>
    public static IntPtr CreateGpuTexture(IntPtr device, uint width, uint height) =>
        CreateTexture(device, width, height, usage: 0 /* D3D11_USAGE_DEFAULT */, cpuAccess: 0);

    /// <summary>A copy of a frame on the GPU that its video processor can read.</summary>
    public static IntPtr CreateVideoTexture(IntPtr device, uint width, uint height) => CreateTexture(device, width, height, usage: 0, cpuAccess: 0, bind: 0x28);

    /// <summary>A small black picture for the video processor.</summary>
    public static IntPtr CreateBlackTexture(IntPtr device)
    {
        const uint size = 16;
        var pixels = stackalloc uint[(int)(size * size)];
        new Span<uint>(pixels, (int)(size * size)).Fill(0xFF000000);
        var data = new MappedSubresource { Data = (IntPtr)pixels, RowPitch = size * 4 };
        return CreateTexture(device, size, size, usage: 0, cpuAccess: 0, bind: 0x28, &data);
    }

    private static IntPtr CreateTexture(IntPtr device, uint width, uint height, uint usage, uint cpuAccess, uint bind = 0, MappedSubresource* data = null)
    {
        var desc = new Texture2DDesc
        {
            Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = FormatBgra8, SampleCount = 1,
            Usage = usage, CpuAccessFlags = cpuAccess, BindFlags = bind,
        };
        IntPtr texture;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, MappedSubresource*, IntPtr*, int>)Com.Vtbl(device)[5])(device, &desc, data, &texture),
            "Creating the frame copy");
        return texture;
    }

    public static Texture2DDesc GetDesc(IntPtr texture)
    {
        Texture2DDesc desc;
        ((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, void>)Com.Vtbl(texture)[10])(texture, &desc);
        return desc;
    }

    public static void CopyRegion(IntPtr context, IntPtr destination, IntPtr source, Box box, uint toX = 0, uint toY = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)Com.Vtbl(context)[46])(
            context, destination, 0, toX, toY, 0, source, 0, &box);

    public static MappedSubresource Map(IntPtr context, IntPtr texture)
    {
        MappedSubresource mapped;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, MappedSubresource*, int>)Com.Vtbl(context)[14])(
            context, texture, 0, 1 /* D3D11_MAP_READ */, 0, &mapped), "Reading the frame");
        return mapped;
    }

    public static void Unmap(IntPtr context, IntPtr texture) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Vtbl(context)[15])(context, texture, 0);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels,
        uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
