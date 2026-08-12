using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

public sealed record CameraInfo(string Name, string Id)
{
    public override string ToString() => Name;
}

/// <summary>
/// Reads a camera with Media Foundation's source reader, which also decodes MJPG/NV12/YUY2 to 32-bit RGB.
/// Picks the camera's largest format up to <see cref="MaxHeight"/> lines that runs at 25 fps or more.
/// The camera is chosen on the capture thread, so opening it never holds up the screen.
/// </summary>
public sealed unsafe class CameraCapture : IDisposable
{
    private const uint FirstVideoStream = 0xFFFFFFFC, AllStreams = 0xFFFFFFFE;
    private const int NoMoreTypes = unchecked((int)0xC00D36B9);

    private static readonly Guid SourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    private static readonly Guid SourceTypeVideoCapture = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    private static readonly Guid FriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    private static readonly Guid SymbolicLink = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
    private static readonly Guid IID_IMFMediaSource = new("279a808d-aec7-40c8-9c6b-a6b492c78a66");
    private static readonly Guid IID_IMF2DBuffer = new("7dc9d5f9-9ed9-44ec-9bbf-0600bb589fbb");
    private static readonly Guid EnableVideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid FormatRgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");

    private readonly Thread _thread;
    private volatile bool _stop;

    private readonly string? _id;
    private readonly Func<string, bool>? _substitute;

    /// <summary>Opens exactly this camera.</summary>
    public CameraCapture(CameraInfo camera, int maxHeight = 1080) : this(camera.Name, maxHeight)
    {
        _id = camera.Id;
    }

