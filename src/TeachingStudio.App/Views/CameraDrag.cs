using System.Windows;
using System.Windows.Input;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Obs;

namespace TeachingStudio.App.Views;

/// <summary>
/// Takes the camera with the mouse and puts it down somewhere else, or pulls one of its edges to make it larger or
/// smaller, on a surface that shows the viewers' picture: the large picture of the panel, and the audience view itself.
/// </summary>
public sealed class CameraDrag
{
    /// <summary>How near the mouse must be to an edge to pull it, outside and inside the camera, and along it for a corner.</summary>
    private const double Outside = 6, Within = 8, AtCorner = 16;

    /// <summary>What the mouse holds: an edge (one of the two is 0), a corner, or the whole camera (both are 0).</summary>
    private readonly record struct Grip(int X, int Y)
    {
        public bool IsWhole => X == 0 && Y == 0;
        public Cursor Cursor => IsWhole ? Cursors.SizeAll : Y == 0 ? Cursors.SizeWE : X == 0 ? Cursors.SizeNS : X == Y ? Cursors.SizeNWSE : Cursors.SizeNESW;
    }

    private readonly FrameworkElement _surface;
    private readonly Func<CameraCornerViewModel?> _corner;
    private readonly FrameworkElement? _frame;
    private Point _from;
    private Grip _grip;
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

    /// <summary>Shows what the mouse can do here: take the camera, or pull its edge.</summary>
    public bool Hover(Point mouse)
    {
        var box = _corner()?.Shown;
        var grip = box is null ? null : GripAt(box, mouse);
        _grip = grip ?? default;
        Mark(grip is null ? null : box);
        return grip is not null;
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
        // A click, or a hand that shakes a little, leaves the camera as it is.
        if (!_moved && Math.Abs(mouse.X - _from.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(mouse.Y - _from.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _moved = true;
        var (x, y) = ((mouse.X - _from.X) / Scale, (mouse.Y - _from.Y) / Scale);
        _at = _grip.IsWhole ? corner.Inside(taken with { X = taken.X + x, Y = taken.Y + y }) : corner.Stretched(taken, _grip.X, _grip.Y, x, y);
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

    /// <summary>What the mouse would hold here; null beside the camera.</summary>
    private Grip? GripAt(Box box, Point mouse)
    {
        var place = OnSurface(box);
        var near = Rect.Inflate(place, Outside, Outside);
        if (!near.Contains(mouse)) return null;
        // On a small camera the edges leave room in the middle to take it.
        var within = Math.Min(Within, Math.Min(place.Width, place.Height) / 4);
        if (_corner()?.IsRound == true)
        {
            var from = mouse - new Point(place.X + place.Width / 2, place.Y + place.Height / 2);
            var beyond = from.Length - place.Width / 2;
            if (beyond >= -within && beyond <= Outside)
            {
                // The rim has no edges and corners: which of the eight directions the mouse is in decides.
                var eighth = Math.Atan2(from.Y, from.X) / (Math.PI / 4);
                var angle = Math.Round(eighth) * Math.PI / 4;
                return new Grip((int)Math.Round(Math.Cos(angle)), (int)Math.Round(Math.Sin(angle)));
            }
        }
        var x = Side(mouse.X, place.Left, place.Right, within);
        var y = Side(mouse.Y, place.Top, place.Bottom, within);
        if (x != 0 && y == 0) y = Side(mouse.Y, place.Top, place.Bottom, Math.Min(AtCorner, place.Height / 4));
        else if (y != 0 && x == 0) x = Side(mouse.X, place.Left, place.Right, Math.Min(AtCorner, place.Width / 4));
        return new Grip(x, y);
    }

    private static int Side(double at, double low, double high, double within) => at <= low + within ? -1 : at >= high - within ? 1 : 0;

    private Size Canvas => _corner()?.CanvasSize ?? new Size(1920, 1080);
    private double Scale => Math.Max(0.001, Math.Min(_surface.ActualWidth / Canvas.Width, _surface.ActualHeight / Canvas.Height));

    /// <summary>Where a box of the picture is on the surface. Beside the picture can be bars.</summary>
    private Rect OnSurface(Box box) => new(
        (_surface.ActualWidth - Canvas.Width * Scale) / 2 + box.X * Scale,
        (_surface.ActualHeight - Canvas.Height * Scale) / 2 + box.Y * Scale, box.W * Scale, box.H * Scale);

    private void Mark(Box? box)
    {
        _surface.Cursor = box is null ? null : _grip.Cursor;
        if (_frame is null) return;
        _frame.Visibility = box is null ? Visibility.Collapsed : Visibility.Visible;
        if (box is null) return;
        var place = OnSurface(box);
        _frame.Margin = new Thickness(place.X, place.Y, 0, 0);
        (_frame.Width, _frame.Height) = (place.Width, place.Height);
    }
}
