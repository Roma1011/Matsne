using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace TeachingStudio.App.Services;

/// <summary>A text over the viewers' picture. It is made in one size and then drawn as large as its box.</summary>
internal static class StageText
{
    private const double FontSize = 64;
    /// <summary>Room for the shadow that keeps a text without a card readable.</summary>
    private static readonly Thickness Bare = new(10, 4, 10, 10), Padded = new(34, 18, 34, 24);

    public static FrameworkElement Draw(string text, string color, bool onCard)
    {
        var words = new TextBlock
        {
            // An empty text still has a place that can be taken with the mouse.
            Text = text.Length == 0 ? " " : text, FontSize = FontSize, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI"),
            Foreground = new SolidColorBrush(Parse(color)), TextAlignment = TextAlignment.Left,
        };
        if (!onCard) words.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = 0.7, Color = Colors.Black };
        return new Border
        {
            Child = words, Padding = onCard ? Padded : Bare, CornerRadius = new CornerRadius(20),
            Background = onCard ? new SolidColorBrush(Color.FromArgb(0xF2, 0x14, 0x13, 0x1D)) : null,
        };
    }

    /// <summary>How large it is before it is fitted into a box.</summary>
    public static Size SizeOf(string text, bool onCard)
    {
        var drawn = Draw(text, "#FFFFFF", onCard);
        drawn.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(Math.Max(1, drawn.DesiredSize.Width), Math.Max(1, drawn.DesiredSize.Height));
    }

    private static Color Parse(string text)
    {
        try { return (Color)ColorConverter.ConvertFromString(text); }
        catch (FormatException) { return Colors.White; }
    }
}
