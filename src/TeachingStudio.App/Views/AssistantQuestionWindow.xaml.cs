using System.Windows;
using System.Windows.Input;
using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;

namespace TeachingStudio.App.Views;

/// <summary>
/// Asks the user whether an AI assistant may do something. It comes up by itself, perhaps in the middle of a slide show:
/// it never takes the keyboard, so nothing that is being typed answers it, and like the panel it is hidden from every capture.
/// </summary>
public partial class AssistantQuestionWindow : Window
{
    /// <param name="question">What is asked.</param>
    /// <param name="beside">The panel or the compact bar: the question appears over the one, or under the other.</param>
    public AssistantQuestionWindow(AssistantQuestionViewModel question, Window? beside)
    {
        InitializeComponent();
        CaptureGuard.Attach(this);
        SourceInitialized += (_, _) => CompactWindow.LeaveKeyboard(this);
        DataContext = question;
        question.Closed += Close;
        // Closed in some other way (Alt+F4): that is no agreement.
        Closed += (_, _) => question.Answer(false);
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            var (left, top) = beside is null || !beside.IsVisible || beside.WindowState == WindowState.Minimized
                ? (area.Left + (area.Width - ActualWidth) / 2, area.Top + 60)
                : beside is CompactWindow
                    ? (beside.Left + (beside.ActualWidth - ActualWidth) / 2, beside.Top + beside.ActualHeight + ActualHeight + 12 > area.Bottom ? beside.Top - ActualHeight - 12 : beside.Top + beside.ActualHeight + 12)
                    : MiddleOf(beside);
            (Left, Top) = (left, top);
        };
    }

    /// <summary>A maximized window does not know its place, but its picture does.</summary>
    private (double Left, double Top) MiddleOf(Window window)
    {
        var corner = window.PointToScreen(new Point(0, 0));
        if (PresentationSource.FromVisual(window)?.CompositionTarget is { } target) corner = target.TransformFromDevice.Transform(corner);
        return (corner.X + (window.ActualWidth - ActualWidth) / 2, corner.Y + Math.Max(40, (window.ActualHeight - ActualHeight) / 3));
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
