using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _main;
    private readonly SettingsViewModel _vm;

    public SettingsWindow(MainViewModel main)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        _main = main;
        _vm = new SettingsViewModel(main);
        DataContext = _vm;
        Closed += (_, _) =>
        {
            _main.SuspendHotkeys(false);
            _vm.Forget();
        };
    }

    /// <summary>Opens a page by its name in the list on the left.</summary>
    public void ShowPage(string name)
    {
        foreach (var page in Pages.Children.OfType<RadioButton>())
            if (page.Content as string == name) page.IsChecked = true;
    }

    private void OnPageChosen(object sender, RoutedEventArgs e) => Scroller?.ScrollToTop();

    private void OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _vm.NewPassword = PasswordInput.Password.Length == 0 ? null : PasswordInput.Password;

    // Global hotkeys swallow their keys, so they are paused while a hotkey box has focus.
    private void OnHotkeyFocus(object sender, KeyboardFocusChangedEventArgs e) => _main.SuspendHotkeys(true);
    private void OnHotkeyBlur(object sender, KeyboardFocusChangedEventArgs e) => _main.SuspendHotkeys(false);

    private void OnHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: HotkeyBindingViewModel binding }) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab) return; // keep keyboard navigation
        e.Handled = true;

        if (key is Key.Back or Key.Delete or Key.Escape)
        {
            binding.Gesture = "";
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed)
            return;

        binding.Gesture = new HotkeyGesture(Keyboard.Modifiers, key).ToString();
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        // Push pending text edits (bindings update on focus loss).
        if (Keyboard.FocusedElement is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        var error = await _vm.SaveAsync();
        if (error is not null)
        {
            ErrorLine.Text = error;
            ShowPage(_vm.ErrorPage);
            return;
        }
        CaptureGuard.Enabled = _main.Studio.Config.HideControlPanelFromCapture;
        CaptureGuard.ApplyToAll();
        PasswordInput.Clear();
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for recordings", InitialDirectory = _vm.CurrentFolder };
        if (dialog.ShowDialog(this) == true) _vm.RecordFolder = dialog.FolderName;
    }
}
