using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>A size of the picture in a stream or a recording, as people know it.</summary>
/// <param name="Name">"Full HD", "1440p" or "4K".</param>
/// <param name="Height">Its height in pixels.</param>
public sealed record PictureSize(string Name, int Height)
{
    public static IReadOnlyList<PictureSize> All { get; } = [new("Full HD", 1080), new("1440p", 1440), new("4K", 2160)];

    public static PictureSize Named(int height) => All.LastOrDefault(s => s.Height <= height) ?? All[0];

    /// <summary>The video's size for a chosen height: the canvas, as large as it fits into a 16:9 picture of that height.</summary>
    public static (int Width, int Height) Of(CanvasSettings canvas, int chosen)
    {
        var height = Named(chosen).Height;
        var scale = Math.Min(height * 16.0 / 9 / canvas.Width, height / (double)canvas.Height);
        // A small canvas stays as it is, unless a larger picture was asked for.
        if (height <= 1080) scale = Math.Min(1, scale);
        return ((int)Math.Round(canvas.Width * scale) & ~1, (int)Math.Round(canvas.Height * scale) & ~1);
    }
}
