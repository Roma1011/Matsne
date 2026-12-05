using System.Diagnostics;
using System.Runtime.InteropServices;
using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>
/// Reads what one program plays, with everything it started, and nothing else: stereo at 48 kHz (WASAPI process loopback,
/// Windows 10 version 2004 and later).
/// </summary>
internal sealed unsafe class ProgramSound : IDisposable
{
    private const string Step = "Listening to a program";
    private readonly List<float> _sound = [];
    private IntPtr _client, _capture;

    public ProgramSound(int processId)
    {
        ProcessId = processId;
        try
        {
            _client = Open(processId);
            var format = stackalloc byte[18];
            ComputerSound.FloatStereo(format);
            const uint loopback = 0x00020000, convert = 0x80000000, goodConversion = 0x08000000;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, byte*, Guid*, int>)Com.Vtbl(_client)[3])(
                _client, 0, loopback | convert | goodConversion, 5_000_000, 0, format, null), Step);
            _capture = ComputerSound.StartReading(_client, Step);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int ProcessId { get; }

    /// <summary>The sound since the last call, interleaved stereo; empty while nothing plays. Valid until the next call.</summary>
    public List<float> Read()
    {
        ComputerSound.ReadInto(_sound, _capture, Step);
        return _sound;
    }

    public void Dispose() => ComputerSound.Close(ref _client, ref _capture);

    /// <summary>Windows opens it on a thread of its own and tells when it is done.</summary>
    private static IntPtr Open(int processId)
    {
        var what = stackalloc int[3] { 1 /* one program */, processId, 0 /* with what it started */ };
        // PROPVARIANT with a blob
        var parameters = stackalloc byte[24];
        new Span<byte>(parameters, 24).Clear();
        *(ushort*)parameters = 65;
        *(uint*)(parameters + 8) = 12;
        *(IntPtr*)(parameters + 16) = (IntPtr)what;

        var iid = ComputerSound.IID_IAudioClient;
        var done = new Done();
        var callback = Marshal.GetComInterfaceForObject<Done, IActivateAudioInterfaceCompletionHandler>(done);
        IntPtr operation = 0, client = 0;
        try
        {
            Com.Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, (IntPtr)parameters, callback, out operation), Step);
            if (!done.Opened.Wait(5000)) throw new TimeoutException("Windows does not answer when a program is to be heard.");
            int result;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, IntPtr*, int>)Com.Vtbl(operation)[3])(operation, &result, &client), Step);
            Com.Check(result, Step);
            return client;
        }
        finally
        {
            Com.Release(ref operation);
            Marshal.Release(callback);
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Done : IActivateAudioInterfaceCompletionHandler
    {
        public ManualResetEventSlim Opened { get; } = new();

        public int ActivateCompleted(IntPtr operation)
        {
            Opened.Set();
            return 0;
        }
    }

    [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string device, ref Guid iid, IntPtr parameters, IntPtr handler, out IntPtr operation);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceCompletionHandler
{
    [PreserveSig] int ActivateCompleted(IntPtr operation);
}

/// <summary>A program that can be heard.</summary>
/// <param name="File">Its file name, for example "chrome.exe".</param>
/// <param name="IsPlaying">It plays something at this moment.</param>
public sealed record SoundingProgram(string File, bool IsPlaying);

/// <summary>Which programs run, who started whom, and which of them play sound.</summary>
public static unsafe class SoundPrograms
{
    /// <summary>The web page inside another program: people know that one, not this.</summary>
    private const string PagePart = "msedgewebview2.exe";

    /// <summary>The programs Windows has a volume for just now, those that play first. Windows' own sounds are not among them.</summary>
    public static IReadOnlyList<SoundingProgram> List()
    {
        var running = Running();
        return [.. Sessions().Where(s => s.ProcessId != Environment.ProcessId).Select(s => (File: OwnerOf(s.ProcessId, running), s.IsPlaying)).Where(s => s.File is not null)
            .GroupBy(s => s.File!, StringComparer.OrdinalIgnoreCase).Select(g => new SoundingProgram(g.Key, g.Any(s => s.IsPlaying)))
            .OrderByDescending(p => p.IsPlaying).ThenBy(p => p.File, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The processes to listen to for these programs: the first of each, since what it started is heard with it. One that
    /// another chosen program started is left out, or it would be heard twice.
    /// </summary>
    internal static List<int> Roots(IReadOnlyCollection<string> files) => Roots(files, Running());

    internal static List<int> Roots(IReadOnlyCollection<string> files, IReadOnlyDictionary<int, (int Parent, string File)> running)
    {
        var wanted = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. running.Where(p => wanted.Contains(p.Value.File) && !Ancestors(p.Key, running).Any(a => wanted.Contains(running[a].File))).Select(p => p.Key)];
    }

    private static string? OwnerOf(int processId, IReadOnlyDictionary<int, (int Parent, string File)> running)
    {
        if (!running.TryGetValue(processId, out var process)) return null;
        if (!process.File.Equals(PagePart, StringComparison.OrdinalIgnoreCase)) return process.File;
        foreach (var ancestor in Ancestors(processId, running))
            if (!running[ancestor].File.Equals(PagePart, StringComparison.OrdinalIgnoreCase)) return running[ancestor].File;
        return process.File;
    }

    private static IEnumerable<int> Ancestors(int processId, IReadOnlyDictionary<int, (int Parent, string File)> running)
    {
        // Windows gives the numbers of ended processes to new ones, so the chain could be a circle.
        var seen = new HashSet<int> { processId };
        while (running.TryGetValue(processId, out var process) && seen.Add(process.Parent) && running.ContainsKey(process.Parent)) yield return processId = process.Parent;
    }

    private static Dictionary<int, (int Parent, string File)> Running()
    {
        var all = new Dictionary<int, (int, string)>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot is 0 or -1) return all;
        try
        {
            var entry = new Entry { Size = (uint)sizeof(Entry) };
            for (var more = Process32FirstW(snapshot, &entry); more != 0; more = Process32NextW(snapshot, &entry))
                all[(int)entry.ProcessId] = ((int)entry.Parent, new string(entry.File));
        }
        finally { CloseHandle(snapshot); }
        return all;
    }

    private static List<(int ProcessId, bool IsPlaying)> Sessions()
    {
        const string step = "Looking for programs that play sound";
        var found = new List<(int, bool)>();
        var device = ComputerSound.DefaultSpeakers(out _);
        if (device == 0) return found;
        IntPtr manager = 0, sessions = 0;
        try
        {
            var iid = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"); // IAudioSessionManager2
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Com.Vtbl(device)[3])(device, &iid, 0x17, 0, &manager), step);
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(manager)[5])(manager, &sessions), step);
            int count;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Com.Vtbl(sessions)[3])(sessions, &count), step);
            for (var i = 0; i < count; i++)
            {
                IntPtr control;
                if (((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)Com.Vtbl(sessions)[4])(sessions, i, &control) < 0) continue;
                var session = Com.TryQuery(control, new Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")); // IAudioSessionControl2
                Marshal.Release(control);
                if (session == 0) continue;
                uint process;
                int state;
                var isWindows = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(session)[15])(session) == 0;
                if (!isWindows && ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Com.Vtbl(session)[14])(session, &process) >= 0 && process != 0 &&
                    ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Com.Vtbl(session)[3])(session, &state) >= 0 && state != 2)
                    found.Add(((int)process, state == 1));
                Marshal.Release(session);
            }
            return found;
        }
        finally
        {
            Com.Release(ref sessions);
            Com.Release(ref manager);
            Com.Release(ref device);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Entry
    {
        public uint Size, Usage, ProcessId;
        public IntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        public fixed char File[260];
    }

    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint what, uint process);
    [DllImport("kernel32.dll")] private static extern int Process32FirstW(IntPtr snapshot, Entry* entry);
    [DllImport("kernel32.dll")] private static extern int Process32NextW(IntPtr snapshot, Entry* entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
