using TeachingStudio.App.Services;
using TeachingStudio.App.ViewModels;
using TeachingStudio.App.Views;
using System.IO;
using System.Text.Json;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Tests;

public static class SettingsTests
{
    private static string Folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "TeachingStudio.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Test]
    public static void ANewStudioIsCompleteAndSurvivesARestart()
    {
        var store = new StudioConfigStore(Folder());
        var first = StudioDefaults.CreateReady();
        first.Lessons.Add(new LessonPlan { Name = "SQL", Parts = [new LessonPart { Title = "ჯოინები", Minutes = 20, Show = "coding", Notes = "n" }] });
        first.Cards.Names = ["ნინო"];
        first.Panel.Theme = PanelTheme.Light;
        store.Save(first);
        var again = store.LoadOrCreate();
        Check.Equal(StudioDefaults.CurrentVersion, again.Version);
        Check.Equal("ჯოინები", again.Lessons[0].Parts[0].Title);
        Check.Equal("coding", again.Lessons[0].Parts[0].Show);
        Check.Equal("ნინო", again.Cards.Names[0]);
        Check.Equal(PanelTheme.Light, again.Panel.Theme);
        foreach (var item in again.Scenes.SelectMany(s => s.Items))
            Check.That(again.FindSource(item.SourceId) is not null, $"scene item without a source: {item.SourceId}");
    }

    [Test]
    public static void ThePenOfTeachingStudioIsThePenOfMatsne()
    {
        var store = new StudioConfigStore(Folder());
        var old = StudioDefaults.CreateReady();
        old.Version = 14;
        old.ProfileName = old.SceneCollectionName = "Teaching Studio";
        old.FindSource(StudioDefaults.Annotations)!.Match = new WindowMatchRule
        {
            Executables = ["TeachingStudio.exe"],
            Patterns = [new WindowPattern { TitlePattern = "^Teaching\\ Studio\\ Ink$" }],
        };
        File.WriteAllText(store.ConfigPath, JsonSerializer.Serialize(old));
        var now = store.LoadOrCreate();
        var pen = now.FindSource(StudioDefaults.Annotations)!;
        Check.That(StudioDefaults.IsBuiltInInk(pen), "the pen is no longer known as the program's own");
        Check.That(!JsonSerializer.Serialize(pen).Contains("Teaching", StringComparison.Ordinal), "the pen still has the old name");
        Check.Equal("Teaching Studio", now.SceneCollectionName); // the scenes already made in OBS go on being used
        Check.That(File.Exists(store.ConfigPath + ".v14.bak"), "no copy of the old settings");
    }

    [Test]
    public static void MatsneTakesOverTheSettingsOfTeachingStudioOnce()
    {
        var appData = Folder();
        var old = Path.Combine(appData, "TeachingStudio");
        Directory.CreateDirectory(Path.Combine(old, "logs"));
        File.WriteAllText(Path.Combine(old, "studio.json"), "old");
        File.WriteAllText(Path.Combine(old, "obs-websocket.secret"), "secret");
        File.WriteAllText(Path.Combine(old, "logs", "log.txt"), "log");

        var folder = StudioConfigStore.DefaultFolder(appData);
        Check.Equal(Path.Combine(appData, "Matsne"), folder);
        Check.Equal("old", File.ReadAllText(Path.Combine(folder, "studio.json")));
        Check.That(File.Exists(Path.Combine(folder, "obs-websocket.secret")), "the saved password was left behind");
        Check.That(!Directory.Exists(Path.Combine(folder, "logs")), "old logs were copied");
        Check.That(File.Exists(Path.Combine(old, "studio.json")), "the old settings are gone");

        File.WriteAllText(Path.Combine(folder, "studio.json"), "new");
        StudioConfigStore.DefaultFolder(appData);
        Check.Equal("new", File.ReadAllText(Path.Combine(folder, "studio.json")));
        Check.Equal(Path.Combine(appData, "none", "Matsne"), StudioConfigStore.DefaultFolder(Path.Combine(appData, "none")));
    }

