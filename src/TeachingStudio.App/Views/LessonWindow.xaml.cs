using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

/// <summary>Where lessons are prepared. Hidden from every capture, like the control panel: it holds the teacher's notes.</summary>
public partial class LessonWindow : Window
{
    public LessonWindow(LessonEditorViewModel vm)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        DataContext = vm;
        Closing += (_, _) =>
        {
            // The minutes are taken over when their box loses the keyboard, which closing does not do.
            if (Keyboard.FocusedElement is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        };
        Closed += (_, _) => vm.Close();
    }

    private void OnDone(object sender, RoutedEventArgs e) => Close();
}
