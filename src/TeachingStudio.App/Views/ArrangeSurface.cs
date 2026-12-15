using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Obs;

namespace TeachingStudio.App.Views;

/// <summary>
/// Lies over the picture of a scene and draws a frame around what can be moved there. The mouse takes something in the
/// middle to move it, and at an edge or a corner to change its size; the arrow keys move it a little.
/// </summary>
public sealed class ArrangeSurface : FrameworkElement
{
    /// <summary>How near the mouse must be to an edge to pull it.</summary>
    private const double AtEdge = 8;
    /// <summary>Things hold at each other from this distance.</summary>
    private const double Near = 8;

    /// <summary>What the mouse holds: an edge (one of the two is 0), a corner, or all of it (both are 0).</summary>
    private readonly record struct Grip(int X, int Y)
    {
        public bool IsWhole => X == 0 && Y == 0;
        public Cursor Cursor => IsWhole ? Cursors.SizeAll : Y == 0 ? Cursors.SizeWE : X == 0 ? Cursors.SizeNS : X == Y ? Cursors.SizeNWSE : Cursors.SizeNESW;
    }

    private ArrangeViewModel? _vm;
    private ArrangePart? _over, _held;
    private Grip _grip;
    private Point _from;
    private Box _taken = new(0, 0, 0, 0), _at = new(0, 0, 0, 0);
    private bool _moved;
    private double? _lineX, _lineY;

    public ArrangeSurface()
    {
        Focusable = true;
        FocusVisualStyle = null;
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.Changed -= InvalidateVisual;
            _vm = DataContext as ArrangeViewModel;
            if (_vm is not null) _vm.Changed += InvalidateVisual;
        };
        SizeChanged += (_, _) => InvalidateVisual();
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Room around the picture, so that the corners of something at its edge can be taken.</summary>
    public Thickness Room { get; set; } = new(14);

    private double Scale => _vm is null ? 1 : Math.Max(0.001, Math.Min((ActualWidth - Room.Left - Room.Right) / _vm.Width, (ActualHeight - Room.Top - Room.Bottom) / _vm.Height));

