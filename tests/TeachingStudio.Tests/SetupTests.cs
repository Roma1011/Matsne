using System.IO;
using System.IO.Compression;
using TeachingStudio.Setup;

namespace TeachingStudio.Tests;

/// <summary>
/// Setup, in folders of its own under Temp. Never with <see cref="InstallOptions.Register"/>: the Installed apps entry of
/// a real installation on this computer must stay as it is.
/// </summary>
public static class SetupTests
{
    private sealed class Place
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TeachingStudio.Tests", Guid.NewGuid().ToString("N"));

        public Place()
        {
            foreach (var folder in new[] { Start, Desktop }) Directory.CreateDirectory(folder);
        }

        public string Start => Path.Combine(_root, "Start menu");
        public string Desktop => Path.Combine(_root, "Desktop");
        public string Old => Path.Combine(_root, "Programs", "TeachingStudio");
        public string New => Path.Combine(_root, "Programs", "ShowBright");
        public string Programs => Path.Combine(_root, "Programs");

        public InstallOptions Options(string folder, InstalledApp? previous = null) => new()
        {
            Folder = folder, StartMenuFolder = Start, DesktopFolder = Desktop, Register = false, SetupExePath = null, Previous = previous,
        };

        /// <summary>An installation as Setup 2.0 left it, with a file of the user's own in its folder.</summary>
        public InstalledApp TeachingStudio()
        {
            Directory.CreateDirectory(Path.Combine(Old, "sub"));
            foreach (var file in new[] { "TeachingStudio.exe", "TeachingStudio.Core.dll", @"sub\part.dll", "README.md", "TeachingStudioSetup.exe" })
                File.WriteAllText(Path.Combine(Old, file), "2.0");
            File.WriteAllLines(Path.Combine(Old, "setup-files.txt"),
                ["TeachingStudio.exe", "TeachingStudio.Core.dll", @"sub\part.dll", "README.md", "TeachingStudioSetup.exe", "setup-files.txt"]);
            File.WriteAllText(Path.Combine(Old, "my notes.txt"), "mine");
            foreach (var folder in new[] { Start, Desktop })
                ShellLink.Create(Path.Combine(folder, "Teaching Studio.lnk"), Path.Combine(Old, "TeachingStudio.exe"), Old, "");
            return new InstalledApp(Old, "2.0.0", Registered: false, OldName: true);
        }
    }

    private static Payload Files()
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in new[] { "ShowBright.exe", "ShowBright.Core.dll", "README.md" })
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write("2.1");
        stream.Position = 0;
        return Payload.Open(stream);
    }

    [Test]
    public static void ShowBrightReplacesAnInstalledTeachingStudio()
    {
        var place = new Place();
        var old = place.TeachingStudio();
        using var payload = Files();
        var outcome = SetupEngine.Install(place.Options(place.New, old), payload);
        Check.Equal(SetupResult.Done, outcome.Result);
        Check.That(File.Exists(Path.Combine(place.New, "ShowBright.exe")), "ShowBright is not installed");
        Check.That(File.Exists(Path.Combine(place.Desktop, "ShowBright.lnk")) && File.Exists(Path.Combine(place.Start, "ShowBright.lnk")), "a shortcut is missing");
        Check.That(!File.Exists(Path.Combine(place.Desktop, "Teaching Studio.lnk")) && !File.Exists(Path.Combine(place.Start, "Teaching Studio.lnk")), "an old shortcut is left");
        Check.Equal("my notes.txt", string.Join(",", Directory.EnumerateFileSystemEntries(place.Old).Select(Path.GetFileName)));
        Check.That(outcome.Backup is not null && File.Exists(Path.Combine(outcome.Backup, "TeachingStudio.exe")), "no backup of Teaching Studio");
    }

    [Test]
    public static void ShowBrightCanTakeTheFolderOfTeachingStudio()
    {
        var place = new Place();
        var old = place.TeachingStudio();
        Check.Equal<string?>(null, SetupEngine.CheckFolder(place.Old));
        using var payload = Files();
        var outcome = SetupEngine.Install(place.Options(place.Old, old), payload);
        Check.Equal(SetupResult.Done, outcome.Result);
        Check.Equal("README.md,ShowBright.Core.dll,ShowBright.exe,install-log.txt,my notes.txt,setup-files.txt",
            string.Join(",", Directory.EnumerateFileSystemEntries(place.Old).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
        Check.Equal("2.1", File.ReadAllText(Path.Combine(place.Old, "README.md")));
        Check.That(!File.Exists(Path.Combine(place.Desktop, "Teaching Studio.lnk")), "the old shortcut is left");

        // Removing ShowBright leaves only what Setup did not install.
        Check.Equal(SetupResult.Done, SetupEngine.Uninstall(place.Old, place.Options(place.Old), unregister: false).Result);
        Check.Equal("my notes.txt", string.Join(",", Directory.EnumerateFileSystemEntries(place.Old).Select(Path.GetFileName)));
        Check.That(!File.Exists(Path.Combine(place.Desktop, "ShowBright.lnk")), "the shortcut is left");
    }

    [Test]
    public static void AnInstallationBesideTeachingStudioLeavesItAlone()
    {
        var place = new Place();
        place.TeachingStudio();
        using var payload = Files();
        Check.Equal(SetupResult.Done, SetupEngine.Install(place.Options(place.New), payload).Result);
        Check.That(File.Exists(Path.Combine(place.Old, "TeachingStudio.exe")) && File.Exists(Path.Combine(place.Desktop, "Teaching Studio.lnk")), "Teaching Studio was changed");
        // The next version updates ShowBright in its own folder and backs it up.
        using var again = Files();
        var update = SetupEngine.Install(place.Options(place.New), again);
        Check.That(update.Backup is not null && File.Exists(Path.Combine(update.Backup, "ShowBright.exe")), "no backup of ShowBright");
    }
}
