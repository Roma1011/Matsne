using System.Windows;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

/// <summary>The check before a lesson. Hidden from every capture, like the control panel.</summary>
public partial class ReadyCheckWindow : Window
{
    public ReadyCheckWindow(ReadyCheckViewModel vm)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContext = vm;
        Closed += (_, _) => vm.Close();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
