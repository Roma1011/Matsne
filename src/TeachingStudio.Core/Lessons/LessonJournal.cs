using System.Globalization;
using System.Text;

namespace TeachingStudio.Core.Lessons;

public enum JournalKind { Scene, Part, Mark, Snapshot, Link, Message }

/// <param name="At">When it happened.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Text">The scene's or part's name, the link, the message, or what a mark is about.</param>
/// <param name="File">The picture of a snapshot.</param>
public sealed record JournalEntry(DateTime At, JournalKind Kind, string Text, string? File = null);

/// <summary>
/// What happened in the lesson, in order. It feeds the chapters of a recording and the lesson's summary page, and holds
/// nothing that students did not see (window titles are not in it).
/// </summary>
public sealed class LessonJournal
{
    private readonly List<JournalEntry> _entries = [];

    public IReadOnlyList<JournalEntry> Entries => _entries;

    public void Add(JournalKind kind, string text, DateTime at, string? file = null)
    {
        // The same scene again is not news.
        if (kind == JournalKind.Scene && _entries.LastOrDefault(e => e.Kind == JournalKind.Scene)?.Text == text) return;
        _entries.Add(new JournalEntry(at, kind, text, file));
    }

    public void Clear() => _entries.Clear();
}

/// <summary>The chapters of a recording: a list of times and titles that YouTube reads from a video's description.</summary>
public static class RecordingChapters
{
    /// <summary>YouTube does not accept shorter chapters.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The parts of the lesson plan when there are any in the recording, else the scenes; the teacher's own marks are
    /// always in. The first chapter starts at 0, named by what was on when the recording began.
    /// </summary>
    public static IReadOnlyList<(TimeSpan At, string Title)> Of(IReadOnlyList<JournalEntry> entries, DateTime from, DateTime to)
    {
        var parts = entries.Any(e => e.Kind == JournalKind.Part && e.At < to);
        var kind = parts ? JournalKind.Part : JournalKind.Scene;
        var used = entries.Where(e => e.At < to && (e.Kind == kind || (e.Kind == JournalKind.Mark && e.At >= from))).OrderBy(e => e.At).ToList();

        var chapters = new List<(TimeSpan At, string Title)>();
        if (used.LastOrDefault(e => e.At <= from && e.Kind == kind) is { } first) chapters.Add((TimeSpan.Zero, first.Text));
        foreach (var e in used.Where(e => e.At > from)) Put(e.At - from, e.Text);
        if (chapters.Count > 0 && chapters[0].At > TimeSpan.Zero)
        {
            if (chapters[0].At < Shortest) chapters[0] = (TimeSpan.Zero, chapters[0].Title);
            else chapters.Insert(0, (TimeSpan.Zero, "Start"));
        }
        // A last chapter that is too short belongs to the one before.
        while (chapters.Count > 1 && to - from - chapters[^1].At < Shortest) chapters.RemoveAt(chapters.Count - 1);
        return chapters;

        void Put(TimeSpan at, string title)
        {
            // Passed through on the way to the next one: what came after counts.
            if (chapters.Count > 0 && at - chapters[^1].At < Shortest) chapters[^1] = (chapters[^1].At, title);
            else if (chapters.Count == 0 || chapters[^1].Title != title) chapters.Add((at, title));
        }
    }

    public static string ToText(IReadOnlyList<(TimeSpan At, string Title)> chapters)
    {
        var text = new StringBuilder();
        foreach (var (at, title) in chapters) text.Append(Time(at)).Append(' ').AppendLine(title);
        return text.ToString();
    }

    private static string Time(TimeSpan at) => at.TotalHours >= 1
        ? string.Create(CultureInfo.InvariantCulture, $"{(int)at.TotalHours}:{at.Minutes:00}:{at.Seconds:00}")
        : string.Create(CultureInfo.InvariantCulture, $"{at.Minutes:00}:{at.Seconds:00}");
}
