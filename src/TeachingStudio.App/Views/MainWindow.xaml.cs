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
    private SplitPickerWindow? _splitPicker;
    private LessonWindow? _lessons;
    private ReadyCheckWindow? _ready;
    private CompactWindow? _compact;

    public MainWindow()
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            WindowPlaces.Restore(this, vm.Studio.Config.Panel.Window);
            vm.OpenSourcesRequested += () => ShowSources(vm);
            vm.OpenSettingsRequested += page => ShowSettings(vm, page);
            vm.OpenSetupGuideRequested += () => ShowSetupGuide(vm);
            vm.Share.ChooseRequested += () => ShowSharePicker(vm);
            vm.SplitChooseRequested += () => ShowSplitPicker(vm);
            vm.Lesson.EditRequested += () => ShowLessons(vm);
            vm.ReadyCheckRequested += () => ShowReadyCheck(vm);
            vm.CompactRequested += () => ToggleCompact(vm);
        };
        // The small pictures are drawn only while somebody can see them.
        StateChanged += (_, _) => TellVisible();
        IsVisibleChanged += (_, _) => TellVisible();
    }

    private void TellVisible()
    {
        if (DataContext is MainViewModel vm) vm.PanelVisible = IsVisible && WindowState != WindowState.Minimized;
    }

    /// <summary>The program was started a second time, or something needs the panel: it comes to the front.</summary>
    public void ComeToFront()
    {
        if (_compact is not null) CloseCompact();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        // Windows lets a program in the background only blink in the taskbar; a moment on top is allowed.
        Topmost = true;
        Activate();
        Topmost = false;
    }

    // ------------------------------------------------------------------ windows

    /// <summary>Shows a window over the panel, or brings the one that is already open to the front.</summary>
    private T Open<T>(T? open, Func<T> create) where T : Window
    {
        if (open is { IsLoaded: true })
        {
            open.Activate();
            return open;
        }
        // An owned window is hidden along with a minimized owner; hotkeys work then too.
        if (IsVisible && WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        var window = create();
        window.Owner = this;
        // Beside the compact bar there is no panel to be in the middle of.
        if (!IsVisible) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.Show();
        window.Activate();
        return window;
    }

    /// <summary>A hotkey can still arrive while the program closes.</summary>
    private bool IsClosed => PresentationSource.FromVisual(this) is null;

    private void ShowSources(MainViewModel vm) =>
        _sources = Open(_sources, () => new SourceManagerWindow { DataContext = new SourceManagerViewModel(vm) });

    private void ShowSettings(MainViewModel vm, string? page)
    {
        _settings = Open(_settings, () => new SettingsWindow(vm));
        if (page is not null) _settings.ShowPage(page);
    }

    private void ShowSetupGuide(MainViewModel vm) => _guide = Open(_guide, () => new SetupGuideWindow(new SetupGuideViewModel(vm)));
    private void ShowLessons(MainViewModel vm) => _lessons = Open(_lessons, () => new LessonWindow(new LessonEditorViewModel(vm)));
    private void ShowReadyCheck(MainViewModel vm) => _ready = Open(_ready, () => new ReadyCheckWindow(new ReadyCheckViewModel(vm)));

    private void ShowSharePicker(MainViewModel vm)
    {
        if (!IsClosed) _sharePicker = Open(_sharePicker, () => new SharePickerWindow(new SharePickerViewModel(vm)));
    }

    private void ShowSplitPicker(MainViewModel vm)
    {
        if (!IsClosed) _splitPicker = Open(_splitPicker, () => new SplitPickerWindow(new SplitPickerViewModel(vm)));
    }

    // ------------------------------------------------------------------ compact bar

    private void ToggleCompact(MainViewModel vm)
    {
        if (IsClosed) return;
        if (_compact is not null)
        {
            ComeToFront();
            return;
        }
        _compact = new CompactWindow { DataContext = vm };
        if (vm.Studio.Config.Panel.Bar.IsSet)
        {
            _compact.KeepPlace();
            WindowPlaces.Restore(_compact, vm.Studio.Config.Panel.Bar);
        }
        _compact.PanelRequested += ComeToFront;
        // Closed some other way (its taskbar button, Alt+F4): without the panel nothing of Teaching Studio would be left to click.
        _compact.Closed += (_, _) =>
        {
            if (_compact is null || IsClosed) return;
            _compact = null;
            ComeToFront();
        };
        _compact.Show();
        Hide();
    }

    private void CloseCompact()
    {
        if (_compact is not { } bar) return;
        _compact = null;
        if (DataContext is MainViewModel vm) WindowPlaces.Remember(bar, vm.Studio.Config.Panel.Bar);
        bar.Close();
        SavePlaces();
    }

    private void SavePlaces()
    {
        if (DataContext is not MainViewModel vm) return;
        try { vm.Studio.SaveConfig(); } catch (System.IO.IOException) { /* the window opens where it was before */ }
    }

    // ------------------------------------------------------------------ closing

    private bool _savingRecording, _recordingSaved;

    protected override async void OnClosing(CancelEventArgs e)
    {
        // An MP4 file is complete only when it is closed properly: save the recording first, then close.
        if (DataContext is MainViewModel { Recording.IsRecording: true } vm && !_recordingSaved)
        {
            e.Cancel = true;
            if (_savingRecording) return;
            _savingRecording = true;
            try
            {
                await vm.Recording.StopAsync();
            }
            finally
            {
                _recordingSaved = true;
                _savingRecording = false;
            }
            Close();
            return;
        }
        if (DataContext is MainViewModel main && IsVisible) WindowPlaces.Remember(this, main.Studio.Config.Panel.Window);
        CloseCompact();
        SavePlaces();
        foreach (var window in new Window?[] { _sources, _settings, _guide, _sharePicker, _splitPicker, _lessons, _ready }) window?.Close();
        base.OnClosing(e);
    }
}
