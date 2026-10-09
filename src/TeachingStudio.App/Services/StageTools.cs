using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TeachingStudio.App.Services;

/// <summary>What students see instead of the live scene.</summary>
public enum StageCover { None, Whiteboard, Break }

/// <summary>
/// Which part of the canvas the students see while zoomed. It glides towards the mouse, but stands still while the
/// mouse stays in the middle of the enlarged part, so the picture does not move with every small mouse movement.
/// </summary>
internal sealed class ZoomCamera
{
    /// <summary>Half of the middle part (as a share of what is seen) in which the mouse moves nothing.</summary>
    private const double StillZone = 0.30;
    /// <summary>Seconds in which about two thirds of the way are covered.</summary>
    private const double Glide = 0.11;

    private Point _center;
    private Point _aim;
    private double _now = 1;

    /// <summary>Wanted enlargement; 1 is off.</summary>
    public double Target { get; private set; } = 1;
    public double Scale => _now;
    /// <summary>Canvas point at the top left of the students' picture.</summary>
    public Point Origin { get; private set; }

    /// <summary>Zooms in on a canvas point, changes the enlargement, or (1) zooms out again.</summary>
    public void ZoomTo(double scale, Point? mouse, Size canvas)
    {
        if (Target <= 1 && scale > 1)
        {
            if (_now <= 1) _center = new Point(canvas.Width / 2, canvas.Height / 2);
            _aim = mouse ?? new Point(canvas.Width / 2, canvas.Height / 2);
        }
        Target = Math.Max(1, scale);
    }

    /// <summary>Moves on by <paramref name="seconds"/>; true when the picture changed.</summary>
    public bool Step(Point? mouse, Size canvas, double seconds)
    {
        if (Target <= 1 && _now <= 1) return false;
        if (mouse is { } at && Target > 1)
        {
            // The mouse left the middle: follow it just far enough.
            double w = canvas.Width / Target * StillZone, h = canvas.Height / Target * StillZone;
            _aim = new Point(Math.Clamp(_aim.X, at.X - w, at.X + w), Math.Clamp(_aim.Y, at.Y - h, at.Y + h));
        }
        _aim = Inside(_aim, Target, canvas);
        var part = 1 - Math.Exp(-Math.Clamp(seconds, 0, 0.25) / Glide);
        var (scaleBefore, originBefore) = (_now, Origin);
        _now = Math.Abs(Target - _now) < 0.004 ? Target : _now + (Target - _now) * part;
        _center = (_aim - _center).Length < 0.6 ? _aim : _center + (_aim - _center) * part;
        var shown = Inside(_center, _now, canvas);
        Origin = _now <= 1 ? new Point() : new Point(shown.X - canvas.Width / _now / 2, shown.Y - canvas.Height / _now / 2);
        return _now != scaleBefore || Origin != originBefore;
    }

    public void Reset()
    {
        Target = 1;
        _now = 1;
        Origin = new Point();
    }

    private static Point Inside(Point center, double scale, Size canvas)
    {
        double w = canvas.Width / scale / 2, h = canvas.Height / scale / 2;
        return new Point(Math.Clamp(center.X, w, canvas.Width - w), Math.Clamp(center.Y, h, canvas.Height - h));
    }
}

/// <summary>The circle around the mouse, a ring for every click, and the spotlight, in the students' picture only.</summary>
internal sealed class PointerLayer
{
    private const double HaloRadius = 38, RingFrom = 34, RingTo = 78;
    private const double SpotWidth = 430, SpotHeight = 200;
    private static readonly TimeSpan RingTime = TimeSpan.FromMilliseconds(380);

    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Rectangle _dark = new() { Visibility = Visibility.Collapsed };
    private readonly RadialGradientBrush _spot;
    private readonly Ellipse _halo;
    private readonly List<(Ellipse Ring, DateTime Start)> _rings = [];

