namespace TeachingStudio.Engine;

/// <summary>
/// The newest frame of one source (32-bit BGRA, tightly packed rows): the capture thread fills one buffer while the
/// screen reads another. Older frames are replaced, not queued, unless a few of them are to be <paramref name="kept"/>.
/// </summary>
/// <param name="kept">
/// 1: only the newest frame. More: a reader gets the frames one after the other, and misses some only when it falls
/// behind by more than this. A video that takes a frame every 1/60 second then gets each one, although they never come evenly.
/// </param>
public sealed class FrameSlot(int kept = 1)
{
    private sealed class Frame
    {
        public byte[] Pixels = [];
        public int Width, Height;
        public long Sequence;
    }

    private readonly object _lock = new();
    private readonly Frame[] _frames = [.. Enumerable.Range(0, kept).Select(_ => new Frame())];
    private Frame _back = new();
    private (int Width, int Height) _size;
    private long _sequence;

    /// <summary>Frames written so far; the screen compares it with the last one it drew.</summary>
    public long Sequence => Interlocked.Read(ref _sequence);

    public (int Width, int Height) Size
    {
        get { lock (_lock) return _size; }
    }

    /// <summary>Copies a frame in. A negative pitch means the rows are stored bottom-up.</summary>
    public unsafe void Write(byte* source, int pitch, int width, int height)
    {
        var row = width * 4;
        var size = row * height;
        if (_back.Pixels.Length != size) _back.Pixels = new byte[size];
        fixed (byte* target = _back.Pixels)
        {
            if (pitch == row) Buffer.MemoryCopy(source, target, size, size);
            else
                for (var y = 0; y < height; y++)
                    Buffer.MemoryCopy(source + (long)y * pitch, target + (long)y * row, row, row);
        }
        lock (_lock)
        {
            (_back.Width, _back.Height, _back.Sequence) = (width, height, ++_sequence);
            _size = (width, height);
            var oldest = 0;
            for (var i = 1; i < _frames.Length; i++)
                if (_frames[i].Sequence < _frames[oldest].Sequence) oldest = i;
            (_back, _frames[oldest]) = (_frames[oldest], _back);
        }
    }

    /// <summary>Hands the first kept frame that is newer than <paramref name="seen"/> to <paramref name="use"/>, if there is one.</summary>
    public bool TryRead(ref long seen, Action<byte[], int, int> use)
    {
        lock (_lock)
        {
            Frame? next = null;
            foreach (var frame in _frames)
                if (frame.Sequence > seen && (next is null || frame.Sequence < next.Sequence)) next = frame;
            if (next is null) return false;
            seen = next.Sequence;
            use(next.Pixels, next.Width, next.Height);
            return true;
        }
    }
}
