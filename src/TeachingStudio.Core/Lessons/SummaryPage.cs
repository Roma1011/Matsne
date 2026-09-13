using System.Globalization;
using System.Net;
using System.Text;

namespace TeachingStudio.Core.Lessons;

/// <summary>What the summary page of a lesson holds.</summary>
/// <param name="Pictures">The snapshots, in order, as JPEG or PNG data with the time they were taken.</param>
public sealed record SummaryContent(
    string Title, DateTime From, DateTime To, LessonRun? Run, IReadOnlyList<JournalEntry> Entries,
    IReadOnlyList<(DateTime At, byte[] Image, string MediaType)> Pictures);

/// <summary>
/// A page about the lesson for the students: what was covered and for how long, the pictures taken of what they saw, the
/// links and messages shown. One HTML file with everything in it, so it can be sent, uploaded or printed as it is.
/// </summary>
public static class SummaryPage
{
    public static string Build(SummaryContent c, StudentTexts texts)
    {
        var culture = Culture(texts.Code);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html lang=\"").Append(texts.Code).Append("\">\n<head>\n<meta charset=\"utf-8\">\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>").Append(Text(c.Title)).Append("</title>\n<style>")
            .Append(Style).Append("</style>\n</head>\n<body>\n<main>\n<header>\n<h1>").Append(Text(c.Title)).Append("</h1>\n<p>")
            .Append(Text(c.From.ToString("D", culture))).Append(", ")
            .Append(Text($"{c.From.ToString("HH:mm", culture)}–{c.To.ToString("HH:mm", culture)}")).Append("</p>\n</header>\n");

        if (c.Run is { Plan: { } plan } run)
        {
            html.Append("<section>\n<h2>").Append(Text(texts.SummaryPlan)).Append("</h2>\n<ol class=\"parts\">\n");
            for (var i = 0; i < plan.Parts.Count; i++)
            {
                if (!run.WasVisited(i) || plan.Parts[i].Show == LessonPlan.Break) continue; // not taught, or not a topic
                var minutes = Math.Max(1, (int)Math.Round(run.SpentOn(i, c.To).TotalMinutes));
                html.Append("<li><span>").Append(Text(plan.Parts[i].Title)).Append("</span><time>")
                    .Append(minutes).Append(' ').Append(Text(texts.SummaryMinutes)).Append("</time></li>\n");
            }
            html.Append("</ol>\n</section>\n");
        }

        var links = c.Entries.Where(e => e.Kind == JournalKind.Link).Select(e => e.Text).Distinct().ToList();
        if (links.Count > 0)
        {
            html.Append("<section>\n<h2>").Append(Text(texts.SummaryLinks)).Append("</h2>\n<ul>\n");
            foreach (var link in links)
                html.Append(IsWebAddress(link)
                    ? $"<li><a href=\"{Text(link)}\" rel=\"noopener\">{Text(link)}</a></li>\n"
                    : $"<li>{Text(link)}</li>\n");
            html.Append("</ul>\n</section>\n");
        }

        var messages = c.Entries.Where(e => e.Kind == JournalKind.Message).Select(e => e.Text).Distinct().ToList();
        if (messages.Count > 0)
        {
            html.Append("<section>\n<h2>").Append(Text(texts.SummaryMessages)).Append("</h2>\n<ul>\n");
            foreach (var message in messages) html.Append("<li>").Append(Text(message).Replace("\n", "<br>")).Append("</li>\n");
            html.Append("</ul>\n</section>\n");
        }

        if (c.Pictures.Count > 0)
        {
            html.Append("<section>\n<h2>").Append(Text(texts.SummaryPictures)).Append("</h2>\n");
            foreach (var (at, image, type) in c.Pictures)
                html.Append("<figure><img alt=\"\" src=\"data:").Append(type).Append(";base64,").Append(Convert.ToBase64String(image))
                    .Append("\"><figcaption>").Append(at.ToString("HH:mm", culture)).Append("</figcaption></figure>\n");
            html.Append("</section>\n");
        }
        return html.Append("</main>\n</body>\n</html>\n").ToString();
    }

    /// <summary>Only addresses a browser opens as a page become links; anything else (javascript:, file:) stays text.</summary>
    public static bool IsWebAddress(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static CultureInfo Culture(string code)
    {
        try { return CultureInfo.GetCultureInfo(code); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    private static string Text(string text) => WebUtility.HtmlEncode(text);

    private const string Style = """

        :root { color-scheme: light dark; --ink: #1b1926; --soft: #625f75; --line: #dedbe9; --paper: #ffffff; --link: #5b21c9; }
        @media (prefers-color-scheme: dark) { :root { --ink: #eeedf5; --soft: #a5a2b8; --line: #2e2c3f; --paper: #12111a; --link: #b58cff; } }
        body { margin: 0; background: var(--paper); color: var(--ink); font: 17px/1.6 "Segoe UI", "Noto Sans Georgian", system-ui, sans-serif; }
        main { max-width: 860px; margin: 0 auto; padding: 56px 24px 80px; }
        header { border-bottom: 1px solid var(--line); padding-bottom: 24px; }
        h1 { font-size: clamp(28px, 5vw, 42px); line-height: 1.2; margin: 0 0 8px; text-wrap: balance; }
        header p { margin: 0; color: var(--soft); }
        section { margin-top: 40px; }
        h2 { font-size: 20px; margin: 0 0 12px; }
        ul, ol { margin: 0; padding-left: 24px; }
        li { padding: 4px 0; overflow-wrap: anywhere; }
        .parts li { border-bottom: 1px solid var(--line); padding: 10px 0; }
        .parts li span { display: inline-block; width: calc(100% - 90px); vertical-align: top; }
        .parts time { display: inline-block; width: 80px; text-align: right; color: var(--soft); font-variant-numeric: tabular-nums; }
        a { color: var(--link); }
        figure { margin: 0 0 28px; }
        img { display: block; width: 100%; height: auto; border: 1px solid var(--line); border-radius: 8px; }
        figcaption { color: var(--soft); font-size: 14px; margin-top: 6px; }
        @media print { main { padding: 0; max-width: none; } figure { break-inside: avoid; } }

        """;
}
