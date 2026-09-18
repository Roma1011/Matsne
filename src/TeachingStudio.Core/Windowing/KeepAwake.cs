using System.Runtime.InteropServices;

namespace TeachingStudio.Core.Windowing;

/// <summary>
/// Keeps the screen on while students watch. Windows stops drawing windows when the screen turns off or locks, so
/// after some minutes without the mouse (a long explanation on one slide) students would see a frozen picture.
/// Call it on one thread only: Windows remembers the wish per thread, and drops it when the thread ends.
/// </summary>
public static class KeepAwake
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x1, DisplayRequired = 0x2;
    private static bool _on;

    public static bool IsOn => _on;

    public static void Set(bool on)
    {
        if (_on == on) return;
        if (SetThreadExecutionState(Continuous | (on ? SystemRequired | DisplayRequired : 0)) != 0) _on = on;
    }

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
}
