using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using TeachingStudio.App.Services;

namespace TeachingStudio.App.Views;

/// <summary>
/// The panel as a small bar in front of everything, for a lesson on one screen. Like the panel it is hidden from every
/// capture. Clicking it leaves the keyboard where it is: the slide show goes on with the arrow keys.
/// </summary>
public partial class CompactWindow : Window
{
    public CompactWindow()
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        SourceInitialized += (_, _) => LeaveKeyboard(this);
        Loaded += (_, _) =>
        {
            // The first time: in the middle at the top, where it covers the least of a slide.
            if (_placed) return;
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Top + 12;
        };
    }

    /// <summary>A click on the window leaves the keyboard with the program that has it.</summary>
    public static void LeaveKeyboard(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        SetWindowLongPtr(handle, ExStyle, new IntPtr(GetWindowLongPtr(handle, ExStyle).ToInt64() | NoActivate));
    }

    private bool _placed;

    /// <summary>The bar opens where it was; without this it goes to the middle at the top.</summary>
    public void KeepPlace() => _placed = true;

    /// <summary>The whole panel should come back.</summary>
    public event Action? PanelRequested;

    private void OnPanel(object sender, RoutedEventArgs e) => PanelRequested?.Invoke();

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private const int ExStyle = -20;
    private const long NoActivate = 0x08000000;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
}
