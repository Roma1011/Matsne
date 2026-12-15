using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

/// <summary>Arranges a scene with the mouse. Hidden from every capture, like the control panel.</summary>
public partial class ArrangeWindow : Window
{
    private readonly ArrangeViewModel _vm;

    public ArrangeWindow(ArrangeViewModel vm)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContext = _vm = vm;
        StageHost.Child = vm.Stage.Stage;
        vm.Stage.Start();
        vm.Gone += Close;
        vm.TextAdded += () => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            TextField.Focus();
            TextField.SelectAll();
        });
        // Windows change their size and open later: the frames follow their pictures.
        var look = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        look.Tick += (_, _) => Surface.InvalidateVisual();
        Loaded += (_, _) =>
        {
            look.Start();
            Surface.Focus();
        };
        Closed += (_, _) =>
        {
            look.Stop();
            StageHost.Child = null;
            vm.Close();
        };
    }

    public string SceneKey => _vm.SceneKey;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.OriginalSource is not TextBoxBase)
        {
            if (e.Key is Key.Delete or Key.Back && _vm.RemoveCommand.CanExecute(null))
            {
                _vm.RemoveCommand.Execute(null);
                e.Handled = true;
            }
        }
        // In the text field Ctrl+Z is the field's own while there is something to take back in it.
        base.OnPreviewKeyDown(e);
    }

    private void OnDone(object sender, RoutedEventArgs e) => Close();

    private void OnAddWindow(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = WindowButton, Placement = PlacementMode.Bottom, MaxHeight = 420 };
        foreach (var window in _vm.OpenWindows())
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = window.Title }, InputGestureText = window.Program, Command = window.Command });
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No other window is open", IsEnabled = false });
        menu.IsOpen = true;
    }
}
