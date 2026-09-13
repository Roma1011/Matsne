namespace TeachingStudio.Core.Lessons;

/// <summary>
/// Picks a student at random. Everybody gets a turn before anybody gets a second one, and nobody is picked twice in a
/// row when a new round begins.
/// </summary>
public sealed class NamePicker(Random? random = null)
{
    private readonly Random _random = random ?? new Random();
    private readonly HashSet<string> _picked = new(StringComparer.CurrentCultureIgnoreCase);
    private string? _last;

    /// <summary>Names still to come in this round.</summary>
    public int Left(IReadOnlyCollection<string> names) => names.Count(n => !_picked.Contains(n));

    public string? Pick(IReadOnlyCollection<string> names)
    {
        if (names.Count == 0) return null;
        var left = names.Where(n => !_picked.Contains(n)).ToList();
        if (left.Count == 0)
        {
            _picked.Clear();
            left = [.. names];
            if (left.Count > 1 && _last is not null) left.RemoveAll(n => n.Equals(_last, StringComparison.CurrentCultureIgnoreCase));
            if (left.Count == 0) left = [.. names];
        }
        _last = left[_random.Next(left.Count)];
        _picked.Add(_last);
        return _last;
    }

    public void StartOver()
    {
        _picked.Clear();
        _last = null;
    }

    /// <summary>One name per line (or separated by commas), without repeats and list numbers.</summary>
    public static List<string> ParseNames(string text) => text
        .Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
        .Select(n => System.Text.RegularExpressions.Regex.Replace(n.Trim(), @"^(?:[-*•]\s*|\d{1,3}[.)]\s*)", "").Trim())
        .Where(n => n.Length > 0)
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .ToList();
}
