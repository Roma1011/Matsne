using System.Globalization;
using System.Windows;
using System.Windows.Data;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Assistants;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App;

public partial class App : Application
{
    private const string InstanceName = @"Local\TeachingStudio.ControlPanel";

    private Mutex? _singleInstance;
    private EventWaitHandle? _showRequest;
    private StudioLog? _log;
    private MainViewModel? _main;
    private AssistantListener? _assistants;
    private DateTime _lastErrorShown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One instance only: global hotkeys can be registered by a single process.
        // --data <folder>: settings of its own (a demonstration, support, tests), beside the user's own studio.
        var data = ArgumentAfter(e.Args, "--data");
        var instance = InstanceName + (data is null ? "" : ".Data");
        _singleInstance = new Mutex(true, instance, out var first);
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, instance + ".Show");
        if (!first)
        {
            // Started again (the desktop shortcut): the one that runs comes to the front.
            _showRequest.Set();
            Shutdown();
            return;
        }

        try
        {
            var store = new StudioConfigStore(data);
            _log = new StudioLog(store.Folder);
            _log.Write("Info", $"---- {AppInfo.Name} {AppInfo.Version} starts ----");
            CatchErrors();

            var controller = new StudioController(store);
            PanelThemes.Apply(controller.Config.Panel.Theme);
            // --allow-capture: show the panel in screenshots for this run (documentation, support).
            CaptureGuard.Enabled = controller.Config.HideControlPanelFromCapture &&
                                   !e.Args.Contains("--allow-capture", StringComparer.OrdinalIgnoreCase);
            _main = new MainViewModel(controller, _log);
            var window = new MainWindow { DataContext = _main };
            MainWindow = window;
            window.Show();
            ShowWhenAsked(window);
            // The very first start opens the setup guide; afterwards it is in the menu.
            if (!controller.Config.SetupCompleted) _main.OpenSetupGuideCommand.Execute(null);
            SessionEnding += (_, _) => _main.Recording.FinishNow();
            await _main.StartAsync();
            var commands = new AssistantCommands(_main);
            _assistants = new AssistantListener(AssistantPipe.NameFor(ownData: data is not null), call => Dispatcher.InvokeAsync(() => commands.RunAsync(call)).Task.Unwrap(),
                problem => _main.Log($"AI assistants can't reach ShowBright: {problem}", LogLevel.Warning));
            _assistants.Start();
        }
        catch (Exception ex)
        {
            _log?.Write(ex, "Start");
            MessageBox.Show(
                $"ShowBright could not start.\n\n{ex.Message}\n\n" +
                (_log is null ? "" : $"What happened is written in {_log.FileOf(DateTime.Now)}."),
                AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>
    /// Errors nobody handled are written to the log. Those of the user interface do not end the program: a lesson goes
    /// on, and viewers keep seeing the picture.
    /// </summary>
    private void CatchErrors()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            _log?.Write(args.Exception, "Unexpected error");
            // The same error may come with every picture drawn: not a line each time.
            if (DateTime.Now - _lastErrorShown < TimeSpan.FromSeconds(5)) return;
            _lastErrorShown = DateTime.Now;
            _main?.Log($"Unexpected error: {args.Exception.Message} Details are in the log (Settings, About).", LogLevel.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) _log?.Write(ex, "ShowBright ends because of an error");
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
            _log?.Write(args.Exception, "Error in the background");
        };
    }

    private void ShowWhenAsked(MainWindow window) =>
        ThreadPool.RegisterWaitForSingleObject(_showRequest!, (_, _) => Dispatcher.BeginInvoke(window.ComeToFront), null, Timeout.Infinite, executeOnlyOnce: false);

    private static string? ArgumentAfter(string[] args, string name)
    {
        var at = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _assistants?.Dispose();
        if (_main is not null)
        {
            await _main.DisposeAsync();
            _log?.Write("Info", $"---- {AppInfo.Name} ends ----");
        }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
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
