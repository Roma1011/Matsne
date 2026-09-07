using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

/// <summary>The choice of Split Screen's two halves. Hidden from every capture, like the control panel.</summary>
public partial class SplitPickerWindow : Window
{
    private readonly SplitPickerViewModel _vm;

    public SplitPickerWindow(SplitPickerViewModel vm)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContext = _vm = vm;
        vm.Shown += Close;
        Closed += (_, _) => vm.Close();
        Loaded += (_, _) => LeftList.Focus();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    /// <summary>A double-click on a row (not on the scroll bar or a heading) shows Split Screen at once, when both halves are chosen.</summary>
    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        while (source is not null and not ListBoxItem) source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        if (source is ListBoxItem && _vm.ShowCommand.CanExecute(null)) _vm.ShowCommand.Execute(null);
    }
}
