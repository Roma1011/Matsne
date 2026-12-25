using System.IO;
using System.IO.Compression;
using Matsne.Setup;

namespace Matsne.Tests;

/// <summary>
/// Setup, in folders of its own under Temp. Never with <see cref="InstallOptions.Register"/>: the Installed apps entry of
/// a real installation on this computer must stay as it is.
/// </summary>
public static class SetupTests
{
    private sealed class Place
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "Matsne.Tests", Guid.NewGuid().ToString("N"));

        public Place()
        {
            foreach (var folder in new[] { Start, Desktop }) Directory.CreateDirectory(folder);
        }

        public string Start => Path.Combine(_root, "Start menu");
        public string Desktop => Path.Combine(_root, "Desktop");
        public string Old => Path.Combine(_root, "Programs", "TeachingStudio");
        public string New => Path.Combine(_root, "Programs", "Matsne");
        public string Before => Path.Combine(_root, "Programs", "ShowBright");
        public string Programs => Path.Combine(_root, "Programs");
        public string Camera => Path.Combine(_root, "win-dshow");

        /// <summary>OBS's camera with a picture of its own, as OBS or an update of it leaves it.</summary>
        public void CameraWith(string picture)
        {
            Directory.CreateDirectory(Camera);
            File.WriteAllText(Path.Combine(Camera, "placeholder.png"), picture);
        }

        public string CameraFiles => string.Join(",", Directory.EnumerateFiles(Camera).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        public InstallOptions Options(string folder, InstalledApp? previous = null) => new()
        {
            Folder = folder, StartMenuFolder = Start, DesktopFolder = Desktop, Register = false, Previous = previous,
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
            return new InstalledApp(Old, "2.0.0", Registered: false, Old: OldProduct.TeachingStudio);
        }

        /// <summary>An installation as Setup 2.11 left it.</summary>
        public InstalledApp ShowBright()
        {
            Directory.CreateDirectory(Before);
            string[] files = ["ShowBright.exe", "ShowBright.Cli.exe", "ShowBright.Core.dll", "coreclr.dll", "README.md", "ShowBrightSetup.exe", "setup-files.txt"];
            foreach (var file in files) File.WriteAllText(Path.Combine(Before, file), "2.11");
            File.WriteAllLines(Path.Combine(Before, "setup-files.txt"), files);
            foreach (var folder in new[] { Start, Desktop }) ShellLink.Create(Path.Combine(folder, "ShowBright.lnk"), Path.Combine(Before, "ShowBright.exe"), Before, "");
            return new InstalledApp(Before, "2.11.1", Registered: false, Old: OldProduct.ShowBright);
        }
    }

    private static Payload Files()
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in new[] { "Matsne.exe", "Matsne.Core.dll", "README.md" })
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write("2.1");
        stream.Position = 0;
        return Payload.Open(stream);
    }

    [Test]
    public static void MatsneReplacesAnInstalledTeachingStudio()
    {
        var place = new Place();
        var old = place.TeachingStudio();
        using var payload = Files();
        var outcome = SetupEngine.Install(place.Options(place.New, old), payload);
        Check.Equal(SetupResult.Done, outcome.Result);
        Check.That(File.Exists(Path.Combine(place.New, "Matsne.exe")), "Matsne is not installed");
        Check.That(File.Exists(Path.Combine(place.Desktop, "Matsne.lnk")) && File.Exists(Path.Combine(place.Start, "Matsne.lnk")), "a shortcut is missing");
        Check.That(!File.Exists(Path.Combine(place.Desktop, "Teaching Studio.lnk")) && !File.Exists(Path.Combine(place.Start, "Teaching Studio.lnk")), "an old shortcut is left");
        Check.Equal("my notes.txt", string.Join(",", Directory.EnumerateFileSystemEntries(place.Old).Select(Path.GetFileName)));
        Check.That(outcome.Backup is not null && File.Exists(Path.Combine(outcome.Backup, "TeachingStudio.exe")), "no backup of Teaching Studio");
    }

    [Test]
    public static void MatsneReplacesAnInstalledShowBright()
    {
        var place = new Place();
        var old = place.ShowBright();
        Check.Equal("ShowBright", old.Name);
        Check.Equal(place.Before, old.UpdateFolder, "a folder the user chose is kept");
        Check.Equal(Product.DefaultFolder, (old with { Folder = OldProduct.ShowBright.DefaultFolder }).UpdateFolder);
        Check.Equal("ShowBright,Teaching Studio", string.Join(",", OldProduct.All.Select(o => o.Name)));
        using var payload = Files();
        var outcome = SetupEngine.Install(place.Options(place.New, old), payload);
        Check.Equal(SetupResult.Done, outcome.Result);
        Check.That(File.Exists(Path.Combine(place.New, "Matsne.exe")) && !Directory.Exists(place.Before), "ShowBright is still there");
        foreach (var folder in new[] { place.Desktop, place.Start })
            Check.Equal("Matsne.lnk", string.Join(",", Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName)));
        Check.That(outcome.Backup is not null && File.Exists(Path.Combine(outcome.Backup, "ShowBright.exe")), "no backup of ShowBright");
    }

    [Test]
    public static void MatsneCanTakeTheFolderOfTeachingStudio()
    {
        var place = new Place();
        var old = place.TeachingStudio();
        Check.Equal<string?>(null, SetupEngine.CheckFolder(place.Old));
        using var payload = Files();
        var outcome = SetupEngine.Install(place.Options(place.Old, old), payload);
        Check.Equal(SetupResult.Done, outcome.Result);
        Check.Equal("Matsne.Core.dll,Matsne.exe,README.md,install-log.txt,my notes.txt,setup-files.txt",
            string.Join(",", Directory.EnumerateFileSystemEntries(place.Old).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
        Check.Equal("2.1", File.ReadAllText(Path.Combine(place.Old, "README.md")));
        Check.That(!File.Exists(Path.Combine(place.Desktop, "Teaching Studio.lnk")), "the old shortcut is left");

        // Removing Matsne leaves only what Setup did not install.
        Check.Equal(SetupResult.Done, SetupEngine.Uninstall(place.Old, place.Options(place.Old), unregister: false).Result);
        Check.Equal("my notes.txt", string.Join(",", Directory.EnumerateFileSystemEntries(place.Old).Select(Path.GetFileName)));
        Check.That(!File.Exists(Path.Combine(place.Desktop, "Matsne.lnk")), "the shortcut is left");
    }

    [Test]
    public static void OnlyWhatIsNewSinceTheInstalledVersionIsNews()
    {
        Check.Equal(0, Product.NewsSince("99.0.0").Count);
        // 2.10 is newer than 2.9, though not in the alphabet.
        Check.Equal(0, Product.NewsSince("2.13.1").Count);
        Check.Equal(1, Product.NewsSince("2.13.0").Count);
        Check.Equal(2, Product.NewsSince("2.12.1").Count);
        Check.Equal(3, Product.NewsSince("2.11.1").Count);
        Check.Equal(3, Product.NewsSince("2.10.0").Count);
        Check.That(Product.NewsSince("2.9.0") is [var one, _, _] && one.StartsWith("Setup changes", StringComparison.Ordinal), "from 2.9.0");
        Check.Equal(3, Product.NewsSince("2.8.0").Count);
        Check.Equal(3, Product.NewsSince("1.4.0").Count, "more than fits");
        Check.Equal(3, Product.NewsSince("").Count, "a version that can't be read");
    }

    [Test]
    public static void OfTheLargeBackupsOnlyTheNewestStays()
    {
        var place = new Place();
        void Folder(string name, params string[] files)
        {
            Directory.CreateDirectory(Path.Combine(place.Programs, name));
            foreach (var file in files) File.WriteAllText(Path.Combine(place.Programs, name, file), "old");
        }
        Folder("Matsne", "Matsne.exe", "coreclr.dll", "setup-files.txt");
        Folder("Matsne.backup-2.8.0-20270101-101010", "Matsne.exe", "coreclr.dll", "setup-files.txt");
        Folder("Matsne.backup-2.7.1-20261226-101010", "Matsne.exe", "setup-files.txt"); // small, from before .NET came with it
        Folder("Matsne.backup-mine", "coreclr.dll", "my notes.txt");                          // not made by Setup
        Folder("Matsne 2.backup-2.8.0-20270101-101010", "Matsne.exe", "coreclr.dll", "setup-files.txt"); // of another installation

        Check.That(WindowsBuild.Current == Environment.OSVersion.Version.Build && SetupEngine.WindowsProblem is null, $"Windows build {WindowsBuild.Current}");
        using var payload = Files();
        var outcome = SetupEngine.Install(place.Options(place.New), payload);
        Check.Equal(SetupResult.Done, outcome.Result);
        Check.Sequence(
            new[] { "Matsne", "Matsne 2.backup-2.8.0-20270101-101010", "Matsne.backup-2.7.1-20261226-101010", "Matsne.backup-mine", Path.GetFileName(outcome.Backup!) }.Order(StringComparer.Ordinal),
            Directory.GetDirectories(place.Programs).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
        Check.That(File.Exists(Path.Combine(outcome.Backup!, "coreclr.dll")), "the new backup is not complete");
    }

    [Test]
    public static void AnInstallationBesideTeachingStudioLeavesItAlone()
    {
        var place = new Place();
        place.TeachingStudio();
        using var payload = Files();
        Check.Equal(SetupResult.Done, SetupEngine.Install(place.Options(place.New), payload).Result);
        Check.That(File.Exists(Path.Combine(place.Old, "TeachingStudio.exe")) && File.Exists(Path.Combine(place.Desktop, "Teaching Studio.lnk")), "Teaching Studio was changed");
        // The next version updates Matsne in its own folder and backs it up.
        using var again = Files();
        var update = SetupEngine.Install(place.Options(place.New), again);
        Check.That(update.Backup is not null && File.Exists(Path.Combine(update.Backup, "Matsne.exe")), "no backup of Matsne");
    }

    [Test]
    public static void TheVirtualCameraShowsMatsneUntilMatsneIsRemoved()
    {
        var place = new Place();
        var options = place.Options(place.New);
        (options.VirtualCameraFolder, options.CameraPicture) = (place.Camera, CameraPicture.Matsne);
        string Read(string name) => File.ReadAllText(Path.Combine(place.Camera, name));
        void Change()
        {
            Check.Equal<string?>(null, VirtualCameraPicture.Change(CameraPicture.Matsne, place.Camera, mayAsk: false));
            Check.That(VirtualCameraPicture.Shows(CameraPicture.Matsne, place.Camera) && !VirtualCameraPicture.Shows(CameraPicture.Original, place.Camera), "not Matsne's picture");
        }

        place.CameraWith("OBS 32");
        Check.That(VirtualCameraPicture.Shows(CameraPicture.Original, place.Camera), "not OBS's picture");
        using (var payload = Files())
        {
            var outcome = SetupEngine.Install(options, payload);
            Check.Equal(SetupResult.Done, outcome.Result);
            Check.Equal<string?>(null, outcome.CameraProblem);
        }
        Check.Equal("OBS 32", Read("placeholder-obs.png"));
        using (var picture = File.OpenRead(Path.Combine(place.Camera, "placeholder.png")))
        {
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(picture);
            Check.Equal((1920, 1080), (frame.PixelWidth, frame.PixelHeight), "the camera needs a picture of this size");
        }
        Change(); // an update of Matsne does not take its own picture for OBS's
        Check.Equal("OBS 32", Read("placeholder-obs.png"));
        place.CameraWith("OBS 33"); // an update of OBS brings its logo back
        Change();
        Check.Equal("OBS 33", Read("placeholder-obs.png"));

        Check.Equal<string?>(null, SetupEngine.Uninstall(place.New, options, unregister: false).CameraProblem);
        Check.Equal("placeholder.png", place.CameraFiles);
        Check.Equal("OBS 33", Read("placeholder.png"));
    }

    [Test]
    public static void ThePictureOfTheVirtualCameraChangesOnlyByTheBox()
    {
        var place = new Place();
        string Picture() => File.ReadAllText(Path.Combine(place.Camera, "placeholder.png"));
        var installed = 0;
        void Install(CameraChoice box)
        {
            // Each into a folder of its own: two backups of one folder in the same second would have the same name.
            var options = place.Options($"{place.New} {++installed}");
            (options.VirtualCameraFolder, options.CameraPicture) = (box.Folder, box.Change);
            using var payload = Files();
            var outcome = SetupEngine.Install(options, payload);
            Check.Equal((SetupResult.Done, (string?)null), (outcome.Result, outcome.CameraProblem));
        }

        Check.Equal<CameraPicture?>(null, new CameraChoice(null).Change, "without OBS's camera");

        // Someone who has OBS and only clicks through: the box is not ticked, and OBS stays as it is.
        place.CameraWith("OBS 32");
        var box = new CameraChoice(place.Camera);
        Check.That(!box.WantsMatsne && box.Change is null, "ticked at first");
        Install(box);
        Check.Equal(("placeholder.png", "OBS 32"), (place.CameraFiles, Picture()));

        // Ticked, and unticked again before Install: nothing to do.
        box.WantsMatsne = true;
        Check.Equal<CameraPicture?>(CameraPicture.Matsne, box.Change);
        box.WantsMatsne = false;
        Check.Equal<CameraPicture?>(null, box.Change);

        box.WantsMatsne = true;
        Install(box);
        Check.That(VirtualCameraPicture.Shows(CameraPicture.Matsne, place.Camera), "ticked, but not Matsne's picture");

        // The next Setup shows the box ticked. Left ticked, the bird stays; unticked, OBS's logo comes back.
        box = new CameraChoice(place.Camera);
        Check.That(box.WantsMatsne && box.Change is null, "the bird is there, but the box is not ticked");
        Install(box);
        Check.That(VirtualCameraPicture.Shows(CameraPicture.Matsne, place.Camera), "the bird went away by itself");
        box.WantsMatsne = false;
        Install(box);
        Check.Equal(("placeholder.png", "OBS 32"), (place.CameraFiles, Picture()));
    }

    [Test]
    public static void WithoutPermissionMatsneIsInstalledAndThePictureStaysAsItWas()
    {
        var place = new Place();
        place.CameraWith("OBS 32");
        var picture = new FileInfo(Path.Combine(place.Camera, "placeholder.png")) { IsReadOnly = true };
        var options = place.Options(place.New);
        (options.VirtualCameraFolder, options.CameraPicture, options.MayAsk) = (place.Camera, CameraPicture.Matsne, false);
        using var payload = Files();
        var outcome = SetupEngine.Install(options, payload);
        Check.Equal(SetupResult.Done, outcome.Result);
        Check.That(outcome.CameraProblem is not null && File.Exists(Path.Combine(place.New, "Matsne.exe")), "the problem is not told, or Matsne is missing");
        Check.Equal("OBS 32", File.ReadAllText(picture.FullName));
        // OBS's camera has its own picture, so there is nothing to put back.
        Check.Equal<string?>(null, SetupEngine.Uninstall(place.New, options, unregister: false).CameraProblem);
        Check.That(!VirtualCameraPicture.Shows(CameraPicture.Original, null) && !VirtualCameraPicture.Shows(CameraPicture.Matsne, Path.Combine(place.Programs, "nothing")), "a camera that is not there");
    }
}
