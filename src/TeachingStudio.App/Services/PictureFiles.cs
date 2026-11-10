using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TeachingStudio.App.Services;

/// <summary>The pictures shown by scenes, read once and kept while the program runs.</summary>
public static class PictureFiles
{
    public const string Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic|All files|*.*";

    /// <summary>Wider pictures are made smaller while they are read: nobody sees more than the canvas.</summary>
    private const int MaxWidth = 3840;
    private static readonly Dictionary<string, BitmapSource> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The picture of a scene; null when the file is gone or can't be read.</summary>
    public static BitmapSource? Of(string? file)
    {
        if (file is null) return null;
        if (Known.TryGetValue(file, out var known)) return known;
        try { return Known[file] = Read(file); }
        catch (Exception e) when (IsUnreadable(e)) { return null; }
    }

    /// <summary>Reads a picture the user chose. Says in words why it can't be shown.</summary>
    public static BitmapSource Open(string file)
    {
        try { return Read(file); }
        catch (Exception e) when (IsUnreadable(e))
        {
            throw new InvalidOperationException($"ShowBright can't open “{Path.GetFileName(file)}”. Choose a PNG or JPEG picture.", e);
        }
    }

    private static BitmapSource Read(string file)
    {
        using var stream = File.OpenRead(file);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var (width, turn) = (frame.PixelWidth, TurnOf(frame.Metadata as BitmapMetadata));
        stream.Position = 0;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        picture.StreamSource = stream;
        if (width > MaxWidth) picture.DecodePixelWidth = MaxWidth;
        picture.Rotation = turn;
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    /// <summary>A phone saves an upright photo lying down, with a note how to turn it.</summary>
    private static Rotation TurnOf(BitmapMetadata? about)
    {
        try
        {
            return about?.GetQuery("System.Photo.Orientation") switch
            {
                (ushort)3 => Rotation.Rotate180,
                (ushort)6 => Rotation.Rotate90,
                (ushort)8 => Rotation.Rotate270,
                _ => Rotation.Rotate0,
            };
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException) { return Rotation.Rotate0; }
    }

    private static bool IsUnreadable(Exception e) =>
        e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or
            OverflowException or System.Runtime.InteropServices.COMException;
}
