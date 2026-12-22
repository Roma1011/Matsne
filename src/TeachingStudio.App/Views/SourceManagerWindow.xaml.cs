using System.Windows;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

public partial class SourceManagerWindow : Window
{
    public SourceManagerWindow()
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        Closed += (_, _) => (DataContext as SourceManagerViewModel)?.Close();
    }
}
