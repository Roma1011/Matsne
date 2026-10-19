using System.Windows;
using System.Windows.Input;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Obs;

namespace TeachingStudio.App.Views;

/// <summary>
/// Takes the camera with the mouse and puts it down somewhere else, on a surface that shows the viewers' picture: the
/// large picture of the panel, and the audience view itself.
/// </summary>
public sealed class CameraDrag
{
    private readonly FrameworkElement _surface;
    private readonly Func<CameraCornerViewModel?> _corner;
    private readonly FrameworkElement? _frame;
    private Point _from;
    private Box? _taken;
    private Box _at = new(0, 0, 0, 0);
    private bool _moved;

    /// <param name="surface">Shows the whole picture, as large as it fits, in the middle.</param>
    /// <param name="corner">The camera of the picture; null while there is no picture to take it from.</param>
    /// <param name="frame">Drawn around the camera while the mouse is on it. Only where viewers do not see it.</param>
    public CameraDrag(FrameworkElement surface, Func<CameraCornerViewModel?> corner, FrameworkElement? frame = null)
    {
        _surface = surface;
        _corner = corner;
        _frame = frame;
        surface.MouseLeftButtonDown += (_, e) =>
        {
            if (!Take(e.GetPosition(surface))) return;
            e.Handled = true;
            surface.CaptureMouse();
        };
        surface.MouseMove += (_, e) =>
        {
            if (_taken is null) Hover(e.GetPosition(surface));
            else MoveTo(e.GetPosition(surface));
        };
        surface.MouseLeftButtonUp += (_, _) => surface.ReleaseMouseCapture();
        // Also when Windows takes the mouse away (Alt+Tab, a dialog): the camera stays where it is by then.
        surface.LostMouseCapture += async (_, e) => { if (ReferenceEquals(e.OriginalSource, surface)) await PutDownAsync(); };
        surface.MouseLeave += (_, _) => { if (_taken is null) Mark(null); };
    }

    /// <summary>The camera is in the hand now.</summary>
    public bool IsDragging => _taken is not null && _moved;

    /// <summary>Shows that the camera can be taken when the mouse is on it.</summary>
    public bool Hover(Point mouse)
    {
        var box = _corner()?.Shown;
        var over = box is not null && Contains(box, OnCanvas(mouse));
        Mark(over ? box : null);
        return over;
    }

    public bool Take(Point mouse)
    {
        if (!Hover(mouse)) return false;
        _taken = _at = _corner()!.Shown!;
        _from = mouse;
        _moved = false;
        return true;
    }

    public void MoveTo(Point mouse)
    {
        if (_taken is not { } taken || _corner() is not { } corner) return;
        // A click, or a hand that shakes a little, leaves the camera where it is.
        if (!_moved && Math.Abs(mouse.X - _from.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(mouse.Y - _from.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _moved = true;
        var scale = Scale;
        _at = corner.Inside(taken with { X = taken.X + (mouse.X - _from.X) / scale, Y = taken.Y + (mouse.Y - _from.Y) / scale });
        corner.Drag(taken, _at);
        Mark(_at);
    }

    public async Task PutDownAsync()
    {
        if (_taken is null) return;
        var moved = _moved;
        (_taken, _moved) = (null, false);
        if (moved && _corner() is { } corner) await corner.DropAsync(_at);
        if (!_surface.IsMouseOver) Mark(null);
    }

    private static bool Contains(Box box, Point p) => p.X >= box.X && p.Y >= box.Y && p.X <= box.X + box.W && p.Y <= box.Y + box.H;

    private Size Canvas => _corner()?.CanvasSize ?? new Size(1920, 1080);
    private double Scale => Math.Max(0.001, Math.Min(_surface.ActualWidth / Canvas.Width, _surface.ActualHeight / Canvas.Height));

    /// <summary>Where the picture begins on the surface: beside it can be bars.</summary>
    private Point Origin => new((_surface.ActualWidth - Canvas.Width * Scale) / 2, (_surface.ActualHeight - Canvas.Height * Scale) / 2);

    private Point OnCanvas(Point p) => new((p.X - Origin.X) / Scale, (p.Y - Origin.Y) / Scale);

    private void Mark(Box? box)
    {
        _surface.Cursor = box is null ? null : Cursors.SizeAll;
        if (_frame is null) return;
        _frame.Visibility = box is null ? Visibility.Collapsed : Visibility.Visible;
        if (box is null) return;
        _frame.Margin = new Thickness(Origin.X + box.X * Scale, Origin.Y + box.Y * Scale, 0, 0);
        (_frame.Width, _frame.Height) = (box.W * Scale, box.H * Scale);
    }
}
