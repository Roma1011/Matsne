using System.Windows;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

public partial class SetupGuideWindow : Window
{
    public SetupGuideWindow(SetupGuideViewModel vm)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContext = vm;
        vm.CloseRequested += Close;
        Loaded += async (_, _) =>
        {
            try
            {
                await vm.StartAsync();
            }
            catch (Exception ex)
            {
                vm.OnError(ex);
            }
        };
        Closed += async (_, _) => await vm.CloseAsync();
    }
}
