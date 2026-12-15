using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
    private AddSceneWindow? _addScene;
    private LessonWindow? _lessons;
    private ReadyCheckWindow? _ready;
    private GoLiveWindow? _goLive;
    private ArrangeWindow? _arrange;
    private CompactWindow? _compact;
    private IInputElement? _beforeSearch;

    public MainWindow()
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        _ = new CameraDrag(LargePicture, () => DataContext is MainViewModel { Preview: not null } vm ? vm.Corner : null, CameraFrame);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            WindowPlaces.Restore(this, vm.Studio.Config.Panel.Window);
            vm.OpenSourcesRequested += () => ShowSources(vm);
            vm.OpenSettingsRequested += page => ShowSettings(vm, page);
            vm.OpenSetupGuideRequested += () => ShowSetupGuide(vm);
            vm.Share.ChooseRequested += () => ShowSharePicker(vm);
            vm.SplitChooseRequested += () => ShowSplitPicker(vm);
            vm.AddSceneRequested += scene => ShowAddScene(vm, scene);
            vm.ArrangeRequested += (scene, alerts) => ShowArrange(vm, scene, alerts);
            vm.Tiles.CollectionChanged += (_, _) => FitTiles();
            vm.Lesson.EditRequested += () => ShowLessons(vm);
            vm.ReadyCheckRequested += () => ShowReadyCheck(vm);
            vm.Live.OpenRequested += () => ShowGoLive(vm);
            vm.CompactRequested += () => ToggleCompact(vm);
            vm.ShowTabRequested += ShowTab;
            vm.AssistantAsks += question => { if (!IsClosed) new AssistantQuestionWindow(question, _compact ?? (Window)this).Show(); };
        };
        // The small pictures are drawn only while somebody can see them.
        StateChanged += (_, _) => TellVisible();
        IsVisibleChanged += (_, _) => TellVisible();
        SizeChanged += (_, _) => FitTiles();
    }

    private void TellVisible()
    {
        if (DataContext is MainViewModel vm) vm.PanelVisible = IsVisible && WindowState != WindowState.Minimized;
    }

    /// <summary>
    /// In a low window the small pictures of three rows give up height, so that the tabs below them stay usable. More
    /// tiles than that are scrolled.
    /// </summary>
    private void FitTiles()
    {
        var rows = (TileList.Items.Count + 2) / 3;
        Resources["SmallPictureHeight"] = ActualHeight switch { < 780 when rows > 2 => 44.0, < 780 when rows == 2 => 62.0, < 860 when rows > 2 => 62.0, _ => 200.0 };
        TilesArea.MaxHeight = Math.Max(230, ActualHeight * 0.5);
    }

    // ------------------------------------------------------------------ tiles: menu and order

    private Point _tilePressed;
    private PanelTileViewModel? _pressedTile;
    /// <summary>A click with a shaking hand is still a click.</summary>
    private const double DragDistance = 10;

    private static PanelTileViewModel? TileOf(object sender) => (sender as FrameworkElement)?.DataContext as PanelTileViewModel;

    private void OnTileDown(object sender, MouseButtonEventArgs e) => (_pressedTile, _tilePressed) = (TileOf(sender), e.GetPosition(this));

    /// <summary>A tile that is pulled with the mouse takes the place of the one it is held over.</summary>
    private void OnTileMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressedTile is not { } tile || !ReferenceEquals(TileOf(sender), tile)) return;
        if ((e.GetPosition(this) - _tilePressed).Length < DragDistance || DataContext is not MainViewModel vm) return;
        _pressedTile = null;
        e.Handled = true;
        if (DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(PanelTileViewModel), tile), DragDropEffects.Move) == DragDropEffects.Move) vm.KeepOrder();
        else vm.ForgetOrder();
    }

    private void OnTileDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(typeof(PanelTileViewModel)) is not PanelTileViewModel tile || TileOf(sender) is not { } over || DataContext is not MainViewModel vm)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        if (!ReferenceEquals(tile, over)) vm.DragTile(tile.Key, over.Key);
    }

    private void OnTileDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = e.Data.GetDataPresent(typeof(PanelTileViewModel)) ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void OnTileMenuOpening(object sender, ContextMenuEventArgs e) => _pressedTile = null;

    private void OnTileMore(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Parent: Grid { ContextMenu: { } menu } tile }) return;
        menu.PlacementTarget = tile;
        menu.IsOpen = true;
    }

    private void OnBodySizeChanged(object sender, SizeChangedEventArgs e) => ShareWidth();
    private void OnCornerCardShown(object sender, DependencyPropertyChangedEventArgs e) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ShareWidth);

    /// <summary>
    /// The large picture is 16:9: it gets the width that its height can use, and the right column the rest, within what
    /// its tiles and tabs need.
    /// </summary>
    private void ShareWidth()
    {
        var corner = CornerCard.IsVisible ? CornerCard.ActualHeight + CornerCard.Margin.Bottom : 0;
        var height = Body.ActualHeight - StageBar.ActualHeight - StageBar.Margin.Top - StageBar.Margin.Bottom - ToolsCard.ActualHeight - corner;
        var side = Math.Round(Math.Clamp(Body.ActualWidth - 18 - height * 16 / 9, 430, 620));
        if (Math.Abs(side - SideColumn.Width.Value) > 2) SideColumn.Width = new GridLength(side);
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

    // ------------------------------------------------------------------ keys and search

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            switch (e.Key)
            {
                case Key.K when Keyboard.Modifiers == ModifierKeys.Control:
                    if (vm.Search.IsOpen) vm.Search.Close();
                    else vm.Search.Open();
                    e.Handled = true;
                    break;
                case Key.OemComma when Keyboard.Modifiers == ModifierKeys.Control:
                    ShowSettings(vm, null);
                    e.Handled = true;
                    break;
                case Key.Escape when vm.Search.IsOpen:
                    vm.Search.Close();
                    e.Handled = true;
                    break;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    private void OnSearchVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (SearchLayer.IsVisible)
        {
            _beforeSearch = Keyboard.FocusedElement;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => SearchBox.Focus());
        }
        else if (IsActive)
        {
            _beforeSearch?.Focus();
        }
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel { Search: { } search }) return;
        switch (e.Key)
        {
            case Key.Down: search.Move(1); break;
            case Key.Up: search.Move(-1); break;
            case Key.Enter: search.Run(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnSearchPicked(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm && (e.OriginalSource as FrameworkElement)?.DataContext is PaletteItem item) vm.Search.Run(item);
    }

    private void OnSearchScrimClick(object sender, MouseButtonEventArgs e) => (DataContext as MainViewModel)?.Search.Close();
    private void OnSearchPanelClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void ShowTab(string name)
    {
        var tab = name switch { "Lesson" => LessonTab, "On screen" => CardsTab, "Sources" => SourcesTab, _ => ActivityTab };
        tab.IsChecked = true;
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
    private void ShowGoLive(MainViewModel vm) => _goLive = Open(_goLive, () => new GoLiveWindow(vm.Live));
    private void ShowReadyCheck(MainViewModel vm) => _ready = Open(_ready, () => new ReadyCheckWindow(new ReadyCheckViewModel(vm)));

    private void ShowSharePicker(MainViewModel vm)
    {
        if (!IsClosed) _sharePicker = Open(_sharePicker, () => new SharePickerWindow(new SharePickerViewModel(vm)));
    }

    /// <param name="vm">The panel.</param>
    /// <param name="scene">The scene to change; null to add one.</param>
    private void ShowAddScene(MainViewModel vm, Core.Studio.SceneDefinition? scene)
    {
        if (IsClosed) return;
        if (_addScene is { IsLoaded: true } open && open.Edited != scene) open.Close();
        _addScene = Open(_addScene, () => new AddSceneWindow(vm, new AddSceneViewModel(vm, scene)));
    }

    private void ShowArrange(MainViewModel vm, Core.Studio.SceneDefinition scene, bool alerts)
    {
        if (IsClosed) return;
        if (_arrange is { IsLoaded: true } open && (open.SceneKey != scene.Key || alerts)) open.Close();
        _arrange = Open(_arrange, () => new ArrangeWindow(new ArrangeViewModel(vm, scene, alerts)));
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
        // Closed some other way (its taskbar button, Alt+F4): without the panel nothing of ShowBright would be left to click.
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

    private bool _finishing, _finished;

    protected override async void OnClosing(CancelEventArgs e)
    {
        // An MP4 file is complete only when it is closed properly, and a service is told that the stream is over: first
        // that, then close.
        if (DataContext is MainViewModel vm && (vm.Recording.IsRecording || vm.Live.IsRunning) && !_finished)
        {
            e.Cancel = true;
            if (_finishing || !vm.MayEndLive("Closing ShowBright ends your live stream.")) return;
            _finishing = true;
            try
            {
                await vm.Live.StopAsync();
                await vm.Recording.StopAsync();
            }
            finally
            {
                _finished = true;
                _finishing = false;
            }
            Close();
            return;
        }
        if (DataContext is MainViewModel main && IsVisible) WindowPlaces.Remember(this, main.Studio.Config.Panel.Window);
        (DataContext as MainViewModel)?.AssistantQuestion?.Withdraw();
        CloseCompact();
        SavePlaces();
        foreach (var window in new Window?[] { _sources, _settings, _guide, _sharePicker, _splitPicker, _addScene, _lessons, _ready, _goLive }) window?.Close();
        base.OnClosing(e);
    }
}
