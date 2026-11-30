using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TeachingStudio.Setup;

public partial class WizardWindow : Window
{
    private readonly WizardViewModel _vm;

    public WizardWindow(WizardViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.CloseRequested += Close;
        SourceInitialized += (_, _) =>
        {
            var dark = 1; // the title bar too; an older Windows 10 leaves it light
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, UseDarkTitleBar, ref dark, sizeof(int));
        };
    }

    private const int UseDarkTitleBar = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>Never closes halfway through copying files.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_vm.IsWorking) e.Cancel = true;
        base.OnClosing(e);
    }
}
