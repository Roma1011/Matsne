using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TeachingStudio.App.Views;

/// <summary>
/// Gives its child the shape of the students' picture (16:9), as large as there is room for, with rounded corners. A
/// plain Border would leave black bars beside the picture, and does not clip what is in it.
/// </summary>
public sealed class AspectBox : Decorator
{
    private const double Ratio = 16.0 / 9;

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(AspectBox), new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsArrange));

    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    /// <summary>What is left over of the height stays below the picture instead of on both sides of it.</summary>
    public bool AtTop { get; set; }

    protected override Size MeasureOverride(Size room)
    {
        var size = Fit(room);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size room)
    {
        var size = Fit(room);
        if (Child is { } child)
        {
            child.Arrange(new Rect(new Point(Math.Round((room.Width - size.Width) / 2), AtTop ? 0 : Math.Round((room.Height - size.Height) / 2)), size));
            child.Clip = new RectangleGeometry(new Rect(size), Radius, Radius);
        }
        return room;
    }

    private static Size Fit(Size room)
    {
        var width = double.IsInfinity(room.Width) ? double.IsInfinity(room.Height) ? 320 : room.Height * Ratio : room.Width;
        if (!double.IsInfinity(room.Height)) width = Math.Min(width, room.Height * Ratio);
        return new Size(Math.Floor(width), Math.Floor(width / Ratio));
    }
}
