using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// Reads what the computer plays, as heard from Windows' default speakers or headphones: stereo at 48 kHz
/// (WASAPI loopback). While nothing plays, nothing comes.
/// </summary>
internal sealed unsafe class ComputerSound : IDisposable
{
    private const int Rate = Microphone.Rate, Channels = Microphone.Channels;
    private readonly List<float> _sound = [];
    private readonly string _device;
    private IntPtr _client, _capture;

    public ComputerSound()
    {
        var device = DefaultSpeakers(out _device);
        if (device == 0) throw new InvalidOperationException("Windows has no speakers or headphones to listen to.");
        try
        {
            var iid = IID_IAudioClient;
            fixed (IntPtr* client = &_client)
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Com.Vtbl(device)[3])(device, &iid, 0x17, 0, client), "Listening to the computer's sound");
            var format = stackalloc byte[18];
            FloatStereo(format);
            const uint loopback = 0x00020000, convert = 0x80000000, goodConversion = 0x08000000;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, byte*, Guid*, int>)Com.Vtbl(_client)[3])(
                _client, 0, loopback | convert | goodConversion, 5_000_000, 0, format, null), "Listening to the computer's sound");
            _capture = StartReading(_client, "Listening to the computer's sound");
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Com.Release(ref device);
        }
    }

    /// <summary>The sound since the last call, interleaved stereo; empty while nothing plays. Valid until the next call.</summary>
    public List<float> Read()
    {
        ReadInto(_sound, _capture, "Reading the computer's sound");
        return _sound;
    }

    // ------------------------------------------------------------------ the same for one program

    internal static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");

    /// <summary>WAVEFORMATEX: 32-bit float stereo; Windows converts whatever the speakers run in.</summary>
    internal static void FloatStereo(byte* format)
    {
        *(ushort*)format = 3;
        *(ushort*)(format + 2) = Channels;
        *(uint*)(format + 4) = Rate;
        *(uint*)(format + 8) = Rate * Channels * 4;
        *(ushort*)(format + 12) = Channels * 4;
        *(ushort*)(format + 14) = 32;
        *(ushort*)(format + 16) = 0;
    }

    /// <summary>Starts an opened audio client and returns what its sound is read from (IAudioCaptureClient).</summary>
    internal static IntPtr StartReading(IntPtr client, string step)
    {
        var iid = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
        IntPtr capture;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(client)[14])(client, &iid, &capture), step);
        try
        {
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(client)[10])(client), step);
            return capture;
        }
        catch
        {
            Com.Release(ref capture);
            throw;
        }
    }

    internal static void ReadInto(List<float> sound, IntPtr capture, string step)
    {
        sound.Clear();
        var vtbl = Com.Vtbl(capture);
        while (true)
        {
            uint frames = 0, flags = 0;
            byte* data;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, ulong*, ulong*, int>)vtbl[3])(capture, &data, &frames, &flags, null, null), step);
            if (frames == 0) return;
            var silent = (flags & 0x2) != 0;
            for (var i = 0; i < frames * Channels; i++) sound.Add(silent ? 0 : ((float*)data)[i]);
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)vtbl[4])(capture, frames), step);
        }
    }

    internal static void Close(ref IntPtr client, ref IntPtr capture)
    {
        if (client != 0) ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(client)[11])(client);
        Com.Release(ref capture);
        Com.Release(ref client);
    }

    /// <summary>Another device is Windows' default now (headphones were plugged in): this one hears nothing any more.</summary>
    public bool IsOutdated
    {
        get
        {
            var device = DefaultSpeakers(out var id);
            Com.Release(ref device);
            return id != _device;
        }
    }

    public void Dispose() => Close(ref _client, ref _capture);

    internal static IntPtr DefaultSpeakers(out string name)
    {
        name = "";
        var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        var iid = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
        if (Microphone.CoCreateInstance(ref clsid, 0, 0x17, ref iid, out var enumerator) < 0) return 0;
        IntPtr device = 0;
        try
        {
            // eRender, eConsole
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Com.Vtbl(enumerator)[4])(enumerator, 0, 0, &device) < 0) return 0;
            char* id;
            if (((delegate* unmanaged[Stdcall]<IntPtr, char**, int>)Com.Vtbl(device)[5])(device, &id) >= 0)
            {
                name = new string(id);
                Marshal.FreeCoTaskMem((IntPtr)id);
            }
            return device;
        }
        finally
        {
            Com.Release(ref enumerator);
        }
    }
}
