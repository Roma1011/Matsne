using System.Windows;
using System.Windows.Media;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.Services;

/// <summary>The whiteboard's paper, the same on the board's window and in the students' picture.</summary>
public static class BoardPaper
{
    /// <summary>Distance of the lines in the students' picture, in its pixels (40 squares across 1920).</summary>
    public const double Step = 48;

    public static readonly Color White = Color.FromRgb(0xFF, 0xFF, 0xFF);
    public static readonly Color Dark = Color.FromRgb(0x14, 0x13, 0x1D);

    /// <param name="scale">Size of the board against the students' picture; 1 for the picture itself.</param>
    public static Brush Brush(bool dark, BoardPattern pattern, double scale)
    {
        var paper = new SolidColorBrush(dark ? Dark : White);
        if (pattern == BoardPattern.Plain || scale <= 0)
        {
            paper.Freeze();
            return paper;
        }
        var line = new SolidColorBrush(dark ? Color.FromRgb(0x35, 0x33, 0x48) : Color.FromRgb(0xD9, 0xD6, 0xE8));
        var marks = new GeometryGroup();
        const double thin = 2;
        if (pattern is BoardPattern.Grid or BoardPattern.Lines) marks.Children.Add(new RectangleGeometry(new Rect(0, Step - thin, Step, thin)));
        if (pattern == BoardPattern.Grid) marks.Children.Add(new RectangleGeometry(new Rect(Step - thin, 0, thin, Step - thin)));
        if (pattern == BoardPattern.Dots) marks.Children.Add(new EllipseGeometry(new Point(Step / 2, Step / 2), 3, 3));
        var tile = new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing(paper, null, new RectangleGeometry(new Rect(0, 0, Step, Step))),
                new GeometryDrawing(pattern == BoardPattern.Dots ? new SolidColorBrush(dark ? Color.FromRgb(0x5A, 0x57, 0x76) : Color.FromRgb(0xB4, 0xB0, 0xC8)) : line, null, marks),
            },
        };
        var brush = new DrawingBrush(tile)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, Step * scale, Step * scale),
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, Step, Step),
        };
        brush.Freeze();
        return brush;
    }
}
