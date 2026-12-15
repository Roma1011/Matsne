using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;
using TeachingStudio.Engine;

namespace TeachingStudio.App.Services;

/// <summary>
/// Small live pictures of all scenes, also of those not on air, for the buttons that switch to them: the teacher sees
/// what viewers will get before they get it. Drawn once a second from the pictures the engine reads anyway.
/// </summary>
public sealed class SceneThumbnails(StudioController studio)
{
    /// <summary>Twice the width of a button, for scaled displays.</summary>
    private const int Width = 384;
    private static readonly Brush Frame = Frozen(new SolidColorBrush(Color.FromRgb(0x2C, 0x2A, 0x3D)));
    private static readonly Brush Mark = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0x97, 0xAE)));
    private static readonly Typeface Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly Dictionary<string, SmallPicture> _pictures = [];
    private readonly Dictionary<string, (string Signature, ImageSource? Image)> _scenes = [];

    /// <summary>The picture of a scene, or null while none of its windows is open.</summary>
    public ImageSource? Of(string sceneKey) => _scenes.GetValueOrDefault(sceneKey).Image;

    /// <summary>Takes in what is new. The pictures handed out before change by themselves.</summary>
    public void Update()
    {
        var config = studio.Config;
        foreach (var source in config.Sources)
        {
            var frames = source.Kind switch
            {
                SourceKind.Window => studio.Live.WindowOf(source.Id)?.Frames,
                SourceKind.Camera => studio.Live.CameraOf(source.Id)?.Frames,
                _ => null,
            };
            if (!_pictures.TryGetValue(source.Id, out var picture)) _pictures[source.Id] = picture = new SmallPicture();
            picture.Update(frames);
        }
        foreach (var scene in config.Scenes)
        {
            var signature = Signature(config, scene);
            if (_scenes.TryGetValue(scene.Key, out var before) && before.Signature == signature) continue;
            _scenes[scene.Key] = (signature, Draw(config, scene));
        }
    }

    public void Clear()
    {
        _pictures.Clear();
        _scenes.Clear();
    }

    private string Signature(StudioConfig config, SceneDefinition scene)
    {
        var text = new StringBuilder(FormattableString.Invariant($"{config.Canvas.Width}x{config.Canvas.Height}:{config.CameraShape}"));
        foreach (var (source, item, box) in Items(config, scene))
            text.Append(FormattableString.Invariant($"|{source.Id}:{box.X},{box.Y},{box.W},{box.H}:{item.CameraCorner}:{source.Color}:{source.PictureFile}:{source.Text}:{source.OnCard}:{_pictures.GetValueOrDefault(source.Id)?.Version ?? 0}"));
        return text.ToString();
    }

    private static IEnumerable<(SourceDefinition Source, SceneItemDefinition Item, Box Box)> Items(StudioConfig config, SceneDefinition scene) =>
        from item in config.ItemsOf(scene).OrderBy(i => i.Extra)
        where scene.IsItemVisible(item)
        let source = config.FindSource(item.SourceId)
        where source is { Enabled: true } && source.Adapter != SourceAdapter.ScreenOverlay
        select (source, item, scene.PlacementOf(item));

    private ImageSource? Draw(StudioConfig config, SceneDefinition scene)
    {
        var canvas = new Rect(0, 0, config.Canvas.Width, config.Canvas.Height);
        var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(canvas) };
        var open = false;
        using (var draw = group.Open())
        {
            draw.DrawRectangle(Brushes.Black, null, canvas);
            foreach (var (source, item, box) in Items(config, scene))
            {
                var place = new Rect(box.X, box.Y, box.W, box.H);
                var picture = _pictures.GetValueOrDefault(source.Id)?.Bitmap;
                switch (source.Kind)
                {
                    case SourceKind.Color:
                        draw.DrawRectangle(new SolidColorBrush(ParseColor(source.Color)), null, place);
                        break;
                    case SourceKind.Window when picture is not null:
                        open = true;
                        DrawWhole(draw, place, picture);
                        break;
                    case SourceKind.Picture when PictureFiles.Of(source.PictureFile) is { } file:
                        open |= !item.Extra;
                        DrawWhole(draw, place, file);
                        break;
                    case SourceKind.Text:
                        DrawText(draw, place, source);
                        break;
                    case SourceKind.Camera:
                        open |= !item.CameraCorner && picture is not null;
                        DrawCamera(draw, place, picture, item.CameraCorner, config.CameraShape);
                        break;
                }
            }
        }
        if (!open) return null;
        return new DrawingImage(group);
    }

    private static void DrawText(DrawingContext draw, Rect place, SourceDefinition source)
    {
        var text = StageText.Draw(source.Text ?? "", source.Color, source.OnCard);
        var size = StageText.SizeOf(source.Text ?? "", source.OnCard);
        text.Measure(size);
        text.Arrange(new Rect(size));
        var scale = Math.Min(place.Width / size.Width, place.Height / size.Height);
        var drawn = new Size(size.Width * scale, size.Height * scale);
        draw.DrawRectangle(new VisualBrush(text) { Stretch = Stretch.Fill }, null, new Rect(new Point(place.X + (place.Width - drawn.Width) / 2, place.Y + (place.Height - drawn.Height) / 2), drawn));
    }

    private static void DrawWhole(DrawingContext draw, Rect place, BitmapSource picture)
    {
        var scale = Math.Min(place.Width / picture.PixelWidth, place.Height / picture.PixelHeight);
        var size = new Size(picture.PixelWidth * scale, picture.PixelHeight * scale);
        draw.DrawImage(picture, new Rect(new Point(place.X + (place.Width - size.Width) / 2, place.Y + (place.Height - size.Height) / 2), size));
    }

    /// <summary>The camera runs only while viewers see it; elsewhere its place is marked.</summary>
    private static void DrawCamera(DrawingContext draw, Rect place, BitmapSource? picture, bool corner, CameraShape shape)
    {
        if (picture is not null && !corner)
        {
            draw.PushClip(new RectangleGeometry(place));
            var scale = Math.Max(place.Width / picture.PixelWidth, place.Height / picture.PixelHeight);
            var size = new Size(picture.PixelWidth * scale, picture.PixelHeight * scale);
            draw.DrawImage(picture, new Rect(new Point(place.X + (place.Width - size.Width) / 2, place.Y + (place.Height - size.Height) / 2), size));
            draw.Pop();
            return;
        }
        var round = !corner ? 0 : shape == CameraShape.Circle ? Math.Min(place.Width, place.Height) / 2 : 20;
        if (corner && shape == CameraShape.Circle) draw.DrawEllipse(Frame, null, new Point(place.X + place.Width / 2, place.Y + place.Height / 2), round, round);
        else draw.DrawRoundedRectangle(Frame, null, place, round, round);
        var glyph = new FormattedText("\uE77B", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Icons, Math.Min(place.Height * 0.5, 260), Mark, 1);
        draw.DrawText(glyph, new Point(place.X + (place.Width - glyph.Width) / 2, place.Y + (place.Height - glyph.Height) / 2));
    }

    private static Color ParseColor(string text)
    {
        try { return (Color)ColorConverter.ConvertFromString(text); }
        catch (FormatException) { return Colors.Black; }
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>A capture's newest picture, made small while it is read.</summary>
    private sealed class SmallPicture
    {
        private FrameSlot? _source;
        private long _seen;
        private byte[] _pixels = [];

        public WriteableBitmap? Bitmap { get; private set; }
        /// <summary>Changes with every new bitmap, not with every picture in it.</summary>
        public int Version { get; private set; }

        public void Update(FrameSlot? source)
        {
            if (!ReferenceEquals(source, _source))
            {
                _source = source;
                _seen = 0;
                if (source is null && Bitmap is not null)
                {
                    Bitmap = null;
                    Version++;
                }
            }
            _source?.TryRead(ref _seen, Shrink);
        }

        private void Shrink(byte[] from, int width, int height)
        {
            if (width < 8 || height < 8) return;
            var w = Math.Min(Width, width);
            var h = Math.Max(1, (int)Math.Round((double)height * w / width));
            if (Bitmap is null || Bitmap.PixelWidth != w || Bitmap.PixelHeight != h)
            {
                Bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
                _pixels = new byte[w * h * 4];
                Version++;
            }
            // The mean of 3 × 3 points for each small pixel: text stays grey instead of flickering.
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    int b = 0, g = 0, r = 0;
                    for (var j = 0; j < 3; j++)
                    {
                        var row = (int)((y + (j + 0.5) / 3) * height / h) * width * 4;
                        for (var i = 0; i < 3; i++)
                        {
                            var at = row + (int)((x + (i + 0.5) / 3) * width / w) * 4;
                            b += from[at];
                            g += from[at + 1];
                            r += from[at + 2];
                        }
                    }
                    var to = (y * w + x) * 4;
                    _pixels[to] = (byte)(b / 9);
                    _pixels[to + 1] = (byte)(g / 9);
                    _pixels[to + 2] = (byte)(r / 9);
                }
            Bitmap.WritePixels(new Int32Rect(0, 0, w, h), _pixels, w * 4, 0);
        }
    }
}
