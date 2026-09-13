namespace TeachingStudio.Core.Lessons;

/// <summary>
/// A lesson being taught: which part it is at, how long each took, and whether it is behind its plan. It has no clock
/// of its own; every question is asked with the time now, so nothing is lost when the computer is busy.
/// </summary>
public sealed class LessonRun
{
    private readonly List<(int Part, DateTime From)> _visits = [];
    private DateTime? _ended;

    /// <param name="plan">The plan; null or empty: only the time is kept.</param>
    /// <param name="startedAt">When the lesson began.</param>
    /// <param name="startAt">The part it begins with.</param>
    public LessonRun(LessonPlan? plan, DateTime startedAt, int startAt = 0)
    {
        Plan = plan is { Parts.Count: > 0 } ? plan : null;
        StartedAt = startedAt;
        Current = Plan is null ? -1 : Math.Clamp(startAt, 0, Plan.Parts.Count - 1);
        _visits.Add((Current, startedAt));
    }

    public LessonPlan? Plan { get; }
    public DateTime StartedAt { get; }
    public DateTime? EndedAt => _ended;
    public bool IsRunning => _ended is null;
    /// <summary>Index of the part being taught; -1 without a plan.</summary>
    public int Current { get; private set; }
    public LessonPart? CurrentPart => Plan is { } p && Current >= 0 && Current < p.Parts.Count ? p.Parts[Current] : null;
    public LessonPart? NextPart => Plan is { } p && Current + 1 < p.Parts.Count ? p.Parts[Current + 1] : null;
    public bool IsLastPart => NextPart is null;

    public void GoTo(int index, DateTime now)
    {
        if (Plan is null || !IsRunning) return;
        index = Math.Clamp(index, 0, Plan.Parts.Count - 1);
        if (index == Current) return;
        Current = index;
        _visits.Add((index, now));
    }

    public void End(DateTime now) => _ended ??= now;

    private DateTime Until(DateTime now) => _ended ?? now;

    /// <summary>Time since the lesson began (until it ended).</summary>
    public TimeSpan Elapsed(DateTime now) => Positive(Until(now) - StartedAt);

    /// <summary>Time spent on one part so far, all visits together.</summary>
    public TimeSpan SpentOn(int index, DateTime now)
    {
        var total = TimeSpan.Zero;
        for (var i = 0; i < _visits.Count; i++)
        {
            if (_visits[i].Part != index) continue;
            var until = i + 1 < _visits.Count ? _visits[i + 1].From : Until(now);
            total += Positive(until - _visits[i].From);
        }
        return total;
    }

    /// <summary>The part was taught, or is being taught.</summary>
    public bool WasVisited(int index) => _visits.Any(v => v.Part == index);

    /// <summary>Planned time left in the current part; negative when it takes longer.</summary>
    public TimeSpan PartLeft(DateTime now) =>
        CurrentPart is { } part ? TimeSpan.FromMinutes(part.Minutes) - SpentOn(Current, now) : TimeSpan.Zero;

    /// <summary>
    /// When the lesson ends if the rest of the current part and all later parts take the time planned for them.
    /// Without a plan it is not known.
    /// </summary>
    public DateTime? ExpectedEnd(DateTime now)
    {
        if (Plan is null) return null;
        var left = Positive(PartLeft(now));
        for (var i = Current + 1; i < Plan.Parts.Count; i++) left += TimeSpan.FromMinutes(Plan.Parts[i].Minutes);
        return Until(now) + left;
    }

    /// <summary>How much later than planned the lesson will end; negative when it is ahead.</summary>
    public TimeSpan Behind(DateTime now) => ExpectedEnd(now) is { } end && Plan is { } plan
        ? end - (StartedAt + TimeSpan.FromMinutes(plan.TotalMinutes()))
        : TimeSpan.Zero;

    private static TimeSpan Positive(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;
}
