using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private MainViewModel? _main;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One instance only: global hotkeys can be registered by a single process.
        _singleInstance = new Mutex(true, @"Local\TeachingStudio.ControlPanel", out var first);
        if (!first)
        {
            MessageBox.Show("Teaching Studio is already running.", "Teaching Studio", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            _main?.Log("Unexpected error: " + args.Exception.Message, LogLevel.Error);
            args.Handled = true;
        };

        var controller = new StudioController(new StudioConfigStore());
        // --allow-capture: show the panel in screenshots for this run (documentation, support).
        CaptureGuard.Enabled = controller.Config.HideControlPanelFromCapture &&
                               !e.Args.Contains("--allow-capture", StringComparer.OrdinalIgnoreCase);
        _main = new MainViewModel(controller);
        var window = new MainWindow { DataContext = _main };
        MainWindow = window;
        window.Show();
        // The very first start opens the setup guide; afterwards it is in the toolbar.
        if (!controller.Config.SetupCompleted) _main.OpenSetupGuideCommand.Execute(null);
        await _main.StartAsync();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_main is not null) await _main.DisposeAsync();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}

/// <summary>Maps a source/scene state name to its status colour.</summary>
public sealed class StateToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value?.ToString() switch
        {
            "Live" or "Ready" or "Connected" => "LiveBrush",
            "Warning" or "Missing" or "Unassigned" or "Connecting" => "WarnBrush",
            "Error" or "NotInObs" or "Disconnected" => "ErrorBrush",
            _ => "MutedBrush",
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Collapses an element when the bound value is null or an empty string.</summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null || value is string { Length: 0 } ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
