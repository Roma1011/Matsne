using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

/// <summary>The list of open windows of Free share. Hidden from every capture, like the control panel.</summary>
public partial class SharePickerWindow : Window
{
    private readonly SharePickerViewModel _vm;

    public SharePickerWindow(SharePickerViewModel vm)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContext = _vm = vm;
        vm.Shared += Close;
        Closed += (_, _) => vm.Close();
        Loaded += (_, _) => List.Focus();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    /// <summary>A double-click on a window (not on the scroll bar or the empty space) shares it at once.</summary>
    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        while (source is not null and not ListBoxItem) source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        if (source is ListBoxItem { DataContext: ShareCandidateViewModel clicked } && ReferenceEquals(clicked, _vm.Selected) && _vm.ShareCommand.CanExecute(null))
            _vm.ShareCommand.Execute(null);
    }
}
