using System.ComponentModel;
using System.Windows;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

public partial class MainWindow : Window
{
    private SourceManagerWindow? _sources;
    private SettingsWindow? _settings;

    public MainWindow()
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.OpenSourcesRequested += () => ShowSources(vm);
            vm.OpenSettingsRequested += () => ShowSettings(vm);
        };
    }

    private void ShowSources(MainViewModel vm)
    {
        if (_sources is { IsLoaded: true })
        {
            _sources.Activate();
            return;
        }
        _sources = new SourceManagerWindow { Owner = this, DataContext = new SourceManagerViewModel(vm) };
        _sources.Show();
    }

    private void ShowSettings(MainViewModel vm)
    {
        if (_settings is { IsLoaded: true })
        {
            _settings.Activate();
            return;
        }
        _settings = new SettingsWindow(vm) { Owner = this };
        _settings.Show();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _sources?.Close();
        _settings?.Close();
        base.OnClosing(e);
    }
}
