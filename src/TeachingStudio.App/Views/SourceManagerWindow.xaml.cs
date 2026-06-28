using System.Windows;
using TeachingStudio.App.Services;

namespace TeachingStudio.App.Views;

public partial class SourceManagerWindow : Window
{
    public SourceManagerWindow()
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
    }
}
