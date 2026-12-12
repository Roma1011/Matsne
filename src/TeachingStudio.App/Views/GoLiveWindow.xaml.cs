using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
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
        WindowPlaces.KeepOnScreen(this);
        DataContext = vm;
        // Programs that begin to play something come into the list by themselves.
        var look = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        look.Tick += async (_, _) =>
        {
            if (vm is { UseComputerSound: true, Sound.OnlyChosen: true }) await vm.Sound.LookAsync();
        };
        Loaded += async (_, _) =>
        {
            look.Start();
            await vm.Sound.LookAsync();
        };
        Closed += (_, _) =>
        {
            look.Stop();
            vm.KeepTypedKeys();
        };
    }

    private void OnKeyTyped(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox { DataContext: LiveServiceViewModel service } box) service.TypedKey = box.Password;
    }

    private void OnTokenTyped(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox { DataContext: AlertsViewModel alerts } box) alerts.TypedToken = box.Password;
    }

    /// <summary>A key that was saved does not stay in the field.</summary>
    private void OnKeyFieldShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is PasswordBox { IsVisible: false, Password.Length: > 0 } box) box.Clear();
    }
}
