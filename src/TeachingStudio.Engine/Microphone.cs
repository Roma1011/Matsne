using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>Something that is heard: a microphone, or what a test gives.</summary>
internal interface ISoundSource : IDisposable
{
    string Name { get; }

    /// <summary>
    /// Waits for the next piece of sound: interleaved stereo, -1 to 1, valid until the next call. Null when nothing came
    /// yet. <paramref name="time"/> is its own clock (100 ns units).
    /// </summary>
    List<float>? Read(out long time);
}

/// <summary>A microphone Windows knows.</summary>
public sealed record MicrophoneInfo(string Name, string Id, bool IsDefault);

/// <summary>Reads one microphone as stereo at 48 kHz, whatever format it has.</summary>
public sealed unsafe class Microphone : ISoundSource
{
    public const int Rate = 48000, Channels = 2;

    private readonly AudioFormat _format;
    private readonly Resampler _resampler;
    private readonly List<float> _raw = [];
    private IntPtr _reader, _activate;

    /// <param name="wanted">Empty: Windows' default microphone. Otherwise its id, or a part of its name.</param>
    public Microphone(string wanted)
    {
        (_reader, _activate, _format, Name) = Open(wanted);
        _resampler = new Resampler(_format.Rate, Rate);
    }

    public string Name { get; }

    /// <inheritdoc/>
    public List<float>? Read(out long time)
    {
        var readSample = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Com.Vtbl(_reader)[9];
        uint actual, flags;
        long at;
        IntPtr sample;
        Com.Check(readSample(_reader, MF.FirstAudioStream, 0, &actual, &flags, &at, &sample), "Reading the microphone");
        time = at;
        if ((flags & 0x1) != 0) throw new InvalidOperationException("The microphone reported an error.");
        if ((flags & 0x2) != 0) throw new InvalidOperationException("The microphone stopped.");
        if (sample == 0) return null;
        try
        {
            _raw.Clear();
            ReadStereo(sample, _format, _raw);
            return _resampler.Process(_raw);
        }
        finally
        {
            Marshal.Release(sample);
        }
    }

