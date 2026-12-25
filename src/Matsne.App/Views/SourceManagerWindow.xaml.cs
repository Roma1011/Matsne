using System.Windows;
using Matsne.App.Services;
using Matsne.App.ViewModels;

namespace Matsne.App.Views;

public partial class SourceManagerWindow : Window
{
    public SourceManagerWindow()
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        Closed += (_, _) => (DataContext as SourceManagerViewModel)?.Close();
    }
}
