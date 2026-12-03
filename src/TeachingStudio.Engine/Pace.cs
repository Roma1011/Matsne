namespace TeachingStudio.Engine;

/// <summary>
/// How often a video takes a new picture: every time, or, while the computer can't keep up, every second time. 30 even
/// pictures a second look better than 60 with gaps. After a rest it tries the full pace again, by itself. While the
/// internet takes only few bits, 30 good pictures are better than 60 poor ones, too.
/// </summary>
/// <param name="picturesPerSecond">Of the video. With 30 or fewer there is nothing to halve.</param>
internal sealed class Pace(int picturesPerSecond)
{
    /// <summary>Seconds at the start that say nothing: everything is just opening.</summary>
    private const int Start = 3;
    /// <summary>So many bad seconds of the last <see cref="Looked"/> are more than a hiccup.</summary>
    private const int Bad = 3, Looked = 5;
    private const int ShortestRest = 60, LongestRest = 960;

    private readonly Queue<bool> _seconds = [];
    private long _missed;
    private int _second, _changedAt, _rest = ShortestRest;
    private bool _isResting;

    /// <summary>Only every second picture is a new one just now.</summary>
    public bool IsHalved => (_isResting || HasFewBits) && picturesPerSecond > 30;

    /// <summary>The internet takes less than a good picture needs 60 times a second.</summary>
    public bool HasFewBits { get; set; }

    /// <summary>What viewers get just now.</summary>
    public int PicturesPerSecond => IsHalved ? picturesPerSecond / 2 : picturesPerSecond;

    /// <summary>The picture with this number is a new one; otherwise the one before stays.</summary>
    public bool IsNew(long index) => !IsHalved || index % 2 == 0;

    /// <summary>Pictures were left out, or came late.</summary>
    public void Miss(long pictures) => _missed += pictures;

    /// <summary>To be called once a second.</summary>
    public void EndSecond()
    {
        var bad = _missed >= Math.Max(1, picturesPerSecond / 15);
        _missed = 0;
        if (++_second <= Start || picturesPerSecond <= 30) return;
        if (_isResting)
        {
            if (_second - _changedAt >= _rest) Change();
            return;
        }
        _seconds.Enqueue(bad);
        if (_seconds.Count > Looked) _seconds.Dequeue();
        if (_seconds.Count(b => b) < Bad) return;
        // Too soon after the last try: the next one waits longer.
        _rest = _changedAt > 0 && _second - _changedAt <= ShortestRest ? Math.Min(LongestRest, _rest * 2) : ShortestRest;
        Change();
    }

    private void Change()
    {
        _isResting = !_isResting;
        _changedAt = _second;
        _seconds.Clear();
    }
}
