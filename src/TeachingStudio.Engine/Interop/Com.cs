using System.Runtime.InteropServices;

namespace TeachingStudio.Engine.Interop;

/// <summary>A failed Windows call, with the step that failed in words and the HRESULT.</summary>
public sealed class CaptureException : Exception
{
    public CaptureException(string step, int hr) : base($"{step} failed (0x{hr:X8}).") => HResult = hr;
}

/// <summary>
/// Raw COM helpers. Methods are called through the object's vtable: slot 0-2 are IUnknown,
/// IInspectable-based (WinRT) interfaces add 3-5, so their own methods start at slot 6.
/// </summary>
internal static unsafe class Com
{
    public static void** Vtbl(IntPtr obj) => *(void***)obj;

    public static void Check(int hr, string step)
    {
        if (hr < 0) throw new CaptureException(step, hr);
    }

    public static IntPtr Query(IntPtr obj, Guid iid, string step)
    {
        Check(Marshal.QueryInterface(obj, in iid, out var result), step);
        return result;
    }

    public static IntPtr TryQuery(IntPtr obj, Guid iid) =>
        Marshal.QueryInterface(obj, in iid, out var result) >= 0 ? result : IntPtr.Zero;

    public static void Release(ref IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        Marshal.Release(obj);
        obj = IntPtr.Zero;
    }
}

/// <summary>WinRT activation without the Windows SDK projection.</summary>
internal static class WinRT
{
    public static IntPtr GetFactory(string runtimeClass, Guid iid)
    {
        Com.Check(WindowsCreateString(runtimeClass, runtimeClass.Length, out var name), "Naming " + runtimeClass);
        try
        {
            Com.Check(RoGetActivationFactory(name, ref iid, out var factory), "Opening " + runtimeClass);
            return factory;
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    /// <summary>Joins the thread to the multithreaded apartment (harmless when it already is).</summary>
    public static void InitializeThread() => RoInitialize(1);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);
}
