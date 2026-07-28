namespace TeachingStudio.Engine;

/// <summary>
/// The newest frame of one source (32-bit BGRA, tightly packed rows), double-buffered: the capture thread
/// fills one buffer while the screen reads the other. Older frames are simply replaced, never queued.
/// </summary>
public sealed class FrameSlot
{
    private readonly object _lock = new();
    private byte[] _back = [];
    private byte[] _front = [];
    private int _width, _height;
    private long _sequence;

    /// <summary>Frames written so far; the screen compares it with the last one it drew.</summary>
    public long Sequence => Interlocked.Read(ref _sequence);

    public (int Width, int Height) Size
    {
        get { lock (_lock) return (_width, _height); }
    }

    /// <summary>Copies a frame in. A negative pitch means the rows are stored bottom-up.</summary>
    public unsafe void Write(byte* source, int pitch, int width, int height)
    {
        var row = width * 4;
        var size = row * height;
        if (_back.Length != size) _back = new byte[size];
        fixed (byte* target = _back)
        {
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy(source + (long)y * pitch, target + (long)y * row, row, row);
        }
        lock (_lock)
        {
            (_back, _front) = (_front, _back);
            _width = width;
            _height = height;
            _sequence++;
        }
    }

    /// <summary>Hands the newest frame to <paramref name="use"/> if it is newer than <paramref name="seen"/>.</summary>
    public bool TryRead(ref long seen, Action<byte[], int, int> use)
    {
        lock (_lock)
        {
            if (_sequence == seen || _front.Length == 0) return false;
            seen = _sequence;
            use(_front, _width, _height);
            return true;
        }
    }
}