    [Test]
    public static void MatsneTakesOverTheSettingsOfShowBright()
    {
        // Someone who had both: what counts is the later one.
        var appData = Folder();
        foreach (var name in new[] { "TeachingStudio", "ShowBright" })
        {
            var folder = Path.Combine(appData, name);
            Directory.CreateDirectory(Path.Combine(folder, "pictures"));
            File.WriteAllText(Path.Combine(folder, "studio.json"), name);
            File.WriteAllText(Path.Combine(folder, "stream-twitch.secret"), name);
            File.WriteAllText(Path.Combine(folder, "pictures", "logo.png"), name);
        }
        var now = StudioConfigStore.DefaultFolder(appData);
        Check.Equal(Path.Combine(appData, "Matsne"), now);
        foreach (var file in new[] { "studio.json", "stream-twitch.secret", Path.Combine("pictures", "logo.png") }) Check.Equal("ShowBright", File.ReadAllText(Path.Combine(now, file)));
        Check.That(File.Exists(Path.Combine(appData, "ShowBright", "studio.json")), "the old settings are gone");
    }

    [Test]
    public static void ThePenOfShowBrightIsThePenOfMatsne()
    {
        var store = new StudioConfigStore(Folder());
        var old = StudioDefaults.CreateReady();
        old.Version = 16;
        old.ProfileName = "ShowBright";
        old.FindSource(StudioDefaults.Annotations)!.Match = new WindowMatchRule
        {
            Executables = ["ShowBright.exe"], Patterns = [new WindowPattern { TitlePattern = "^ShowBright\\ Ink$" }],
        };
        var scenes = old.Scenes.Count;
        File.WriteAllText(store.ConfigPath, JsonSerializer.Serialize(old));
        var now = store.LoadOrCreate();
        var pen = now.FindSource(StudioDefaults.Annotations)!;
        Check.That(StudioDefaults.IsBuiltInInk(pen) && !JsonSerializer.Serialize(pen).Contains("ShowBright", StringComparison.Ordinal), "the pen still has the old name");
        Check.Equal(scenes, now.Scenes.Count);
        Check.Equal("ShowBright", now.ProfileName, "the profile already made in OBS");
    }

    [Test]
    public static void RecordingsStayInOneFolder()
    {
        var videos = Folder();
        Check.Equal(Path.Combine(videos, "Matsne"), RecordingSettings.FolderNamed(videos, "Matsne", "Teaching Studio"));
        Directory.CreateDirectory(Path.Combine(videos, "Teaching Studio"));
        Check.Equal(Path.Combine(videos, "Teaching Studio"), RecordingSettings.FolderNamed(videos, "Matsne", "Teaching Studio"));
        Directory.CreateDirectory(Path.Combine(videos, "ShowBright"));
        Check.Equal(Path.Combine(videos, "ShowBright"), RecordingSettings.FolderNamed(videos, "Matsne", "ShowBright", "Teaching Studio"), "the later of two old folders");
        Directory.CreateDirectory(Path.Combine(videos, "Matsne"));
        Check.Equal(Path.Combine(videos, "Matsne"), RecordingSettings.FolderNamed(videos, "Matsne", "Teaching Studio"));
    }

