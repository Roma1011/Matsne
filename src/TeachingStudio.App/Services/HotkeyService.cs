using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace TeachingStudio.App.Services;

/// <summary>A key plus modifiers, written like "Ctrl+Alt+F1".</summary>
public readonly record struct HotkeyGesture(ModifierKeys Modifiers, Key Key)
{
    public bool IsEmpty => Key == Key.None;

    public override string ToString()
    {
        if (IsEmpty) return "";
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Key.ToString());
        return string.Join("+", parts);
    }

    public static HotkeyGesture Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return default;
        var modifiers = ModifierKeys.None;
        var key = Key.None;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "win" or "windows": modifiers |= ModifierKeys.Windows; break;
                default:
                    if (!Enum.TryParse(raw, ignoreCase: true, out key))
                        throw new FormatException($"Unknown key '{raw}' in hotkey '{text}'.");
                    break;
            }
        }
        return new HotkeyGesture(modifiers, key);
    }

    /// <summary>
    /// What was pressed in a box for a hotkey: the keys as text, "" for the ones that empty it, and null while the
    /// combination is not complete. Tab keeps moving to the next box; everything else stays with the box.
    /// </summary>
    public static string? Typed(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab) return null;
        e.Handled = true;
        return key switch
        {
            Key.Back or Key.Delete or Key.Escape => "",
            Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
                or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed => null,
            _ => new HotkeyGesture(Keyboard.Modifiers, key).ToString(),
        };
    }

    /// <summary>Plain F-keys collide with PowerPoint (F5 = start slide show) and editors (F5 = debug, F2 = rename).</summary>
    public bool CollidesWithAppShortcuts =>
        Modifiers is ModifierKeys.None or ModifierKeys.Shift && Key is >= Key.F1 and <= Key.F12;
}

/// <summary>
/// System-wide hotkeys through RegisterHotKey. A registered combination is delivered only to this app,
/// so it never also triggers the focused application (e.g. PowerPoint).
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _handlers = new();
    private readonly HashSet<HotkeyGesture> _gestures = [];
    private int _nextId = 0x5100;

    public HotkeyService()
    {
        // A message-only window receives WM_HOTKEY independent of the UI windows.
        _source = new HwndSource(new HwndSourceParameters("TeachingStudioHotkeys") { ParentWindow = new IntPtr(-3) });
        _source.AddHook(WndProc);
    }

    /// <summary>Registers a hotkey; returns an error message when Windows refuses (already taken).</summary>
    public string? Register(HotkeyGesture gesture, Action handler)
    {
        if (gesture.IsEmpty) return null;
        var id = _nextId++;
        var modifiers = ModNoRepeat;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= 0x1;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= 0x2;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= 0x4;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= 0x8;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(gesture.Key);

        if (!RegisterHotKey(_source.Handle, id, modifiers, vk))
            return $"{gesture} is already used by another application.";
        _handlers[id] = handler;
        _gestures.Add(gesture);
        return null;
    }

    /// <summary>The combination is one of ShowBright's own now.</summary>
    public bool IsRegistered(HotkeyGesture gesture) => _gestures.Contains(gesture);

    public void UnregisterAll()
    {
        foreach (var id in _handlers.Keys) UnregisterHotKey(_source.Handle, id);
        _handlers.Clear();
        _gestures.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _handlers.TryGetValue(wParam.ToInt32(), out var handler))
        {
            handled = true;
            handler();
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
