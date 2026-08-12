using System.Runtime.InteropServices;

namespace TeachingStudio.Engine;

/// <summary>
/// Blurs what is behind the person in a camera picture, on an NVIDIA RTX card, with NVIDIA's Video Effects runtime:
/// the same component, models and settings as OBS's NVIDIA Background Blur filter. The runtime is installed by the
/// user from NVIDIA; nothing of it ships with Teaching Studio.
/// <para>Create, use and dispose it on one thread. Loading the models takes a moment.</para>
/// </summary>
public sealed unsafe class BackgroundBlur : IDisposable
{
    /// <summary>The runtime's own folder. Only administrators can write there, so nothing else can be loaded from it.</summary>
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVIDIA Video Effects");

    private const int FormatA = 2, FormatBgr = 5, FormatBgra = 7, TypeU8 = 1;
    private const uint Chunky = 0, OnCpu = 0, OnGpu = 1;
    private const int MinWidth = 512, MinHeight = 288;

    /// <summary>As in OBS: the best model, which keeps the chair sharp with the person, and medium blur.</summary>
    private const uint BestQuality = 0;
    private const float Strength = 0.5f;

    private IntPtr _mask, _blur, _stream, _state;
    // NVIDIA's functions keep pointers to these, so they live outside the garbage collector's reach.
    private readonly Image* _images = (Image*)NativeMemory.AllocZeroed(6, (nuint)sizeof(Image));
    private readonly IntPtr* _states = (IntPtr*)NativeMemory.AllocZeroed(1, (nuint)sizeof(IntPtr));
    private Image* CpuIn => _images;
    private Image* GpuIn => _images + 1;
    private Image* GpuMask => _images + 2;
    private Image* GpuOut => _images + 3;
    private Image* CpuOut => _images + 4;
    private Image* Temp => _images + 5;
    private int _width, _height;
    private bool _disposed;

    /// <summary>Whether NVIDIA's runtime is installed. Whether the graphics card can run it shows when it starts.</summary>
    public static bool IsInstalled =>
        File.Exists(Path.Combine(Folder, "NVVideoEffects.dll")) && File.Exists(Path.Combine(Folder, "NVCVImage.dll"));

    /// <summary>Blurs one picture (32-bit BGRA; a negative pitch means bottom-up rows) and hands it to <paramref name="target"/>.</summary>
    public void Process(byte* source, int pitch, int width, int height, FrameSlot target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_width != width || _height != height) Load(width, height);

        var row = width * 4;
        for (var y = 0; y < height; y++)
            Buffer.MemoryCopy(source + (long)y * pitch, CpuIn->Pixels + (long)y * CpuIn->Pitch, row, row);

