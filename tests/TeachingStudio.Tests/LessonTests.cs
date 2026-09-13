using TeachingStudio.Core.Lessons;

namespace TeachingStudio.Tests;

public static class LessonTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 18, 0, 0);
    private static DateTime At(double minutes) => Start.AddMinutes(minutes);

    private static LessonPlan Plan(params (string Title, int Minutes)[] parts) =>
        new() { Name = "SQL", Parts = [.. parts.Select(p => new LessonPart { Title = p.Title, Minutes = p.Minutes })] };

    [Test]
    public static void PlansAreReadFromText()
    {
        var parts = LessonPlan.ParseParts("""
            1. Intro 5
            - Joins, 20 min
            * Group by (15)
            10 - Questions
            5 წთ შესვენება
            Exercise

            HTTP2 basics
            Lesson about C# 12 features — 25'
            """);
        Check.Sequence(["Intro", "Joins", "Group by", "Questions", "შესვენება", "Exercise", "HTTP2 basics", "Lesson about C# 12 features"], parts.Select(p => p.Title));
        Check.Sequence([5, 20, 15, 10, 5, 10, 10, 25], parts.Select(p => p.Minutes));
    }

    [Test]
    public static void PlansSurviveTheWayToTextAndBack()
    {
        var plan = Plan(("Intro", 5), ("Joins: inner, left", 20), ("C# 12", 7));
        var again = LessonPlan.ParseParts(plan.ToText());
        Check.Sequence(plan.Parts.Select(p => (p.Title, p.Minutes)), again.Select(p => (p.Title, p.Minutes)));
    }

    [Test]
    public static void TheClockKnowsWhereTheLessonIs()
    {
        var run = new LessonRun(Plan(("A", 10), ("B", 20), ("C", 10)), Start);
        Check.Equal(TimeSpan.FromMinutes(6), run.PartLeft(At(4)));
        Check.Equal(TimeSpan.Zero, run.Behind(At(4)), "on time");
        Check.Equal(TimeSpan.FromMinutes(3), run.Behind(At(13)), "A takes 3 minutes too long");
        run.GoTo(1, At(13));
        Check.Equal(TimeSpan.FromMinutes(3), run.Behind(At(20)), "still 3 minutes late in B");
        Check.Equal(At(43), run.ExpectedEnd(At(20)));
        run.GoTo(2, At(28)); // B took 15 instead of 20
        Check.Equal(TimeSpan.FromMinutes(-2), run.Behind(At(30)), "ahead");
        run.End(At(36));
        Check.Equal(TimeSpan.FromMinutes(36), run.Elapsed(At(500)), "the clock stands after the end");
        Check.Equal(TimeSpan.FromMinutes(8), run.SpentOn(2, At(500)));
    }

    [Test]
    public static void GoingBackAddsUpTheTimeOfAPart()
    {
        var run = new LessonRun(Plan(("A", 10), ("B", 10)), Start);
        run.GoTo(1, At(5));
        run.GoTo(0, At(7));
        Check.Equal(TimeSpan.FromMinutes(6), run.SpentOn(0, At(8)));
        Check.Equal(TimeSpan.FromMinutes(2), run.SpentOn(1, At(8)));
        run.GoTo(99, At(9));
        Check.Equal(1, run.Current, "past the end stays on the last part");
    }

    [Test]
    public static void ALessonWithoutAPlanOnlyKeepsTheTime()
    {
        foreach (var run in new[] { new LessonRun(null, Start), new LessonRun(Plan(), Start) })
        {
            run.GoTo(3, At(1));
            Check.Equal(TimeSpan.FromMinutes(90), run.Elapsed(At(90)));
            Check.That(run.CurrentPart is null && run.NextPart is null && run.ExpectedEnd(At(90)) is null, "a plan appeared");
        }
    }

    [Test]
    public static void ChaptersFollowThePlanAndTheMarks()
    {
        var journal = new LessonJournal();
        journal.Add(JournalKind.Part, "Intro", At(0));
        journal.Add(JournalKind.Scene, "Presentation", At(0));
        journal.Add(JournalKind.Part, "Joins", At(5));
        journal.Add(JournalKind.Scene, "Live Coding", At(6));
        journal.Add(JournalKind.Mark, "Homework", At(70));
        var chapters = RecordingChapters.Of(journal.Entries, At(2), At(80));
        Check.Equal("00:00 Intro\r\n03:00 Joins\r\n1:08:00 Homework\r\n", RecordingChapters.ToText(chapters).ReplaceLineEndings("\r\n"));
    }

    [Test]
    public static void ChaptersFollowTheScenesWithoutAPlan()
    {
        var journal = new LessonJournal();
        journal.Add(JournalKind.Scene, "Presentation", At(1));
        journal.Add(JournalKind.Scene, "Browser", At(4));
        journal.Add(JournalKind.Scene, "Code", At(4.05)); // passed the browser on the way
        journal.Add(JournalKind.Scene, "Code", At(5));
        journal.Add(JournalKind.Scene, "Presentation", At(9.95)); // three seconds before the end
        Check.Sequence(["00:00:00 Start", "00:01:00 Presentation", "00:04:00 Code"],
            RecordingChapters.Of(journal.Entries, At(0), At(10)).Select(c => $"{c.At} {c.Title}"));
        Check.Equal(0, RecordingChapters.Of([], At(0), At(10)).Count);
    }

    [Test]
    public static void EveryoneIsPickedBeforeAnyoneTwice()
    {
        string[] names = ["ნინო", "გიორგი", "Ana", "Luka"];
        for (var seed = 0; seed < 50; seed++)
        {
            var picker = new NamePicker(new Random(seed));
            var rounds = Enumerable.Range(0, 5).Select(_ => names.Select(_ => picker.Pick(names)!).ToList()).ToList();
            foreach (var round in rounds) Check.Equal(4, round.Distinct().Count(), "a round has everybody");
            for (var i = 1; i < rounds.Count; i++) Check.That(rounds[i][0] != rounds[i - 1][^1], "twice in a row");
        }
        Check.That(new NamePicker().Pick([]) is null, "nobody was picked from nobody");
        Check.Equal("Solo", new NamePicker().Pick(["Solo"]));
    }

    [Test]
    public static void NamesAreReadFromAList() =>
        Check.Sequence(["ნინო ბერიძე", "Luka", "Ana"], NamePicker.ParseNames("1. ნინო ბერიძე\r\n2) Luka\n\n- Ana, luka;"));

    [Test]
    public static void TheSummaryEscapesAndLinksOnlyWebPages()
    {
        var plan = Plan(("Joins <script>", 10), ("Rest", 5), ("Never", 5));
        plan.Parts[1].Show = LessonPlan.Break;
        var run = new LessonRun(plan, Start);
        run.GoTo(1, At(10));
        run.End(At(15));
        var journal = new LessonJournal();
        journal.Add(JournalKind.Link, "https://example.com/?a=1&b=2", At(1));
        journal.Add(JournalKind.Link, "javascript:alert(1)", At(2));
        var html = SummaryPage.Build(new SummaryContent("SQL \"1\"", Start, At(15), run, journal.Entries, [(At(3), [1, 2, 3], "image/png")]), StudentTexts.For("ka"));
        Check.That(html.Contains("Joins &lt;script&gt;") && !html.Contains("<script"), "text is not escaped");
        Check.That(html.Contains("href=\"https://example.com/?a=1&amp;b=2\""), "the link is missing");
        Check.That(!html.Contains("href=\"javascript"), "a script became a link");
        Check.That(!html.Contains("Rest") && !html.Contains("Never"), "a break or an untaught part is in it");
        Check.That(html.Contains("რა გავიარეთ") && html.Contains("data:image/png;base64,AQID"), "words or picture are missing");
    }
}
