using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// The Media Foundation calls the recorder and the live stream need: media types, samples and the sink writer that
/// encodes them, into an MP4 file or back to us.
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
    /// <summary>The device the pictures are on, so that they need not leave the graphics card.</summary>
    public static readonly Guid WriterDevice = new("ec822da2-e1e9-4b29-a0d8-563c719f5269");
    public static readonly Guid ContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
    /// <summary>An MP4 file in pieces of a few seconds, each with its own index: what is written can be played at any time.</summary>
    public static readonly Guid ContainerPieces = new("9ba876f1-419f-4b77-a1e0-35959d9d4004");

    // Encoding for a live stream: the encoder's options, and a sink that hands every encoded piece to a callback.
    public static readonly Guid DisableThrottling = new("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");
    public static readonly Guid GrabberIgnoresClock = new("0efda2c0-2b69-4e2e-ab8d-46dcbff7d25d");
    public static readonly Guid MaxKeyframeSpacing = new("c16eb52b-73a1-476f-8d62-839d6a020652");
    public static readonly Guid SequenceHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    public static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid MeanBitrate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid BPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    public static readonly Guid HardwareUrl = new("2fb866ac-b078-4942-ab6c-003d05cda674");
    public static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    public static readonly Guid IID_IMFMediaSink = new("6ef2a660-47c0-4666-b13d-cbb717f2fa2c");
    public static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    public static readonly Guid Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    public static readonly Guid YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    public static readonly Guid VideoPrimaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    public static readonly Guid TransferFunction = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    public static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");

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

    /// <summary>16-bit stereo PCM, the sound every encoder here is fed with.</summary>
    public static void SetPcm(IntPtr type, uint rate, uint channels)
    {
        SetGuid(type, MajorType, Audio);
        SetGuid(type, Subtype, Pcm);
        SetUInt32(type, AudioBitsPerSample, 16);
        SetUInt32(type, AudioSamplesPerSecond, rate);
        SetUInt32(type, AudioChannels, channels);
        SetUInt32(type, AudioBlockAlignment, channels * 2);
        SetUInt32(type, AudioAvgBytesPerSecond, rate * channels * 2);
    }

    /// <summary>Pictures as <see cref="Engine.Nv12"/> makes them.</summary>
    public static void SetNv12(IntPtr type, uint width, uint height, uint framesPerSecond)
    {
        SetGuid(type, MajorType, Video);
        SetGuid(type, Subtype, Nv12);
        SetUInt32(type, InterlaceMode, 2);
        SetPair(type, FrameSize, width, height);
        SetPair(type, FrameRate, framesPerSecond, 1);
        SetPair(type, PixelAspectRatio, 1, 1);
        SetUInt32(type, DefaultStride, width);
        SetUInt32(type, AllSamplesIndependent, 1);
        SetColours(type);
    }

    /// <summary>The colours of HD video (BT.709, 16 to 235), said in the video itself so every player shows them right.</summary>
    private static void SetColours(IntPtr type)
    {
        SetUInt32(type, YuvMatrix, 1);
        SetUInt32(type, VideoPrimaries, 2);
        SetUInt32(type, TransferFunction, 5);
        SetUInt32(type, NominalRange, 2);
    }

    /// <summary>H.264 video in the High profile.</summary>
    public static void SetH264(IntPtr type, uint width, uint height, uint framesPerSecond, uint bitrate)
    {
        SetGuid(type, MajorType, Video);
        SetGuid(type, Subtype, H264);
        SetUInt32(type, AvgBitrate, bitrate);
        SetUInt32(type, InterlaceMode, 2);
        SetPair(type, FrameSize, width, height);
        SetPair(type, FrameRate, framesPerSecond, 1);
        SetPair(type, PixelAspectRatio, 1, 1);
        SetUInt32(type, Mpeg2Profile, 100);
        SetColours(type);
    }

    /// <summary>AAC sound.</summary>
    public static void SetAac(IntPtr type, uint rate, uint channels, uint bitrate)
    {
        SetGuid(type, MajorType, Audio);
        SetGuid(type, Subtype, Aac);
        SetUInt32(type, AudioBitsPerSample, 16);
        SetUInt32(type, AudioSamplesPerSecond, rate);
        SetUInt32(type, AudioChannels, channels);
        SetUInt32(type, AudioAvgBytesPerSecond, bitrate / 8);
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
            SetTime(sample, time, duration);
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

    public static void SetTime(IntPtr sample, long time, long duration)
    {
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Vtbl(sample)[36])(sample, time), "Timing a recording sample");
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Vtbl(sample)[38])(sample, duration), "Timing a recording sample");
    }

    public static void SetUnknown(IntPtr attributes, Guid key, IntPtr value) =>
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr, int>)Com.Vtbl(attributes)[27])(attributes, &key, value), "Setting a media option");

    [DllImport("mfplat.dll")] public static extern int MFCreateDXGIDeviceManager(out uint token, out IntPtr manager);
    [DllImport("mfplat.dll")] public static extern int MFCreateVideoSampleAllocatorEx(ref Guid iid, out IntPtr allocator);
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
    [DllImport("mfreadwrite.dll")] public static extern int MFCreateSinkWriterFromMediaSink(IntPtr sink, IntPtr attributes, out IntPtr writer);
    [DllImport("mf.dll")] public static extern int MFCreateSampleGrabberSinkActivate(IntPtr type, IntPtr callback, out IntPtr activate);
}
