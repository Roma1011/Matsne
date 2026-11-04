using System.Windows;
using System.Windows.Controls;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

/// <summary>Going live on Twitch and YouTube. Hidden from every capture, like the control panel.</summary>
public partial class GoLiveWindow : Window
{
    public GoLiveWindow(LiveViewModel vm)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContext = vm;
        Closed += (_, _) => vm.KeepTypedKeys();
    }

    private void OnKeyTyped(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox { DataContext: LiveServiceViewModel service } box) service.TypedKey = box.Password;
    }

    /// <summary>A key that was saved does not stay in the field.</summary>
    private void OnKeyFieldShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is PasswordBox { IsVisible: false, Password.Length: > 0 } box) box.Clear();
    }
}
