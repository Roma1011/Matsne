using System.Windows;
using System.Windows.Input;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.Views;

/// <summary>Adds a scene to the panel, or changes one. Hidden from every capture, like the control panel.</summary>
public partial class AddSceneWindow : Window
{
    private readonly MainViewModel _main;
    private readonly AddSceneViewModel _vm;

    public AddSceneWindow(MainViewModel main, AddSceneViewModel vm)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        _main = main;
        DataContext = _vm = vm;
        if (vm.IsFixed) (Height, MinHeight) = (250, 230);
        vm.Done += Close;
        vm.Gone += Close;
        vm.ProgramTaken += () => PartsScroller.ScrollToTop();
        Closed += (_, _) =>
        {
            vm.Close();
            _main.SuspendHotkeys(false);
        };
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    /// <summary>The scene that is changed; null while one is added.</summary>
    public SceneDefinition? Edited => _vm.Edited;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // On the first page there is no Cancel button that would take Esc.
        if (e.Key == Key.Escape && _vm.IsChoosingKind)
        {
            Close();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    /// <summary>The first click has chosen the window; the second one adds it, when nothing else is to be chosen.</summary>
    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && !_vm.IsSplit && _vm.ConfirmCommand.CanExecute(null)) _vm.ConfirmCommand.Execute(null);
    }

    private void OnPathLeft(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Not for another program in front, and not for Cancel.
        if (e.NewFocus is not null && e.NewFocus is not System.Windows.Controls.Button { IsCancel: true }) _vm.CheckPath();
    }

    // Global hotkeys swallow their keys, so they are paused while the box for one has the keyboard.
    private void OnHotkeyFocus(object sender, KeyboardFocusChangedEventArgs e) => _main.SuspendHotkeys(true);
    private void OnHotkeyBlur(object sender, KeyboardFocusChangedEventArgs e) => _main.SuspendHotkeys(false);

    private void OnHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (HotkeyGesture.Typed(e) is { } typed) _vm.Hotkey = typed;
    }
}