    public void Dispose()
    {
        Com.Release(ref _reader);
        if (_activate != 0) ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(_activate)[34])(_activate); // ShutdownObject
        Com.Release(ref _activate);
    }

    /// <summary>The microphones that are connected now, the default one first.</summary>
    public static IReadOnlyList<MicrophoneInfo> List()
    {
        var list = new List<MicrophoneInfo>();
        Com.Check(MF.MFStartup(MF.Version, 0), "Starting Media Foundation");
        try
        {
            var defaultId = DefaultId();
            ForEach((_, name, id) =>
            {
                list.Add(new MicrophoneInfo(name, id, id == defaultId));
                return false;
            });
        }
        finally
        {
            MF.MFShutdown();
        }
        return [.. list.OrderByDescending(m => m.IsDefault)];
    }

    private static void ForEach(Func<IntPtr, string, string, bool> visit)
    {
        var attributes = MF.CreateAttributes(1);
        IntPtr devices = 0;
        uint count = 0;
        try
        {
            MF.SetGuid(attributes, MF.SourceType, MF.SourceTypeAudioCapture);
            Com.Check(MF.MFEnumDeviceSources(attributes, out devices, out count), "Listing microphones");
            var stop = false;
            for (var i = 0; i < count; i++)
            {
                var activate = Marshal.ReadIntPtr(devices, i * IntPtr.Size);
                if (!stop) stop = visit(activate, MF.GetString(activate, MF.FriendlyName) ?? "Microphone", MF.GetString(activate, MF.AudioEndpointId) ?? $"#{i}");
                Marshal.Release(activate);
            }
        }
        finally
        {
            if (devices != 0) Marshal.FreeCoTaskMem(devices);
            Marshal.Release(attributes);
        }
    }

    /// <summary>The id of Windows' default recording device (Settings → Sound → Input), or null.</summary>
    private static string? DefaultId()
    {
        var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        var iid = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
        if (CoCreateInstance(ref clsid, 0, 0x17, ref iid, out var enumerator) < 0) return null;
        IntPtr device = 0;
        try
        {
            // eCapture, eConsole: the device Windows calls "the default device".
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Com.Vtbl(enumerator)[4])(enumerator, 1, 0, &device) < 0) return null;
            char* id;
            if (((delegate* unmanaged[Stdcall]<IntPtr, char**, int>)Com.Vtbl(device)[5])(device, &id) < 0) return null;
            try
            {
                return new string(id);
            }
            finally
            {
                Marshal.FreeCoTaskMem((IntPtr)id);
            }
        }
        finally
        {
            Com.Release(ref device);
            Com.Release(ref enumerator);
        }
    }

    private sealed record AudioFormat(bool IsFloat, int Bits, int Channels, int Rate);

    private static (IntPtr Reader, IntPtr Activate, AudioFormat Format, string Name) Open(string wanted)
    {
        IntPtr activate = 0, source = 0, reader = 0, attributes = 0;
        var defaultId = wanted.Length == 0 ? DefaultId() : null;
        string? name = null;
        ForEach((a, n, id) =>
        {
            var match = wanted.Length == 0
                ? defaultId is null || id == defaultId
                : id == wanted || n.Contains(wanted, StringComparison.OrdinalIgnoreCase);
            if (!match) return false;
            activate = a;
            Marshal.AddRef(a);
            name = n;
            return true;
        });
        if (activate == 0)
            throw new InvalidOperationException(wanted.Length == 0 ? "No microphone is connected." : $"The microphone “{wanted}” is not connected.");
        try
        {
            var iid = MF.IID_IMFMediaSource;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(activate)[33])(activate, &iid, &source), "Opening the microphone");
            attributes = MF.CreateAttributes(1);
            Com.Check(MF.MFCreateSourceReaderFromMediaSource(source, attributes, out reader), "Opening the microphone");
            var vtbl = Com.Vtbl(reader);
            var setSelection = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)vtbl[4];
            setSelection(reader, MF.AllStreams, 0);
            setSelection(reader, MF.FirstAudioStream, 1);

            // 16-bit stereo at 48 kHz if Windows converts it for us; otherwise the microphone's own format, converted here.
            var pcm = MF.CreateMediaType();
            try
            {
                MF.SetPcm(pcm, Rate, Channels);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)vtbl[7])(reader, MF.FirstAudioStream, 0, pcm);
            }
            finally
            {
                Marshal.Release(pcm);
            }
            IntPtr type;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[6])(reader, MF.FirstAudioStream, &type), "Reading the microphone's format");
            AudioFormat format;
            try
            {
                var subtype = MF.GetGuid(type, MF.Subtype);
                format = new AudioFormat(subtype == MF.Float, (int)MF.GetUInt32(type, MF.AudioBitsPerSample, 16),
                    (int)MF.GetUInt32(type, MF.AudioChannels, 1), (int)MF.GetUInt32(type, MF.AudioSamplesPerSecond, Rate));
                if (subtype != MF.Float && subtype != MF.Pcm || format.Bits is not (16 or 24 or 32) || format.Channels < 1 || format.Rate < 8000)
                    throw new InvalidOperationException("The microphone's sound format is not supported.");
            }
            finally
            {
                Marshal.Release(type);
            }
            Marshal.Release(source);
            Marshal.Release(attributes);
            return (reader, activate, format, name ?? "Microphone");
        }
        catch
        {
            Com.Release(ref reader);
            Com.Release(ref attributes);
            Com.Release(ref source);
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(activate)[34])(activate);
            Marshal.Release(activate);
            throw;
        }
    }

    /// <summary>Appends the sample's sound as interleaved stereo floats.</summary>
    private static void ReadStereo(IntPtr sample, AudioFormat format, List<float> stereo)
    {
        IntPtr buffer;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(sample)[41])(sample, &buffer), "Reading the microphone");
        try
        {
            byte* data;
            uint max, length;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Vtbl(buffer)[3])(buffer, &data, &max, &length), "Reading the microphone");
            try
            {
                var bytesPerSample = format.Bits / 8;
                var frameBytes = bytesPerSample * format.Channels;
                var frames = (int)(length / frameBytes);
                for (var i = 0; i < frames; i++)
                {
                    var at = data + (long)i * frameBytes;
                    var left = Value(at, format);
                    var right = format.Channels > 1 ? Value(at + bytesPerSample, format) : left;
                    stereo.Add(left);
                    stereo.Add(right);
                }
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

    private static float Value(byte* at, AudioFormat format) => format switch
    {
        { IsFloat: true } => *(float*)at,
        { Bits: 16 } => *(short*)at / 32768f,
        { Bits: 24 } => ((at[0] << 8) | (at[1] << 16) | (at[2] << 24)) / 2147483648f,
        _ => *(int*)at / 2147483648f,
    };

    public static string Explain(Exception e) => (uint)e.HResult switch
    {
        0x80070005 => "Windows doesn't let desktop apps use the microphone: Settings → Privacy & security → Microphone → Let desktop apps access your microphone.",
        _ => e is InvalidOperationException ? e.Message : "Microphone: " + e.Message,
    };

    /// <summary>Linear resampling of interleaved stereo, continuous from one piece to the next.</summary>
    private sealed class Resampler(int from, int to)
    {
        private readonly double _step = (double)from / to;
        private readonly List<float> _output = [];
        private float _lastLeft, _lastRight;
        private double _position; // in input frames, 0 = the last frame of the piece before

        public List<float> Process(List<float> input)
        {
            _output.Clear();
            if (from == to)
            {
                _output.AddRange(input);
                return _output;
            }
            var frames = input.Count / 2;
            float Left(int i) => i == 0 ? _lastLeft : input[(i - 1) * 2];
            float Right(int i) => i == 0 ? _lastRight : input[(i - 1) * 2 + 1];
            while (_position < frames)
            {
                var i = (int)_position;
                var t = (float)(_position - i);
                _output.Add(Left(i) + (Left(i + 1) - Left(i)) * t);
                _output.Add(Right(i) + (Right(i + 1) - Right(i)) * t);
                _position += _step;
            }
            _position -= frames;
            if (frames > 0)
            {
                _lastLeft = input[(frames - 1) * 2];
                _lastRight = input[(frames - 1) * 2 + 1];
            }
            return _output;
        }
    }

    [DllImport("ole32.dll")] internal static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr result);
}
