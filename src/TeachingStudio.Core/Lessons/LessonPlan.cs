using System.Globalization;
using System.Text.RegularExpressions;

namespace TeachingStudio.Core.Lessons;

/// <summary>One part of a lesson: what it is about, how long it should take, and what students see when it starts.</summary>
public sealed class LessonPart
{
    public string Title { get; set; } = "";
    public int Minutes { get; set; } = 10;
    /// <summary>
    /// What goes on air when the part starts: a scene's key, <see cref="LessonPlan.Whiteboard"/> or
    /// <see cref="LessonPlan.Break"/>. Null: what students see stays as it is.
    /// </summary>
    public string? Show { get; set; }
    /// <summary>For the teacher only; never on the students' picture.</summary>
    public string Notes { get; set; } = "";
}

/// <summary>A lesson prepared beforehand: its parts, in order, with the time each should take.</summary>
public sealed partial class LessonPlan
{
    public const string Whiteboard = "whiteboard";
    public const string Break = "break";
    public const int MaxMinutes = 600;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public List<LessonPart> Parts { get; set; } = [];

    public int TotalMinutes() => Parts.Sum(p => p.Minutes);

    /// <summary>The plan as text, one part per line, as <see cref="ParseParts"/> reads it.</summary>
    public string ToText() => string.Join(Environment.NewLine, Parts.Select(p => $"{p.Title} {p.Minutes}"));

    /// <summary>
    /// Reads parts from pasted text: one per line, with the minutes at the end or the start ("Joins 20", "Joins, 20 min",
    /// "20 - Joins", "1. Joins (20)"). A line without a number takes <paramref name="defaultMinutes"/>. List marks and
    /// numbering at the start are dropped.
    /// </summary>
    public static List<LessonPart> ParseParts(string text, int defaultMinutes = 10)
    {
        var parts = new List<LessonPart>();
        foreach (var raw in text.Split('\n'))
        {
            var line = ListMark().Replace(raw.Trim(), "").Trim();
            if (line.Length == 0) continue;
            var minutes = defaultMinutes;
            if (MinutesAtEnd().Match(line) is { Success: true } end)
            {
                minutes = int.Parse(end.Groups[1].Value, CultureInfo.InvariantCulture);
                line = line[..end.Index];
            }
            else if (MinutesAtStart().Match(line) is { Success: true } start)
            {
                minutes = int.Parse(start.Groups[1].Value, CultureInfo.InvariantCulture);
                line = line[start.Length..];
            }
            line = line.Trim(' ', '\t', '-', '–', '—', ':', ',', ';', '|');
            if (line.Length == 0) continue;
            parts.Add(new LessonPart { Title = line, Minutes = Math.Clamp(minutes, 1, MaxMinutes) });
        }
        return parts;
    }

    [GeneratedRegex(@"^(?:[-*•–]\s+|\d{1,2}[.)]\s+)")] private static partial Regex ListMark();
    // The number stands alone: "Lesson about C# 12 features" keeps its 12, "HTTP2" its 2.
    [GeneratedRegex(@"[\s\-–—:,;|(\[]+(\d{1,3})\s*(?:min(?:utes|ute|s)?\.?|m|'|′|წთ\.?|წუთი)?[)\]]?\s*$", RegexOptions.IgnoreCase)] private static partial Regex MinutesAtEnd();
    [GeneratedRegex(@"^(\d{1,3})\s*(?:(?:min(?:utes|ute|s)?\.?|m|'|′|წთ\.?|წუთი)\s*[-–—:,;|]?|[-–—:,;|])\s*(?=\S)", RegexOptions.IgnoreCase)] private static partial Regex MinutesAtStart();
}
