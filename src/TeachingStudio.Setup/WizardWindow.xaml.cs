using System.ComponentModel;
using System.Windows;

namespace TeachingStudio.Setup;

public partial class WizardWindow : Window
{
    private readonly WizardViewModel _vm;

    public WizardWindow(WizardViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.CloseRequested += Close;
    }

    /// <summary>Never closes halfway through copying files.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_vm.IsWorking) e.Cancel = true;
        base.OnClosing(e);
    }
}