    /// <summary>
    /// Opens the first camera whose name contains <paramref name="nameHint"/>, or with no hint the first camera that
    /// is not a virtual one. When no connected camera matches the hint, the first real camera whose name
    /// <paramref name="substitute"/> accepts is opened instead; without it, nothing is.
    /// </summary>
    public CameraCapture(string? nameHint, int maxHeight = 1080, Func<string, bool>? substitute = null)
    {
        NameHint = string.IsNullOrWhiteSpace(nameHint) ? null : nameHint.Trim();
        _substitute = substitute ?? (NameHint is null ? _ => true : null);
        MaxHeight = maxHeight;
        _thread = new Thread(Run) { IsBackground = true, Name = "Camera capture" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    /// <summary>What the camera was asked for by: part of its name, or null for the first real camera.</summary>
    public string? NameHint { get; }

    /// <summary>The camera that was opened; null until it is found.</summary>
    public CameraInfo? Camera { get; private set; }

    /// <summary>The camera asked for is not connected; <see cref="Camera"/> is another one, opened in its place.</summary>
    public bool IsSubstitute { get; private set; }

    /// <summary>The capture thread is still running (it ends when the camera fails or is unplugged).</summary>
    public bool IsRunning => _thread.IsAlive && Error is null;

    /// <summary>Virtual cameras (OBS's own) show what OBS shows, not a person; they are never picked by themselves.</summary>
    public static bool IsVirtual(string name) =>
        name.Contains("OBS Virtual Camera", StringComparison.OrdinalIgnoreCase) || name.Contains("OBS-Camera", StringComparison.OrdinalIgnoreCase);
    public int MaxHeight { get; }
    public FrameSlot Frames { get; } = new();

    /// <summary>The format the camera runs in, for example "1920×1080 MJPG 30 fps".</summary>
    public string? Format { get; private set; }

    public string? Error { get; private set; }

    /// <summary>
    /// Blur what is behind the person. While it is on, no picture is ever delivered without the blur: not while it
    /// starts (a second or two), and not when it fails (see <see cref="BlurError"/>).
    /// </summary>
    public bool Blur
    {
        get => _blurWanted;
        set
        {
            if (_blurWanted == value) return;
            BlurError = null;
            _blurWanted = value;
        }
    }

    /// <summary>Why the blur cannot run; no pictures are delivered until <see cref="Blur"/> is switched off (or on again).</summary>
    public string? BlurError { get; private set; }

    private volatile bool _blurWanted;
    private BackgroundBlur? _blur; // used on the capture thread only

    public void Start() => _thread.Start();

    public void Dispose()
    {
        _stop = true;
        if (_thread.IsAlive) _thread.Join(2000);
    }

    /// <summary>The cameras Windows offers to desktop apps.</summary>
    public static IReadOnlyList<CameraInfo> List()
    {
        var result = new List<CameraInfo>();
        Com.Check(MFStartup(0x00020070, 0), "Starting Media Foundation");
        try
        {
            ForEachDevice((activate, name, id) =>
            {
                result.Add(new CameraInfo(name, id));
                return false;
            });
        }
        finally
        {
            MFShutdown();
        }
        return result;
    }

    /// <summary>
    /// <see cref="List"/> on a thread of its own: some camera drivers take a moment to answer, and the screen
    /// must not wait for them.
    /// </summary>
    public static Task<IReadOnlyList<CameraInfo>> ListAsync()
    {
        var done = new TaskCompletionSource<IReadOnlyList<CameraInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(List()); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true, Name = "Camera list" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return done.Task;
    }

    private void Run()
    {
        try
        {
            Com.Check(MFStartup(0x00020070, 0), "Starting Media Foundation");
            try
            {
                Read();
            }
            finally
            {
                MFShutdown();
            }
        }
        catch (Exception e)
        {
            Error = Explain(e);
        }
    }

    private void Read()
    {
        IntPtr activate = 0, source = 0, attributes = 0, reader = 0;
        try
        {
            void Find(Func<string, string, bool> match) => ForEachDevice((a, name, id) =>
            {
                if (!match(name, id)) return false;
                activate = a;
                Marshal.AddRef(a);
                Camera = new CameraInfo(name, id);
                return true;
            });
            if (_id is not null) Find((_, id) => id == _id);
            else if (NameHint is not null) Find((name, _) => name.Contains(NameHint, StringComparison.OrdinalIgnoreCase));
            if (activate == 0 && _id is null && _substitute is not null)
            {
                Find((name, _) => !IsVirtual(name) && _substitute(name));
                IsSubstitute = activate != 0 && NameHint is not null;
            }
            if (activate == 0)
                throw new InvalidOperationException(NameHint is null ? "No camera is connected." : $"“{NameHint}” is not connected.");

            var iid = IID_IMFMediaSource;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(activate)[33])(activate, &iid, &source), "Opening the camera");

            Com.Check(MFCreateAttributes(out attributes, 1), "Preparing the camera reader");
            SetUInt32(attributes, EnableVideoProcessing, 1); // decode and convert to RGB32 for us
            Com.Check(MFCreateSourceReaderFromMediaSource(source, attributes, out reader), "Opening the camera reader");

            var vtbl = Com.Vtbl(reader);
            var setSelection = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)vtbl[4];
            setSelection(reader, AllStreams, 0);
            setSelection(reader, FirstVideoStream, 1);

            // The camera's own format: the largest up to MaxHeight lines at 25 fps or more.
            var getNative = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)vtbl[5];
            IntPtr best = 0;
            long bestScore = -1;
            string bestName = "";
            for (uint i = 0; ; i++)
            {
                IntPtr type;
                var hr = getNative(reader, FirstVideoStream, i, &type);
                if (hr == NoMoreTypes) break;
                Com.Check(hr, "Reading the camera's formats");
                var (w, h) = Split(GetUInt64(type, FrameSize));
                var (num, den) = Split(GetUInt64(type, FrameRate));
                var fps = den == 0 ? 0 : (double)num / den;
                long score = h > MaxHeight ? -1 : (fps >= 25 ? 1_000_000_000L : 0) + (long)w * h * 10 + (long)Math.Min(fps, 60);
                if (score > bestScore)
                {
                    if (best != 0) Marshal.Release(best);
                    best = type;
                    bestScore = score;
                    bestName = $"{w}×{h} {FourCC(GetGuid(type, Subtype))} {fps:0.#} fps";
                }
                else
                {
                    Marshal.Release(type);
                }
            }
            if (best == 0) throw new InvalidOperationException($"{Camera?.Name ?? "The camera"} offers no video format.");
            var setCurrent = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)vtbl[7];
            try
            {
                Com.Check(setCurrent(reader, FirstVideoStream, 0, best), "Choosing the camera format");
            }
            finally
            {
                Marshal.Release(best);
            }

            Com.Check(MFCreateMediaType(out var rgb), "Preparing the RGB format");
            try
            {
                SetGuid(rgb, MajorType, MediaTypeVideo);
                SetGuid(rgb, Subtype, FormatRgb32);
                Com.Check(setCurrent(reader, FirstVideoStream, 0, rgb), "Converting the camera picture to RGB");
            }
            finally
            {
                Marshal.Release(rgb);
            }
            var (width, height, stride) = CurrentLayout(reader);
            Format = bestName;

            var readSample = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)vtbl[9];
            while (!_stop)
            {
                uint actual, flags;
                long time;
                IntPtr sample;
                Com.Check(readSample(reader, FirstVideoStream, 0, &actual, &flags, &time, &sample), "Reading the camera");
                if ((flags & 0x1) != 0) throw new InvalidOperationException("The camera reported an error.");
                if ((flags & 0x2) != 0) throw new InvalidOperationException("The camera stopped.");
                if ((flags & 0x20) != 0) (width, height, stride) = CurrentLayout(reader);
                if (sample == 0) continue;
                try
                {
                    CopySample(sample, width, height, stride);
                }
                finally
                {
                    Marshal.Release(sample);
                }
            }
        }
        finally
        {
            _blur?.Dispose();
            _blur = null;
            Com.Release(ref reader);
            Com.Release(ref attributes);
            Com.Release(ref source);
            if (activate != 0) ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(activate)[34])(activate); // ShutdownObject
            Com.Release(ref activate);
        }
    }

    private void Deliver(byte* scan0, int pitch, int width, int height)
    {
        if (!_blurWanted)
        {
            if (_blur is not null)
            {
                _blur.Dispose();
                _blur = null;
            }
            Frames.Write(scan0, pitch, width, height);
            return;
        }
        if (BlurError is not null) return;
        try
        {
            _blur ??= new BackgroundBlur();
            _blur.Process(scan0, pitch, width, height, Frames);
        }
        catch (Exception e)
        {
            // The room behind the person stays private: no picture rather than one without the blur.
            _blur?.Dispose();
            _blur = null;
            BlurError = e.Message;
        }
    }

    private void CopySample(IntPtr sample, int width, int height, int stride)
    {
        IntPtr buffer;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(sample)[41])(sample, &buffer), "Reading a camera frame");
        try
        {
            // IMF2DBuffer knows the real row layout (bottom-up rows have a negative pitch).
            var twoD = Com.TryQuery(buffer, IID_IMF2DBuffer);
            if (twoD != 0)
            {
                try
                {
                    byte* scan0;
                    int pitch;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, int*, int>)Com.Vtbl(twoD)[3])(twoD, &scan0, &pitch) >= 0)
                    {
                        try
                        {
                            Deliver(scan0, pitch, width, height);
                        }
                        finally
                        {
                            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(twoD)[4])(twoD);
                        }
                        return;
                    }
                }
                finally
                {
                    Marshal.Release(twoD);
                }
            }

            byte* data;
            uint max, length;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Vtbl(buffer)[3])(buffer, &data, &max, &length), "Reading a camera frame");
            try
            {
                if (length >= (uint)(Math.Abs(stride) * height))
                    Deliver(stride < 0 ? data + (long)-stride * (height - 1) : data, stride, width, height);
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(buffer)[4])(buffer);
            }
        }
        finally
        {
            Marshal.Release(buffer);
        }
    }

    private static (int Width, int Height, int Stride) CurrentLayout(IntPtr reader)
    {
        IntPtr type;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Vtbl(reader)[6])(reader, FirstVideoStream, &type), "Reading the camera format");
        try
        {
            var (w, h) = Split(GetUInt64(type, FrameSize));
            uint stride;
            var key = DefaultStride;
            var hasStride = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Com.Vtbl(type)[7])(type, &key, &stride) >= 0;
            return ((int)w, (int)h, hasStride ? (int)stride : (int)w * 4);
        }
        finally
        {
            Marshal.Release(type);
        }
    }

    /// <summary>Calls <paramref name="visit"/> with each video capture device until it returns true.</summary>
    private static void ForEachDevice(Func<IntPtr, string, string, bool> visit)
    {
        Com.Check(MFCreateAttributes(out var attributes, 1), "Listing cameras");
        IntPtr devices = 0;
        uint count = 0;
        try
        {
            SetGuid(attributes, SourceType, SourceTypeVideoCapture);
            Com.Check(MFEnumDeviceSources(attributes, out devices, out count), "Listing cameras");
            var stop = false;
            for (var i = 0; i < count; i++)
            {
                var activate = Marshal.ReadIntPtr(devices, i * IntPtr.Size);
                if (!stop) stop = visit(activate, GetString(activate, FriendlyName) ?? "Camera", GetString(activate, SymbolicLink) ?? $"#{i}");
                Marshal.Release(activate);
            }
        }
        finally
        {
            if (devices != 0) Marshal.FreeCoTaskMem(devices);
            Marshal.Release(attributes);
        }
    }

    private static string Explain(Exception e)
    {
        var hr = (uint)e.HResult;
        return hr switch
        {
            0x80070005 => "Windows doesn't let desktop apps use the camera: Settings → Privacy & security → Camera → Let desktop apps access your camera.",
            0xC00D3704 or 0xC00DABE4 or 0xC00DABE5 or 0x800705AA =>
                "The camera is in use by another app (OBS, Meet, Teams…). Close it there; Windows gives most cameras to one app at a time.",
            _ => e is InvalidOperationException ? e.Message : "Camera: " + e.Message,
        };
    }

    private static (uint High, uint Low) Split(ulong value) => ((uint)(value >> 32), (uint)value);

    private static string FourCC(Guid subtype)
    {
        // Video subtypes are a FOURCC ("MJPG", "NV12", "YUY2") in the first four bytes, or a D3D format number.
        var bytes = subtype.ToByteArray()[..4];
        return bytes.All(b => b is >= 32 and < 127) ? System.Text.Encoding.ASCII.GetString(bytes).Trim() : $"format {BitConverter.ToUInt32(bytes)}";
    }

    private static ulong GetUInt64(IntPtr attributes, Guid key)
    {
        ulong value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Com.Vtbl(attributes)[8])(attributes, &key, &value) >= 0 ? value : 0;
    }

    private static Guid GetGuid(IntPtr attributes, Guid key)
    {
        Guid value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Vtbl(attributes)[10])(attributes, &key, &value) >= 0 ? value : Guid.Empty;
    }

    private static string? GetString(IntPtr attributes, Guid key)
    {
        char* text;
        uint length;
        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char**, uint*, int>)Com.Vtbl(attributes)[13])(attributes, &key, &text, &length) < 0) return null;
        try
        {
            return new string(text, 0, (int)length);
        }
        finally
        {
            Marshal.FreeCoTaskMem((IntPtr)text);
        }
    }

    private static void SetUInt32(IntPtr attributes, Guid key, uint value) =>
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Com.Vtbl(attributes)[21])(attributes, &key, value), "Setting a camera option");

    private static void SetGuid(IntPtr attributes, Guid key, Guid value) =>
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Vtbl(attributes)[24])(attributes, &key, &value), "Setting a camera option");

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mf.dll")] private static extern int MFEnumDeviceSources(IntPtr attributes, out IntPtr activates, out uint count);
    [DllImport("mfreadwrite.dll")] private static extern int MFCreateSourceReaderFromMediaSource(IntPtr source, IntPtr attributes, out IntPtr reader);
}