    /// <summary>Where a box of the picture is on the surface.</summary>
    internal Rect OnSurface(Box box)
    {
        var (w, h) = (_vm!.Width * Scale, _vm.Height * Scale);
        return new Rect(Room.Left + (ActualWidth - Room.Left - Room.Right - w) / 2 + box.X * Scale,
            Room.Top + (ActualHeight - Room.Top - Room.Bottom - h) / 2 + box.Y * Scale, box.W * Scale, box.H * Scale);
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (Take(e.GetPosition(this))) CaptureMouse();
        e.Handled = true;
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_held is null) Hover(e.GetPosition(this));
        else MoveTo(e.GetPosition(this), hold: (Keyboard.Modifiers & ModifierKeys.Alt) == 0);
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        base.OnMouseLeftButtonUp(e);
    }

    protected override async void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        await PutDownAsync();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_held is null && _over is not null)
        {
            _over = null;
            InvalidateVisual();
        }
        base.OnMouseLeave(e);
    }

    /// <summary>Marks what a click here would take.</summary>
    internal void Hover(Point mouse)
    {
        var (part, grip) = At(mouse);
        Cursor = part is null ? null : grip.Cursor;
        if (_over == part) return;
        _over = part;
        InvalidateVisual();
    }

    internal bool Take(Point mouse)
    {
        if (_vm is null) return false;
        var (part, grip) = At(mouse);
        _vm.Selected = part;
        if (part is null) return false;
        (_held, _grip, _from, _moved) = (part, grip, mouse, false);
        _taken = _at = _vm.BoxOf(part);
        return true;
    }

    /// <param name="mouse">Where the mouse is.</param>
    /// <param name="hold">Things hold at the edges and the middle of others; not while Alt is pressed.</param>
    internal void MoveTo(Point mouse, bool hold = true)
    {
        if (_vm is null || _held is not { } part) return;
        if (!_moved)
        {
            // A click, or a hand that shakes a little, leaves everything as it is.
            if (Math.Abs(mouse.X - _from.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(mouse.Y - _from.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _moved = true;
            _vm.Remember();
        }
        var (x, y) = ((mouse.X - _from.X) / Scale, (mouse.Y - _from.Y) / Scale);
        (_lineX, _lineY) = (null, null);
        if (_grip.IsWhole)
        {
            _at = _vm.Inside(_taken with { X = _taken.X + x, Y = _taken.Y + y });
            if (hold)
            {
                (_at, _lineX, _lineY) = ArrangeViewModel.Snap(_at, _vm.Others(part), Near / Scale, _vm.Width, _vm.Height);
                _at = _vm.Inside(_at);
            }
        }
        else _at = _vm.Stretched(_taken, _grip.X, _grip.Y, x, y, part.IsCamera);
        _vm.Hold(part, _at);
        InvalidateVisual();
    }

    internal async Task PutDownAsync()
    {
        if (_vm is null || _held is not { } part) return;
        var moved = _moved;
        (_held, _moved, _lineX, _lineY) = (null, false, null, null);
        if (moved) await _vm.PutDownAsync(part, _at);
        InvalidateVisual();
    }

    /// <summary>The chosen one can be taken by its edges even when something else lies over them; otherwise the front one is taken.</summary>
    private (ArrangePart? Part, Grip Grip) At(Point mouse)
    {
        if (_vm is null) return default;
        if (_vm.Selected is { } chosen && GripAt(chosen, mouse) is { IsWhole: false } edge) return (chosen, edge);
        foreach (var part in _vm.Parts)
            if (OnSurface(_vm.BoxOf(part)).Contains(mouse)) return (part, GripAt(part, mouse) ?? default);
        return default;
    }

    private Grip? GripAt(ArrangePart part, Point mouse)
    {
        var place = OnSurface(_vm!.BoxOf(part));
        if (!Rect.Inflate(place, AtEdge, AtEdge).Contains(mouse)) return null;
        // On something small the edges leave room in the middle to take it.
        var (alongX, alongY) = (Math.Min(AtEdge, place.Width / 4), Math.Min(AtEdge, place.Height / 4));
        return new Grip(Side(mouse.X, place.Left, place.Right, alongX), Side(mouse.Y, place.Top, place.Bottom, alongY));

        static int Side(double at, double low, double high, double within) => at <= low + within ? -1 : at >= high - within ? 1 : 0;
    }

    // ------------------------------------------------------------------ keyboard

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 20 : 2;
        var (x, y) = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => (0, 0) };
        if ((x, y) != (0, 0) && _vm?.Selected is not null)
        {
            _vm.Nudge(x, y, first: !e.IsRepeat);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    // ------------------------------------------------------------------ frames

    protected override void OnRender(DrawingContext draw)
    {
        // Something to hit with the mouse, everywhere.
        draw.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_vm is null || ActualWidth < 40 || ActualHeight < 40) return;
        var accent = (Brush)FindResource("AccentBrush");
        var chosen = _vm.Selected;
        if (_over is not null && _over != chosen && _held is null)
        {
            var place = OnSurface(_vm.BoxOf(_over));
            Frame(place, new Pen(Brushes.White, 1.5) { DashStyle = new DashStyle([4, 3], 0) }, new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 3.5));
        }
        if (chosen is not null)
        {
            var place = OnSurface(_held == chosen && _moved ? _at : _vm.BoxOf(chosen));
            Frame(place, new Pen(accent, 2), new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)), 4));
            foreach (var x in new[] { place.Left, place.Left + place.Width / 2, place.Right })
                foreach (var y in new[] { place.Top, place.Top + place.Height / 2, place.Bottom })
                {
                    var (middleX, middleY) = (x > place.Left && x < place.Right, y > place.Top && y < place.Bottom);
                    if ((middleX && middleY) || (middleX && place.Width < 60) || (middleY && place.Height < 60)) continue;
                    draw.DrawRoundedRectangle(Brushes.White, new Pen(accent, 1.5), new Rect(x - 4.5, y - 4.5, 9, 9), 2, 2);
                }
        }
        var line = new Pen((Brush)FindResource("WarnBrush"), 1);
        var picture = OnSurface(new Box(0, 0, _vm.Width, _vm.Height));
        if (_lineX is { } atX) draw.DrawLine(line, new Point(picture.X + atX * Scale, picture.Top), new Point(picture.X + atX * Scale, picture.Bottom));
        if (_lineY is { } atY) draw.DrawLine(line, new Point(picture.Left, picture.Y + atY * Scale), new Point(picture.Right, picture.Y + atY * Scale));

        // Two colours, so that the frame is seen on a white slide and on a dark editor alike.
        void Frame(Rect place, Pen pen, Pen under)
        {
            draw.DrawRectangle(null, under, place);
            draw.DrawRectangle(null, pen, place);
        }
    }
}