    [Test]
    public static void DefaultHotkeysAreAllDifferent()
    {
        var c = StudioDefaults.CreateReady();
        var keys = c.Scenes.Select(s => s.Hotkey).Concat([c.CameraHotkey, c.DrawHotkey, c.ClearInkHotkey, c.ZoomHotkey, c.SpotlightHotkey,
            c.WhiteboardHotkey, c.BreakHotkey, c.RecordHotkey, c.SnapshotHotkey, c.NextPartHotkey, c.TimerHotkey, c.CompactHotkey]).Where(k => k.Length > 0).ToList();
        Check.Equal(keys.Count, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Test]
    public static void AStudioOfVersion13KeepsWhatItsTeacherChanged()
    {
        var store = new StudioConfigStore(Folder());
        var old = StudioDefaults.CreateReady();
        old.Version = 13;
        old.Tools.StudentLanguage = "";
        old.Tools.BreakTitle = "შესვენება";
        old.Tools.BreakNote = "ყავა!";
        old.FindSource(StudioDefaults.Code)!.Description = "words of an earlier version";
        old.FindSource(StudioDefaults.Code)!.ObsName = "My editor";
        old.Sources.Add(new SourceDefinition { Id = "own", ObsName = "Postman", Description = "added by the teacher" });
        old.Scenes[0].DisplayName = "Slides of today"; // so it stays on the panel
        old.Scenes[0].Hotkey = StudioDefaults.TimerHotkey; // given to a scene before the timer existed
        File.WriteAllText(store.ConfigPath, JsonSerializer.Serialize(old));
        var now = store.LoadOrCreate();
        Check.Equal(StudioDefaults.CurrentVersion, now.Version);
        Check.Equal("ka", now.Tools.StudentLanguage);
        Check.Equal("ყავა!", now.Tools.BreakNote);
        Check.Equal(StudioDefaults.CreateReady().FindSource(StudioDefaults.Code)!.Description, now.FindSource(StudioDefaults.Code)!.Description);
        Check.Equal("My editor", now.FindSource(StudioDefaults.Code)!.ObsName);
        Check.Equal("added by the teacher", now.FindSource("own")!.Description);
        Check.Equal(StudioDefaults.TimerHotkey, now.Scenes[0].Hotkey);
        Check.Equal("", now.TimerHotkey, "the timer took a key that was in use");
        Check.Equal(StudioDefaults.SnapshotHotkey, now.SnapshotHotkey);
        Check.That(File.Exists(store.ConfigPath + ".v13.bak"), "no copy of the old settings");
    }

    [Test]
    public static void UnreadableSettingsAreKeptAndReplaced()
    {
        var store = new StudioConfigStore(Folder());
        File.WriteAllText(store.ConfigPath, "{ \"Version\": ");
        Check.That(store.LoadOrCreate().Scenes.Count > 0, "no studio");
        Check.Equal(1, Directory.GetFiles(store.Folder, "studio.json.broken-*").Length);
    }

    [Test]
    public static void TheStudentsLanguageLeavesTheTeachersOwnWords()
    {
        var c = StudioDefaults.Create();
        StudioDefaults.SetStudentLanguage(c, StudentTexts.English);
        c.Tools.BreakOver = "Grab a seat";
        StudioDefaults.SetStudentLanguage(c, StudentTexts.For("de"));
        Check.Sequence(["Pause", "Weiter um {time}", "Grab a seat"], [c.Tools.BreakTitle, c.Tools.BreakNote, c.Tools.BreakOver]);
        Check.Equal("ka", StudentTexts.ForCountry("GE", "en").Code);
        Check.Equal("fr", StudentTexts.ForCountry("CH", "fr").Code);
        Check.Equal("en", StudentTexts.ForCountry(null, "ja").Code);
        foreach (var t in StudentTexts.All) Check.That(t.BreakNote.Contains("{time}"), $"{t.Language} does not say when the break ends");
    }

    [Test]
    public static void MissingWindowsAreNamedAsPeopleKnowThem()
    {
        var c = StudioDefaults.CreateReady();
        Check.Equal("Rider, Visual Studio Code, VSCodium or Visual Studio", c.FindSource(StudioDefaults.Code)!.Match.Programs());
        Check.Equal("SQL Server Management Studio or Azure Data Studio", c.FindSource(StudioDefaults.Database)!.Match.Programs());
    }

    [Test]
    public static void AReportHoldsLogsAndSettingsButNoPassword()
    {
        var store = new StudioConfigStore(Folder());
        var config = store.LoadOrCreate();
        config.Cards.Names = ["Private Name"];
        config.Lessons = [new() { Name = "Private Lesson" }];
        store.Save(config);
        new SecretStore(store.Folder).SavePassword("not-in-the-report");
        var log = new StudioLog(store.Folder);
        log.Write("Info", "line one\nline two");
        Check.That(File.ReadAllText(log.FileOf(DateTime.Now)).Contains("line one | line two"), "the log is missing");
        var zip = Path.Combine(store.Folder, "report.zip");
        log.SaveReport(zip, store, "Matsne 2");
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        Check.Sequence(["about.txt", $"logs/{DateTime.Now:yyyy-MM-dd}.log", "studio.json"], archive.Entries.Select(e => e.FullName).Order());
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var text = reader.ReadToEnd();
            Check.That(text.Length > 0 && !text.Contains("Private") && !text.Contains("not-in-the-report"), $"{entry.FullName} is empty or holds something private");
        }
    }

