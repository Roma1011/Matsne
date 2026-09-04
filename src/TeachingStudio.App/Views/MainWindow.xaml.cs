using System.ComponentModel;
using System.Windows;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

public partial class MainWindow : Window
{
    private SourceManagerWindow? _sources;
    private SettingsWindow? _settings;
    private SetupGuideWindow? _guide;
    private SharePickerWindow? _sharePicker;

    public MainWindow()
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.OpenSourcesRequested += () => ShowSources(vm);
            vm.OpenSettingsRequested += () => ShowSettings(vm);
            vm.OpenSetupGuideRequested += () => ShowSetupGuide(vm);
            vm.Share.ChooseRequested += () => ShowSharePicker(vm);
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

    private void ShowSetupGuide(MainViewModel vm)
    {
        if (_guide is { IsLoaded: true })
        {
            _guide.Activate();
            return;
        }
        _guide = new SetupGuideWindow(new SetupGuideViewModel(vm)) { Owner = this };
        _guide.Show();
    }

    private void ShowSharePicker(MainViewModel vm)
    {
        if (PresentationSource.FromVisual(this) is null) return; // the hotkey, while the app closes
        if (_sharePicker is { IsLoaded: true })
        {
            _sharePicker.Activate();
            return;
        }
        // An owned window is hidden along with a minimized owner; the hotkey works then too.
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _sharePicker = new SharePickerWindow(new SharePickerViewModel(vm)) { Owner = this };
        _sharePicker.Show();
        _sharePicker.Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _sources?.Close();
        _settings?.Close();
        _guide?.Close();
        _sharePicker?.Close();
        base.OnClosing(e);
    }
}