        Check(Api.Transfer(CpuIn, GpuIn, 1f, _stream, Temp), "Sending the picture to the graphics card");
        Check(Api.Run(_mask, 0), "Finding the person in the picture");
        Check(Api.Run(_blur, 0), "Blurring the background");
        Check(Api.Transfer(GpuOut, CpuOut, 1f, _stream, Temp), "Reading the blurred picture");
        target.Write(CpuOut->Pixels, CpuOut->Pitch, width, height);
    }

    private void Load(int width, int height)
    {
        Unload();
        if (!IsInstalled) throw new InvalidOperationException("NVIDIA's Video Effects runtime is not installed");
        if (width < MinWidth || height < MinHeight)
            throw new InvalidOperationException($"The camera's picture ({width}×{height}) is smaller than {MinWidth}×{MinHeight}");
        Api.Load(Folder);

        Check(Api.CudaStreamCreate(out _stream), "Starting the graphics card");

        Check(Api.Alloc(CpuIn, (uint)width, (uint)height, FormatBgra, TypeU8, Chunky, OnCpu, 1), "Reserving memory");
        Check(Api.Alloc(CpuOut, (uint)width, (uint)height, FormatBgra, TypeU8, Chunky, OnCpu, 1), "Reserving memory");
        Check(Api.Alloc(GpuIn, (uint)width, (uint)height, FormatBgr, TypeU8, Chunky, OnGpu, 1), "Reserving graphics memory");
        Check(Api.Alloc(GpuMask, (uint)width, (uint)height, FormatA, TypeU8, Chunky, OnGpu, 1), "Reserving graphics memory");
        Check(Api.Alloc(GpuOut, (uint)width, (uint)height, FormatBgr, TypeU8, Chunky, OnGpu, 1), "Reserving graphics memory");

        Check(Api.CreateEffect("GreenScreen", out _mask), "Opening NVIDIA's person detection");
        Check(Api.SetString(_mask, "ModelDir", Path.Combine(Folder, "models")), "Finding NVIDIA's models");
        Check(Api.SetCudaStream(_mask, "CudaStream", _stream), "Preparing the person detection");
        Check(Api.SetU32(_mask, "Mode", BestQuality), "Preparing the person detection");
        Check(Api.SetU32(_mask, "MaxInputWidth", (uint)width), "Preparing the person detection");
        Check(Api.SetU32(_mask, "MaxInputHeight", (uint)height), "Preparing the person detection");
        Check(Api.SetU32(_mask, "MaxNumberStreams", 1), "Preparing the person detection");
        Check(Api.SetImage(_mask, "SrcImage0", GpuIn), "Preparing the person detection");
        Check(Api.SetImage(_mask, "DstImage0", GpuMask), "Preparing the person detection");
        Check(Api.LoadEffect(_mask), "Loading NVIDIA's person detection");
        Check(Api.AllocateState(_mask, out _state), "Preparing the person detection");
        _states[0] = _state;
        Check(Api.SetStates(_mask, "State", _states), "Preparing the person detection");

        Check(Api.CreateEffect("BackgroundBlur", out _blur), "Opening NVIDIA's background blur");
        Check(Api.SetCudaStream(_blur, "CudaStream", _stream), "Preparing the background blur");
        Check(Api.SetF32(_blur, "Strength", Strength), "Preparing the background blur");
        Check(Api.SetImage(_blur, "SrcImage0", GpuIn), "Preparing the background blur");
        Check(Api.SetImage(_blur, "SrcImage1", GpuMask), "Preparing the background blur");
        Check(Api.SetImage(_blur, "DstImage0", GpuOut), "Preparing the background blur");
        Check(Api.LoadEffect(_blur), "Loading NVIDIA's background blur");

        (_width, _height) = (width, height);
    }

    /// <summary>How much of the last picture was taken as the person, 0 to 1 (for tests).</summary>
    internal double PersonShare()
    {
        var mask = (Image*)NativeMemory.AllocZeroed(1, (nuint)sizeof(Image));
        try
        {
            Check(Api.Alloc(mask, (uint)_width, (uint)_height, FormatA, TypeU8, Chunky, OnCpu, 1), "Reserving memory");
            Check(Api.Transfer(GpuMask, mask, 1f, _stream, Temp), "Reading the mask");
            long count = 0;
            for (var y = 0; y < _height; y++)
                for (var x = 0; x < _width; x++)
                    if (mask->Pixels[(long)y * mask->Pitch + x] > 127) count++;
            return (double)count / ((long)_width * _height);
        }
        finally
        {
            Api.Dealloc(mask);
            NativeMemory.Free(mask);
        }
    }

    private void Unload()
    {
        _width = _height = 0;
        if (_state != 0) Api.DeallocateState(_mask, _state);
        if (_blur != 0) Api.DestroyEffect(_blur);
        if (_mask != 0) Api.DestroyEffect(_mask);
        _state = _blur = _mask = 0;
        if (Api.IsLoaded)
            for (var i = 0; i < 6; i++) Api.Dealloc(_images + i);
        if (_stream != 0) Api.CudaStreamDestroy(_stream);
        _stream = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unload();
        NativeMemory.Free(_images);
        NativeMemory.Free(_states);
    }

    private static void Check(int status, string step)
    {
        if (status == 0) return;
        var text = Marshal.PtrToStringAnsi(Api.ErrorText(status));
        throw new InvalidOperationException($"{step} failed: {(string.IsNullOrWhiteSpace(text) ? $"NVIDIA error {status}" : text.Trim().TrimEnd('.'))}");
    }

    /// <summary>NVIDIA's NvCVImage.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Image
    {
        public uint Width, Height;
        public int Pitch;
        public int PixelFormat, ComponentType;
        public byte PixelBytes, ComponentBytes, NumComponents, Planar, GpuMem, ColorSpace, Reserved0, Reserved1;
        public byte* Pixels;
        public IntPtr DeletePtr, DeleteProc;
        public ulong BufferBytes;
    }

    /// <summary>The functions of NVVideoEffects.dll and NVCVImage.dll that are used here.</summary>
    private static class Api
    {
        private static readonly object Lock = new();
        private static IntPtr _effects, _image;
        public static bool IsLoaded { get; private set; }

        public static void Load(string folder)
        {
            lock (Lock)
            {
                if (IsLoaded) return;
                // NVIDIA's library loads its CUDA and TensorRT parts by name later on, so Windows has to know the folder.
                SetDllDirectory(folder);
                _image = NativeLibrary.Load(Path.Combine(folder, "NVCVImage.dll"));
                _effects = NativeLibrary.Load(Path.Combine(folder, "NVVideoEffects.dll"));
                IsLoaded = true;
            }
        }

        private static void* Effects(string name) => (void*)NativeLibrary.GetExport(_effects, name);
        private static void* Images(string name) => (void*)NativeLibrary.GetExport(_image, name);

        public static int CudaStreamCreate(out IntPtr stream)
        {
            fixed (IntPtr* p = &stream) return ((delegate* unmanaged[Cdecl]<IntPtr*, int>)Effects("NvVFX_CudaStreamCreate"))(p);
        }

        public static int CudaStreamDestroy(IntPtr stream) =>
            ((delegate* unmanaged[Cdecl]<IntPtr, int>)Effects("NvVFX_CudaStreamDestroy"))(stream);

        public static int CreateEffect(string code, out IntPtr effect)
        {
            using var c = new Text(code);
            fixed (IntPtr* p = &effect) return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr*, int>)Effects("NvVFX_CreateEffect"))(c.Pointer, p);
        }

        public static void DestroyEffect(IntPtr effect) =>
            ((delegate* unmanaged[Cdecl]<IntPtr, void>)Effects("NvVFX_DestroyEffect"))(effect);

        public static int SetString(IntPtr effect, string name, string value)
        {
            using var n = new Text(name);
            using var v = new Text(value);
            return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)Effects("NvVFX_SetString"))(effect, n.Pointer, v.Pointer);
        }

        public static int SetU32(IntPtr effect, string name, uint value)
        {
            using var n = new Text(name);
            return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, int>)Effects("NvVFX_SetU32"))(effect, n.Pointer, value);
        }

        public static int SetF32(IntPtr effect, string name, float value)
        {
            using var n = new Text(name);
            return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, float, int>)Effects("NvVFX_SetF32"))(effect, n.Pointer, value);
        }

        public static int SetCudaStream(IntPtr effect, string name, IntPtr stream)
        {
            using var n = new Text(name);
            return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)Effects("NvVFX_SetCudaStream"))(effect, n.Pointer, stream);
        }

        public static int SetImage(IntPtr effect, string name, Image* image)
        {
            using var n = new Text(name);
            return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, Image*, int>)Effects("NvVFX_SetImage"))(effect, n.Pointer, image);
        }

        public static int SetStates(IntPtr effect, string name, IntPtr* states)
        {
            using var n = new Text(name);
            return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, int>)Effects("NvVFX_SetStateObjectHandleArray"))(effect, n.Pointer, states);
        }

        public static int AllocateState(IntPtr effect, out IntPtr state)
        {
            fixed (IntPtr* p = &state) return ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr*, int>)Effects("NvVFX_AllocateState"))(effect, p);
        }

        public static int DeallocateState(IntPtr effect, IntPtr state) =>
            ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)Effects("NvVFX_DeallocateState"))(effect, state);

        public static int LoadEffect(IntPtr effect) => ((delegate* unmanaged[Cdecl]<IntPtr, int>)Effects("NvVFX_Load"))(effect);

        private static delegate* unmanaged[Cdecl]<IntPtr, int, int> _run;
        public static int Run(IntPtr effect, int isAsync)
        {
            if (_run == null) _run = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)Effects("NvVFX_Run");
            return _run(effect, isAsync);
        }

        private static delegate* unmanaged[Cdecl]<Image*, Image*, float, IntPtr, Image*, int> _transfer;
        public static int Transfer(Image* from, Image* to, float scale, IntPtr stream, Image* temp)
        {
            if (_transfer == null) _transfer = (delegate* unmanaged[Cdecl]<Image*, Image*, float, IntPtr, Image*, int>)Images("NvCVImage_Transfer");
            return _transfer(from, to, scale, stream, temp);
        }

        public static int Alloc(Image* image, uint width, uint height, int format, int type, uint layout, uint memory, uint alignment) =>
            ((delegate* unmanaged[Cdecl]<Image*, uint, uint, int, int, uint, uint, uint, int>)Images("NvCVImage_Alloc"))(
                image, width, height, format, type, layout, memory, alignment);

        public static void Dealloc(Image* image) => ((delegate* unmanaged[Cdecl]<Image*, void>)Images("NvCVImage_Dealloc"))(image);

        public static IntPtr ErrorText(int status) => IsLoaded
            ? ((delegate* unmanaged[Cdecl]<int, IntPtr>)Images("NvCV_GetErrorStringFromCode"))(status)
            : 0;

        /// <summary>A C string for the length of one call.</summary>
        private readonly ref struct Text(string value)
        {
            public IntPtr Pointer { get; } = Marshal.StringToCoTaskMemUTF8(value);
            public void Dispose() => Marshal.FreeCoTaskMem(Pointer);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetDllDirectoryW")]
        private static extern bool SetDllDirectory(string path);
    }
}
