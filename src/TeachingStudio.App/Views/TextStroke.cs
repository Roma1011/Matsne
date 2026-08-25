using System.Globalization;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace TeachingStudio.App.Views;

/// <summary>
/// Text on the drawing layer. It is a stroke like any other, so undo, redo, clear, hide and the eraser work on it.
/// Its points run through the text from line to line (that is what the eraser touches); only the text itself is drawn.
/// </summary>
public sealed class TextStroke : Stroke
{
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private readonly double _pixelsPerDip;

    private TextStroke(StylusPointCollection points, DrawingAttributes attributes, string text, double fontSize, double pixelsPerDip)
        : base(points, attributes)
    {
        Text = text;
        FontSize = fontSize;
        _pixelsPerDip = pixelsPerDip;
    }

    public string Text { get; }
    public double FontSize { get; private set; }
    /// <summary>Top left of the text. Moving the stroke moves it along.</summary>
    public Point At => StylusPoints[0].ToPoint();

    /// <summary>Text size that goes with a pen width.</summary>
    public static double SizeFor(double penWidth) => penWidth switch { <= 3 => 24, <= 5 => 36, _ => 60 };

    public static FontFamily Family => Face.FontFamily;
    public static FontWeight Weight => Face.Weight;

    public static TextStroke Create(string text, Point at, double fontSize, Color color, double pixelsPerDip)
    {
        var size = Measure(text, fontSize, color, pixelsPerDip);
        var points = new StylusPointCollection { new StylusPoint(at.X, at.Y) };
        var rows = Math.Max(2, (int)Math.Ceiling(size.Height / 12));
        for (var i = 0; i <= rows; i++)
        {
            var y = at.Y + size.Height * i / rows;
            var (from, to) = i % 2 == 0 ? (0.0, size.Width) : (size.Width, 0.0);
            points.Add(new StylusPoint(at.X + from, y));
            points.Add(new StylusPoint(at.X + to, y));
        }
        return new TextStroke(points, new DrawingAttributes { Color = color, Width = 4, Height = 4, IgnorePressure = true }, text, fontSize, pixelsPerDip);
    }

    /// <summary>The text grows with its place (the whiteboard's window was resized).</summary>
    public override void Transform(Matrix transform, bool applyToStylusTip)
    {
        FontSize *= transform.M11;
        base.Transform(transform, applyToStylusTip: false);
    }

    /// <summary>The same text somewhere else.</summary>
    public TextStroke MovedTo(Point at) => Create(Text, at, FontSize, DrawingAttributes.Color, _pixelsPerDip);

    public override Rect GetBounds()
    {
        var size = Measure(Text, FontSize, DrawingAttributes.Color, _pixelsPerDip);
        return new Rect(At, new Size(Math.Max(1, size.Width), Math.Max(1, size.Height)));
    }

    public override Stroke Clone() => new TextStroke(StylusPoints.Clone(), DrawingAttributes.Clone(), Text, FontSize, _pixelsPerDip);

    protected override void DrawCore(DrawingContext context, DrawingAttributes attributes) =>
        context.DrawText(Format(Text, FontSize, attributes.Color, _pixelsPerDip), At);

    private static Size Measure(string text, double fontSize, Color color, double pixelsPerDip)
    {
        var formatted = Format(text, fontSize, color, pixelsPerDip);
        return new Size(formatted.WidthIncludingTrailingWhitespace, formatted.Height);
    }

    private static FormattedText Format(string text, double fontSize, Color color, double pixelsPerDip) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, fontSize, new SolidColorBrush(color), pixelsPerDip);
}
