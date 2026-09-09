using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// The Media Foundation calls the recorder needs: media types, samples and the sink writer that makes MP4 files.
/// Called through the vtable like the rest of the engine (IMFAttributes methods are slots 3-32).
/// </summary>
internal static unsafe class MF
{
    public const uint Version = 0x00020070;
    public const uint FirstAudioStream = 0xFFFFFFFD, AllStreams = 0xFFFFFFFE;
    public const int NoMoreTypes = unchecked((int)0xC00D36B9);

    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");
    public static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    public static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    public static readonly Guid Float = new("00000003-0000-0010-8000-00aa00389b71");
    public static readonly Guid Aac = new("00001610-0000-0010-8000-00aa00389b71");

    public static readonly Guid AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid AllSamplesIndependent = new("c9173739-5e56-461c-b713-46fb995cb95f");
    public static readonly Guid Mpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid AudioChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    public static readonly Guid AudioSamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    public static readonly Guid AudioBitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    public static readonly Guid AudioAvgBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    public static readonly Guid AudioBlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");

    public static readonly Guid EnableHardwareTransforms = new("a634a91c-822b-41b9-a494-4de4643612b0");
    public static readonly Guid ContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
    public static readonly Guid ContainerMpeg4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");

    public static readonly Guid SourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    public static readonly Guid SourceTypeAudioCapture = new("14dd9a1c-7cff-41be-b1b9-ba1ac6ecb571");
    public static readonly Guid AudioEndpointId = new("30da9258-feb9-47a7-a453-763a7a8e1c5f");
    public static readonly Guid FriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    public static readonly Guid IID_IMFMediaSource = new("279a808d-aec7-40c8-9c6b-a6b492c78a66");

    public static IntPtr CreateAttributes(uint size = 2)
    {
        Com.Check(MFCreateAttributes(out var attributes, size), "Preparing Media Foundation");
        return attributes;
    }

    public static IntPtr CreateMediaType()
    {
        Com.Check(MFCreateMediaType(out var type), "Preparing a media format");
        return type;
    }

    public static void SetUInt32(IntPtr attributes, Guid key, uint value) =>
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Com.Vtbl(attributes)[21])(attributes, &key, value), "Setting a media option");

    public static void SetUInt64(IntPtr attributes, Guid key, ulong value) =>
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Com.Vtbl(attributes)[22])(attributes, &key, value), "Setting a media option");

    public static void SetPair(IntPtr attributes, Guid key, uint high, uint low) => SetUInt64(attributes, key, ((ulong)high << 32) | low);

    public static void SetGuid(IntPtr attributes, Guid key, Guid value) =>
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Vtbl(attributes)[24])(attributes, &key, &value), "Setting a media option");

    public static uint GetUInt32(IntPtr attributes, Guid key, uint fallback = 0)
    {
        uint value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Com.Vtbl(attributes)[7])(attributes, &key, &value) >= 0 ? value : fallback;
    }

    public static Guid GetGuid(IntPtr attributes, Guid key)
    {
        Guid value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Vtbl(attributes)[10])(attributes, &key, &value) >= 0 ? value : Guid.Empty;
    }

    public static string? GetString(IntPtr attributes, Guid key)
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

    /// <summary>A sample holding a copy of <paramref name="data"/>, at <paramref name="time"/> for <paramref name="duration"/> (100 ns units).</summary>
    public static IntPtr CreateSample(ReadOnlySpan<byte> data, long time, long duration)
    {
        Com.Check(MFCreateMemoryBuffer((uint)data.Length, out var buffer), "Preparing a recording buffer");
        IntPtr sample = 0;
        try
        {
            byte* target;
            uint max, current;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Vtbl(buffer)[3])(buffer, &target, &max, &current), "Filling a recording buffer");
            try
            {
                data.CopyTo(new Span<byte>(target, data.Length));
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(buffer)[4])(buffer);
            }
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Vtbl(buffer)[6])(buffer, (uint)data.Length), "Filling a recording buffer");
            Com.Check(MFCreateSample(out sample), "Preparing a recording sample");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Vtbl(sample)[42])(sample, buffer), "Preparing a recording sample");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Vtbl(sample)[36])(sample, time), "Timing a recording sample");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Vtbl(sample)[38])(sample, duration), "Timing a recording sample");
            return sample;
        }
        catch
        {
            Com.Release(ref sample);
            throw;
        }
        finally
        {
            Marshal.Release(buffer);
        }
    }

    [DllImport("mfplat.dll")] public static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] public static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint maxLength, out IntPtr buffer);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mf.dll")] public static extern int MFEnumDeviceSources(IntPtr attributes, out IntPtr activates, out uint count);
    [DllImport("mfreadwrite.dll")] public static extern int MFCreateSourceReaderFromMediaSource(IntPtr source, IntPtr attributes, out IntPtr reader);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    public static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr writer);
}