    [Test]
    public static void AnErrorThatComesAgainAndAgainDoesNotFillTheDisk()
    {
        var log = new StudioLog(Folder());
        var start = DateTime.Today.AddHours(12);
        string[] Lines() => File.ReadAllLines(log.FileOf(start));
        for (var i = 0; i < 3000; i++) log.Write("Error", i % 2 == 0 ? "One" : "Two", start.AddMilliseconds(i * 16));
        Check.Equal(2, Lines().Length);
        log.Write("Error", "One", start.AddSeconds(61));
        Check.That(Lines()[^1].EndsWith("One (the same 1499 more times since 12:00:00)"), Lines()[^1]);
        // What the user does is always written, however often.
        for (var i = 0; i < 5; i++) log.Write("Success", "Live: Game.", start.AddSeconds(62));
        Check.Equal(8, Lines().Length);
    }

    [Test]
    public static void MatsneCanBeFilmedWhenTheUserWantsIt() => PanelTests.InPanel(async (main, _) =>
    {
        await Task.Yield();
        var before = CaptureGuard.Enabled;
        var window = new SourceManagerWindow { DataContext = new SourceManagerViewModel(main), ShowActivated = false };
        window.Show();
        try
        {
            CaptureGuard.Hide(main.Studio.Config.HideControlPanelFromCapture);
            Check.That(Hidden(window), "it is not hidden at first");
            Save(show: true);
            Check.That(!Hidden(window) && !main.Studio.Config.HideControlPanelFromCapture, "it is still hidden from screenshots");
            // What is opened afterwards can be filmed too, and the check before a session reminds of it.
            var ready = new ReadyCheckViewModel(main);
            var check = new ReadyCheckWindow(ready) { ShowActivated = false };
            check.Show();
            Check.That(!Hidden(check), "a window opened later is hidden");
            var reminder = ready.Look().Single(i => i.Title == "Whole screen");
            Check.Equal("Warning", reminder.State);
            reminder.FixCommand!.Execute(null);
            Check.That(Hidden(window) && Hidden(check) && ready.Look().All(i => i.Title != "Whole screen"), "the reminder's button does not hide them");
            check.Close();
            Save(show: true);
            Save(show: false);
            Check.That(Hidden(window) && new StudioConfigStore(main.Studio.Store.Folder).LoadOrCreate().HideControlPanelFromCapture, "it can't be switched off again");
        }
        finally
        {
            window.Close();
            CaptureGuard.Enabled = before;
        }

        static bool Hidden(System.Windows.Window w) => Core.Windowing.WindowGeometry.HidesFromCapture(new System.Windows.Interop.WindowInteropHelper(w).Handle);

        void Save(bool show)
        {
            var settings = new SettingsWindow(main) { ShowActivated = false };
            settings.Show();
            ((SettingsViewModel)settings.DataContext).ShowInScreenshots = show;
            var save = Buttons(settings).Single(b => b.IsDefault);
            save.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check.That(!settings.IsVisible, "the settings are not saved");
        }

        static IEnumerable<System.Windows.Controls.Button> Buttons(System.Windows.DependencyObject parent)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is System.Windows.Controls.Button button) yield return button;
                foreach (var below in Buttons(child)) yield return below;
            }
        }
    });
}
