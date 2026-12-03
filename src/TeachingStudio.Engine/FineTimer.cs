using System.Runtime.InteropServices;

namespace TeachingStudio.Engine;

/// <summary>
/// While pictures are taken or sent, a wait of 1 ms is one of 1 ms, not 15.6. Windows 11 ends that for programs whose
/// windows are all covered (by a game in full screen, for example), and slows them down, unless they say that they need it.
/// </summary>
internal static class FineTimer
{
    private static int _told;

    public static void Begin()
    {
        if (Interlocked.Exchange(ref _told, 1) == 0)
        {
            // The two rules this program decides about itself, and both off. Windows 10 knows only the first and refuses both together.
            if (!Set(ExecutionSpeed | IgnoreTimerResolution)) Set(ExecutionSpeed);
        }
        timeBeginPeriod(1);
    }

    public static void End() => timeEndPeriod(1);

    private static bool Set(uint rules)
    {
        var state = new PowerThrottling { Version = 1, ControlMask = rules, StateMask = 0 };
        return SetProcessInformation(GetCurrentProcess(), 4 /* ProcessPowerThrottling */, ref state, Marshal.SizeOf<PowerThrottling>());
    }

    private const uint ExecutionSpeed = 1, IgnoreTimerResolution = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling
    {
        public uint Version, ControlMask, StateMask;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessInformation(IntPtr process, int what, ref PowerThrottling value, int size);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
