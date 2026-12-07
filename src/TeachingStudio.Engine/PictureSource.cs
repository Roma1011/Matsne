using TeachingStudio.Engine.Interop;

namespace TeachingStudio.Engine;

/// <summary>A window that shows one part of the picture, and where that part belongs.</summary>
public sealed record PicturePart(IntPtr Window, int X, int Y, int Width, int Height);

/// <summary>
/// The window a video is made from. A picture larger than the screen comes from several windows, side by side: Windows
/// draws no window that is larger than the screen it is on.
/// </summary>
public sealed class PictureSource
{
    private PictureSource(IReadOnlyList<PicturePart> parts) => Parts = parts;

    /// <summary>One window: the picture is all of it.</summary>
    public static implicit operator PictureSource(IntPtr window) => new([new PicturePart(window, 0, 0, 0, 0)]);

    public static PictureSource Of(IReadOnlyList<PicturePart> parts) => new(parts);

    public IReadOnlyList<PicturePart> Parts { get; }
    public bool IsOneWindow => Parts.Count == 1;
    public int Width => Parts.Max(p => p.X + p.Width);
    public int Height => Parts.Max(p => p.Y + p.Height);
}

/// <summary>Captures a <see cref="PictureSource"/> for a video: on the graphics card, or without one in memory. Used by one thread.</summary>
internal sealed class PictureCapture : IDisposable
{
    /// <summary>
    /// All parts are taken as they were this long ago. Each window's new picture arrives a little later than the other's, and
    /// a picture put together of a new and an old one would show a tear.
    /// </summary>
    private const long Delay = 80_000;

    private readonly PictureSource _source;
    private readonly GraphicsCard? _card;
    private readonly WindowCapture[] _captures;
    private readonly long[] _seen;
    private readonly byte[] _pixels = [];
    private IntPtr _whole;
    private bool _hasWhole;

    public PictureCapture(PictureSource source, GraphicsCard? card)
    {
        (_source, _card) = (source, card);
        _captures = [.. source.Parts.Select(p => card is null
            ? new WindowCapture(p.Window, showCursor: false, forVideo: true)
            : new WindowCapture(p.Window, card, isPart: !source.IsOneWindow))];
        _seen = new long[_captures.Length];
        if (source.IsOneWindow) return;
        if (card is null) _pixels = new byte[source.Width * source.Height * 4];
        else _whole = D3D11.CreateVideoTexture(card.Device, (uint)source.Width, (uint)source.Height);
    }

    /// <summary>The pictures are on the graphics card, in <see cref="Current"/>.</summary>
    public bool IsOnCard => _card is not null;
    public string? Error => _captures.Select(c => c.Error).FirstOrDefault(e => e is not null);
    public bool IsHalved { set { foreach (var capture in _captures) capture.IsHalved = value; } }

    /// <summary>Pictures of the window so far; of several, the one that had most.</summary>
    public long Sequence => _captures.Max(c => c.CardPictures?.Sequence ?? c.Frames.Sequence);

    /// <summary>The picture on the card that was taken last; black until the first one.</summary>
    public IntPtr Current => _source.IsOneWindow ? _captures[0].CardPictures!.Current : _hasWhole ? _whole : _card!.Black;

    public void Start()
    {
        foreach (var capture in _captures)
        {
            capture.Active = true;
            capture.Start();
        }
    }

    /// <summary>Takes the next picture on the card. False when there is no newer one.</summary>
    public bool TryTake()
    {
        if (_source.IsOneWindow) return _captures[0].CardPictures!.TryTake(ref _seen[0]);
        if (NextTime(CardPictures.Now - Delay) is not { } time) return false;
        var changed = false;
        for (var i = 0; i < _captures.Length; i++)
        {
            var pictures = _captures[i].CardPictures!;
            if (!pictures.TryTakeAt(time, ref _seen[i])) continue;
            var part = _source.Parts[i];
            var (width, height) = pictures.CurrentSize;
            D3D11.CopyRegion(_card!.Context, _whole, pictures.Current,
                new Box { Right = Math.Min(width, (uint)part.Width), Bottom = Math.Min(height, (uint)part.Height), Back = 1 }, (uint)part.X, (uint)part.Y);
            changed = true;
        }
        // Black until every part is there.
        _hasWhole = _hasWhole || _seen.All(s => s > 0);
        return changed && _hasWhole;
    }

    /// <summary>
    /// When the next picture of the whole was drawn; null when there is none yet. They are taken one after the other, like
    /// those of a single window, so that motion stays even. More than three waiting is what was missed.
    /// </summary>
    private long? NextTime(long settled)
    {
        const long together = 50_000; // windows that were drawn at once can arrive in two steps of a fast screen
        const int kept = 3;
        var times = _captures.SelectMany((c, i) => c.CardPictures!.TimesAfter(_seen[i])).Where(t => t <= settled).Order().ToList();
        var pictures = new List<(long First, long Last)>();
        foreach (var time in times)
        {
            if (pictures.Count > 0 && time - pictures[^1].First <= together) pictures[^1] = (pictures[^1].First, time);
            else pictures.Add((time, time));
        }
        return pictures.Count == 0 ? null : pictures[Math.Max(0, pictures.Count - kept)].Last;
    }

    /// <summary>Reads the next picture without a graphics card. False when there is no newer one.</summary>
    public bool TryRead(Action<byte[], int, int> read)
    {
        if (_source.IsOneWindow) return _captures[0].Frames.TryRead(ref _seen[0], read);
        var changed = false;
        for (var i = 0; i < _captures.Length; i++)
        {
            var part = _source.Parts[i];
            changed |= _captures[i].Frames.TryRead(ref _seen[i], (pixels, width, height) =>
            {
                for (var y = 0; y < Math.Min(height, part.Height); y++)
                    Buffer.BlockCopy(pixels, y * width * 4, _pixels, ((part.Y + y) * _source.Width + part.X) * 4, Math.Min(width, part.Width) * 4);
            });
        }
        if (changed) read(_pixels, _source.Width, _source.Height);
        return changed;
    }

    public void Dispose()
    {
        foreach (var capture in _captures) capture.Dispose();
        Com.Release(ref _whole);
    }
}