    public PointerLayer()
    {
        _spot = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, RadiusX = SpotWidth, RadiusY = SpotHeight,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.80),
                new GradientStop(Color.FromArgb(0xB0, 0, 0, 0), 1.0),
            },
        };
        _dark.Fill = _spot;
        _halo = new Ellipse
        {
            Width = HaloRadius * 2, Height = HaloRadius * 2, Visibility = Visibility.Collapsed,
            Fill = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xD6, 0x0A)),
            Stroke = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xD6, 0x0A)), StrokeThickness = 2.5,
        };
        _canvas.Children.Add(_dark);
        _canvas.Children.Add(_halo);
    }

    public UIElement Element => _canvas;

    public void Size(double width, double height)
    {
        _canvas.Width = _dark.Width = width;
        _canvas.Height = _dark.Height = height;
        _spot.Center = _spot.GradientOrigin = new Point(width / 2, height / 2);
    }

    /// <param name="at">The mouse in the students' picture; null while it is not over something they see.</param>
    public void Update(Point? at, bool halo, bool spotlight, DateTime now)
    {
        _dark.Visibility = spotlight ? Visibility.Visible : Visibility.Collapsed;
        // The light stays where it was while the mouse is elsewhere (on the control panel, for example).
        if (spotlight && at is { } p && _spot.Center != p) _spot.Center = _spot.GradientOrigin = p;
        _halo.Visibility = halo && at is not null ? Visibility.Visible : Visibility.Collapsed;
        if (halo && at is { } h) Place(_halo, h, HaloRadius);

        for (var i = _rings.Count - 1; i >= 0; i--)
        {
            var (ring, start) = _rings[i];
            var done = (now - start) / RingTime;
            if (done >= 1 || !halo)
            {
                _canvas.Children.Remove(ring);
                _rings.RemoveAt(i);
                continue;
            }
            var center = (Point)ring.Tag;
            var radius = RingFrom + (RingTo - RingFrom) * (1 - Math.Pow(1 - done, 2));
            ring.Width = ring.Height = radius * 2;
            ring.Opacity = 1 - done * done;
            Place(ring, center, radius);
        }
    }

    public void Click(Point at, bool right, DateTime now)
    {
        var ring = new Ellipse
        {
            StrokeThickness = 5, Tag = at, Width = RingFrom * 2, Height = RingFrom * 2,
            Stroke = new SolidColorBrush(right ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0xFF, 0x95, 0x00)),
        };
        Place(ring, at, RingFrom);
        _canvas.Children.Add(ring);
        _rings.Add((ring, now));
    }

    private static void Place(FrameworkElement element, Point center, double radius)
    {
        Canvas.SetLeft(element, center.X - radius);
        Canvas.SetTop(element, center.Y - radius);
    }
}

/// <summary>The key combinations just pressed, as key caps at the bottom of the students' picture.</summary>
internal sealed class KeysLayer
{
    private static readonly TimeSpan Shown = TimeSpan.FromSeconds(1.8), FadeOut = TimeSpan.FromSeconds(0.35);
    private const int MaxShown = 3;
    private const double Bottom = 54;

