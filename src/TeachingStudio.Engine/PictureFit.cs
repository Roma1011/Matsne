namespace TeachingStudio.Engine;

/// <summary>Brings captured pictures to the size of a video.</summary>
internal static unsafe class PictureFit
{
    /// <summary>Puts a picture into the video frame: 1:1 when the sizes match, otherwise fitted in with black bars.</summary>
    public static void Fit(byte[] pixels, int width, int height, byte[] frame, int frameWidth, int frameHeight)
    {
        if (width == frameWidth && height == frameHeight)
        {
            Buffer.BlockCopy(pixels, 0, frame, 0, Math.Min(pixels.Length, frame.Length));
            return;
        }
        Array.Clear(frame);
        if (width <= 0 || height <= 0) return;
        var scale = Math.Min((double)frameWidth / width, (double)frameHeight / height);
        var w = Math.Max(1, (int)Math.Round(width * scale));
        var h = Math.Max(1, (int)Math.Round(height * scale));
        var left = (frameWidth - w) / 2;
        var top = (frameHeight - h) / 2;
        fixed (byte* sourceBytes = pixels, targetBytes = frame)
        {
            var source = (uint*)sourceBytes;
            var target = (uint*)targetBytes;
            var columns = new int[w];
            for (var x = 0; x < w; x++) columns[x] = Math.Min(width - 1, (int)(x / scale));
            for (var y = 0; y < h; y++)
            {
                var sourceRow = source + (long)Math.Min(height - 1, (int)(y / scale)) * width;
                var targetRow = target + (long)(top + y) * frameWidth + left;
                for (var x = 0; x < w; x++) targetRow[x] = sourceRow[columns[x]];
            }
        }
    }
}
