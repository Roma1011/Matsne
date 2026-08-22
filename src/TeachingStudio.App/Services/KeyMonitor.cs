using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace TeachingStudio.App.Services;

/// <summary>
/// Reports key combinations (Ctrl+S, Shift+F5, F5), never plain typing: letters, digits and the characters of a
/// password are dropped here, before anything else sees them.
/// <para>
/// It listens with Raw Input, which hands over a copy of what was typed. Unlike a keyboard hook, it cannot delay or
/// swallow a key, so typing in the editor stays as fast as it is, whatever Teaching Studio is doing.
/// </para>
/// </summary>
public sealed class KeyMonitor : IDisposable
{
    private readonly KeyCombinations _combinations = new();
    private HwndSource? _source;

    /// <summary>A combination was pressed: its keys as they are shown, and the same as a hotkey.</summary>
    public event Action<IReadOnlyList<string>, HotkeyGesture>? Pressed;

    public bool IsRunning => _source is not null;

    /// <summary>Starts listening; returns an error message when Windows refuses.</summary>
    public string? Start()
    {
        if (_source is not null) return null;
        _combinations.Reset();
        var source = new HwndSource(new HwndSourceParameters("TeachingStudioKeys") { ParentWindow = new IntPtr(-3) });
        source.AddHook(WndProc);
        var device = new RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = RIDEV_INPUTSINK, Target = source.Handle };
        if (!RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
        {
            var error = Marshal.GetLastWin32Error();
            source.Dispose();
            return $"Windows did not let Teaching Studio see the keyboard (error {error}).";
        }
        _source = source;
        return null;
    }

    public void Stop()
    {
        if (_source is null) return;
        var device = new RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = RIDEV_REMOVE, Target = IntPtr.Zero };
        RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        _source.RemoveHook(WndProc);
        _source.Dispose();
        _source = null;
    }

    public void Dispose() => Stop();

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_INPUT) return IntPtr.Zero;
        var size = (uint)Marshal.SizeOf<RAWKEYBOARDINPUT>();
        if (GetRawInputData(lParam, RID_INPUT, out var input, ref size, (uint)Marshal.SizeOf<RAWINPUTHEADER>()) == uint.MaxValue ||
            input.Header.Type != RIM_TYPEKEYBOARD) return IntPtr.Zero;
        var key = input.Keyboard;
        if (key.VKey is 0 or 255) return IntPtr.Zero;
        if (_combinations.Handle(key.VKey, down: (key.Flags & RI_KEY_BREAK) == 0, extended: (key.Flags & RI_KEY_E0) != 0) is { } pressed)
            Pressed?.Invoke(pressed.Keys, pressed.Gesture);
        return IntPtr.Zero; // Windows frees the input in its default handling
    }

    private const int WM_INPUT = 0x00FF;
    private const uint RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1, RID_INPUT = 0x10000003, RIM_TYPEKEYBOARD = 1;
    private const ushort RI_KEY_BREAK = 1, RI_KEY_E0 = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER { public uint Type, Size; public IntPtr Device, WParam; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWKEYBOARD { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, ExtraInformation; }

    /// <summary>RAWINPUT with the keyboard; the padding makes it as large as with the mouse, the largest member.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RAWKEYBOARDINPUT { public RAWINPUTHEADER Header; public RAWKEYBOARD Keyboard; private readonly ulong _room; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr input, uint command, out RAWKEYBOARDINPUT data, ref uint size, uint headerSize);
}

/// <summary>Turns single key presses into combinations, and knows which ones may be shown.</summary>
public sealed class KeyCombinations
{
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    private bool _ctrl, _alt, _altGr, _shift, _win;

    /// <summary>Whether a modifier is really held down; replaced in tests.</summary>
    public Func<int, bool> IsHeld { get; set; } = key => (GetAsyncKeyState(key) & 0x8000) != 0;

    public void Reset() => _ctrl = _alt = _altGr = _shift = _win = false;

    /// <summary>One key went down or up. Returns the combination when a key completes one that may be shown.</summary>
    public (IReadOnlyList<string> Keys, HotkeyGesture Gesture)? Handle(int virtualKey, bool down, bool extended)
    {
        switch (virtualKey)
        {
            case VK_CONTROL: _ctrl = down; return null;
            case VK_MENU:
                _alt = down;
                _altGr = down && extended;
                return null;
            case VK_SHIFT: _shift = down; return null;
            case VK_LWIN or VK_RWIN: _win = down; return null;
        }
        if (!down) return null;
        // A key released while Windows showed a password or permission prompt never reached this program.
        if (_ctrl && !IsHeld(VK_CONTROL)) _ctrl = false;
        if (_alt && !IsHeld(VK_MENU)) _alt = _altGr = false;
        if (_shift && !IsHeld(VK_SHIFT)) _shift = false;
        if (_win && !IsHeld(VK_LWIN) && !IsHeld(VK_RWIN)) _win = false;

        var key = KeyInterop.KeyFromVirtualKey(virtualKey);
        var isFunctionKey = key is >= Key.F1 and <= Key.F24;
        // Plain typing (with Shift or AltGr too) is never shown: it may be a password.
        if (!isFunctionKey && (_altGr || !(_ctrl || _alt || _win))) return null;
        // Alt with the number pad types a character by its code.
        if (_alt && !_ctrl && !_win && key is >= Key.NumPad0 and <= Key.NumPad9) return null;
        if (Name(key) is not { } name) return null;

        var keys = new List<string>();
        var modifiers = ModifierKeys.None;
        if (_ctrl) { keys.Add("Ctrl"); modifiers |= ModifierKeys.Control; }
        if (_win) { keys.Add("Win"); modifiers |= ModifierKeys.Windows; }
        if (_alt) { keys.Add("Alt"); modifiers |= ModifierKeys.Alt; }
        if (_shift) { keys.Add("Shift"); modifiers |= ModifierKeys.Shift; }
        keys.Add(name);
        return (keys, new HotkeyGesture(modifiers, key));
    }

    /// <summary>A key as it is written on the keyboard; null for keys that say nothing to a student.</summary>
    private static string? Name(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => ((int)(key - Key.NumPad0)).ToString(),
        Key.OemPeriod or Key.Decimal => ".",
        Key.OemComma => ",",
        Key.OemMinus or Key.Subtract => "-",
        Key.OemPlus => "=",
        Key.Add => "+",
        Key.Multiply => "*",
        Key.Divide or Key.Oem2 => "/",
        Key.Oem1 => ";",
        Key.Oem3 => "`",
        Key.Oem4 => "[",
        Key.Oem5 => "\\",
        Key.Oem6 => "]",
        Key.Oem7 => "'",
        Key.Return => "Enter",
        Key.Space => "Space",
        Key.Tab => "Tab",
        Key.Back => "Backspace",
        Key.Delete => "Delete",
        Key.Insert => "Insert",
        Key.Escape => "Esc",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        Key.Left => "←",
        Key.Right => "→",
        Key.Up => "↑",
        Key.Down => "↓",
        _ => null,
    };

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