    private readonly Grid _host = new() { IsHitTestVisible = false };
    private readonly StackPanel _row = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, Bottom),
    };
    private readonly List<Entry> _entries = [];

    private sealed class Entry
    {
        public required string Text { get; init; }
        public required Border Element { get; init; }
        public required TextBlock Counter { get; init; }
        public int Count { get; set; } = 1;
        public DateTime Last { get; set; }
    }

    public KeysLayer() => _host.Children.Add(_row);

    public UIElement Element => _host;

    /// <summary>The combinations on show, for tests.</summary>
    public IEnumerable<string> Texts => _entries.Select(e => e.Count == 1 ? e.Text : $"{e.Text} ×{e.Count}");

    public void Size(double width, double height)
    {
        _host.Width = width;
        _host.Height = height;
    }

    /// <summary>Raises the keys above whatever lies at the bottom of the picture.</summary>
    public void Lift(double by)
    {
        if (_row.Margin.Bottom != Bottom + by) _row.Margin = new Thickness(0, 0, 0, Bottom + by);
    }

    public void Show(IReadOnlyList<string> keys, DateTime now)
    {
        var text = string.Join("+", keys);
        if (_entries.LastOrDefault() is { } last && last.Text == text)
        {
            last.Count++;
            last.Last = now;
            last.Element.Opacity = 1;
            last.Counter.Text = "×" + last.Count;
            last.Counter.Visibility = Visibility.Visible;
            return;
        }
        var caps = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < keys.Count; i++)
        {
            if (i > 0) caps.Children.Add(Label("+", 26, Color.FromRgb(0x9A, 0x97, 0xAE), new Thickness(9, 0, 9, 3)));
            caps.Children.Add(new Border
            {
                MinWidth = 54, Padding = new Thickness(15, 5, 15, 8), CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromRgb(0x31, 0x2E, 0x47)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x56, 0x78)), BorderThickness = new Thickness(1, 1, 1, 4),
                Child = Label(keys[i], 30, Colors.White, default),
            });
        }
        var counter = Label("", 28, Color.FromRgb(0xFF, 0xD6, 0x0A), new Thickness(14, 0, 2, 3));
        counter.Visibility = Visibility.Collapsed;
        caps.Children.Add(counter);
        var pill = new Border
        {
            Margin = new Thickness(8, 0, 8, 0), Padding = new Thickness(16, 13, 16, 13), CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromArgb(0xEB, 0x14, 0x13, 0x1D)), Child = caps,
        };
        _entries.Add(new Entry { Text = text, Element = pill, Counter = counter, Last = now });
        _row.Children.Add(pill);
        while (_entries.Count > MaxShown) Remove(_entries[0]);
    }

    public void Update(DateTime now)
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var over = now - _entries[i].Last - Shown;
            if (over >= FadeOut) Remove(_entries[i]);
            else if (over > TimeSpan.Zero) _entries[i].Element.Opacity = 1 - over / FadeOut;
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _row.Children.Clear();
    }

    private void Remove(Entry entry)
    {
        _entries.Remove(entry);
        _row.Children.Remove(entry.Element);
    }

    private static TextBlock Label(string text, double size, Color color, Thickness margin) => new()
    {
        Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(color), Margin = margin,
        FontFamily = new FontFamily("Segoe UI"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
}

/// <summary>The break screen: it covers the whole picture, camera included, and counts down.</summary>
internal sealed class BreakLayer
{
    private readonly Grid _host = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private readonly TextBlock _title = Line(78, FontWeights.SemiBold, Colors.White);
    private readonly TextBlock _time = Line(250, FontWeights.Bold, Colors.White);
    private readonly TextBlock _note = Line(46, FontWeights.Normal, Color.FromRgb(0xC9, 0xC2, 0xE4));

    public BreakLayer()
    {
        _host.Background = new LinearGradientBrush(Color.FromRgb(0x0D, 0x0C, 0x14), Color.FromRgb(0x33, 0x1C, 0x72), 55);
        // Digits of one width: the countdown does not jump from side to side.
        Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        _time.Margin = new Thickness(0, 0, 0, 8);
        _host.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _time, _note } });
    }

    public UIElement Element => _host;

    public bool IsShown
    {
        get => _host.Visibility == Visibility.Visible;
        set => _host.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Size(double width, double height)
    {
        _host.Width = width;
        _host.Height = height;
    }

    public void Show(string title, string time, string note)
    {
        if (_title.Text != title) _title.Text = title;
        if (_time.Text != time) _time.Text = time;
        if (_note.Text != note) _note.Text = note;
    }

    private static TextBlock Line(double size, FontWeight weight, Color color) => new()
    {
        FontSize = size, FontWeight = weight, Foreground = new SolidColorBrush(color), FontFamily = new FontFamily("Segoe UI"),
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center,
    };
}
