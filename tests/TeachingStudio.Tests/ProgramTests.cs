using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using TeachingStudio.App.ViewModels;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Setup;

namespace TeachingStudio.Tests;

/// <summary>Programs that are put on the panel by their path, while they are not open.</summary>
public static class ProgramTests
{
    [Test]
    public static void APathIsTakenTheWayWindowsCopiesIt()
    {
        var folder = Directory.CreateTempSubdirectory("ts-path").FullName;
        try
        {
            string File_(string name, string text = "")
            {
                var path = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
                return path;
            }
            var player = File_("My Player.exe");
            Check.Equal(new ProgramFile(player, "My Player"), ProgramFile.Read(player));
            Check.Equal(player, ProgramFile.Read($"  \"{player}\" ").Path, "with the quotes of Copy as path");
            Check.Equal(new ProgramFile(player, "My Player", "--page 2"), ProgramFile.Read($"\"{player}\" --page 2"));
            Environment.SetEnvironmentVariable("TS_FOLDER", folder);
            Check.Equal(player, ProgramFile.Read(@"%TS_FOLDER%\My Player.exe").Path);
            Check.That(ProgramFile.LooksComplete($"\"{player}\"") && !ProgramFile.LooksComplete(folder) && !ProgramFile.LooksComplete("player.exe"), "when to look for the file");

            ShellLink.Create(Path.Combine(folder, "Music - Shortcut.lnk"), player, folder, "");
            Check.Equal(new ProgramFile(player, "Music", null, folder), ProgramFile.Read(Path.Combine(folder, "Music - Shortcut.lnk")));
            ShellLink.Create(Path.Combine(folder, "Letter.lnk"), File_("Letter.docx"), folder, "");
            ShellLink.Create(Path.Combine(folder, "Gone.lnk"), Path.Combine(folder, "gone.exe"), folder, "");

            foreach (var (typed, why) in new[]
            {
                ("", "Give the path"), ("player.exe", "whole path"), (folder, "folder"), (Path.Combine(folder, "none.exe"), "no file at"),
                (File_("notes.txt"), "not a program"), (Path.Combine(folder, "Letter.lnk"), "Open Letter yourself"), (Path.Combine(folder, "Gone.lnk"), "no file any more"),
                (File_("obs64.exe"), "can't be shown"), (File_("ShowBright.exe"), "can't be shown"), (File_("Zoom.exe"), "video calls"),
            })
            {
                var said = "";
                try { ProgramFile.Read(typed); }
                catch (InvalidOperationException e) { said = e.Message; }
                Check.That(said.Contains(why, StringComparison.OrdinalIgnoreCase), $"“{typed}”: {said}");
            }

            // Which windows are its own: a launcher starts what lies in its folder, but in Downloads nothing belongs together.
            var launcher = ProgramFile.Read(File_(@"Chat\Update.exe"));
            Check.That(launcher.CanHaveOpened("Chat.exe", Path.Combine(folder, @"Chat\app-1.0\Chat.exe")), "the program of a launcher");
            Check.That(!launcher.CanHaveOpened("My Player.exe", player), "a program of another folder");
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var calc = new ProgramFile(Path.Combine(windows, @"System32\calc.exe"), "Calculator");
            Check.That(calc.IsPartOfWindows && !calc.CanHaveOpened("mspaint.exe", Path.Combine(windows, @"System32\mspaint.exe")), "everything in System32 belongs together");
            Check.That(new ProgramFile(Path.Combine(windows, @"System32\cmd.exe"), "cmd").CanHaveOpened("WindowsTerminal.exe", @"C:\x\WindowsTerminal.exe"), "a console program has no terminal");
            Check.That(!calc.CanHaveOpened("WindowsTerminal.exe", @"C:\x\WindowsTerminal.exe"), "calc has a terminal");
            var page = new ProgramFile(@"C:\Browser\browser.exe", "Radio", "--app=radio");
            Check.That(!page.IsItself("browser.exe") && new ProgramFile(@"C:\Browser\browser.exe", "Browser").IsItself("Browser.exe"), "one page is any window of the browser");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public static void AClosedProgramIsAddedByItsPathAndOpenedWhenItIsShown() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var program = new TestProgram(main, "Lime|#00FF00|frame");
        using var red = new TestWindow("Red window", Colors.Red);
        await SceneTests.AddWindowAsync(main, "First", red);
        await ShowAsync(main, "First");

        var add = new AddSceneViewModel(main, open: () => []);
        add.Enter(SceneType.Window);
        Check.That(add.IsEmpty, "a window is there");
        add.ProgramPath = Path.Combine(folder, "none.exe");
        Check.That(add.Problem!.Contains("no file at") && add.Choices.Count == 0, "a wrong path is taken");
        add.ProgramPath = $"\"{program.File}\"";
        Check.That(add.Problem is null && !add.IsEmpty && add.Choices.Single() is { IsChosen: true }, "the program is not chosen: " + add.Problem);
        Check.That(add.Name.Length > 0, "it has no name");
        add.Name = "Editor";
        await SceneTests.DoneAsync(add);
        Check.Equal((0, "First"), (program.Starts, main.LiveName), "adding opens it");
        var tile = main.Scenes.Single(s => s.DisplayName == "Editor");
        Check.That(tile.ShowsKindIcon && !tile.ShowsProgramIcon, "a program without an icon has nothing on its card");
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Check.That(TeachingStudio.App.Services.WindowPictures.IconOf(explorer) is { Width: > 0 }, "the icon of a program can't be read");

        tile.SwitchCommand.Execute(tile.Key);
        await SceneTests.Until(() => tile.IsOpening, "the card does not say that it is opening");
        Check.Equal("First", main.LiveName, "viewers get an empty picture while it opens");
        tile.SwitchCommand.Execute(tile.Key); // impatient
        await SceneTests.Until(() => main.LiveName == "Editor", "it does not go live", seconds: 30);
        Check.Equal((1, false), (program.Starts, tile.IsOpening));
        await Task.Delay(900);
        Check.Equal(Colors.Lime, await SceneTests.ColorAsync(main, folder, 960, 700));

        // Closed and shown again, it is opened again, also after a restart.
        await ShowAsync(main, "First");
        program.Close();
        await main.SyncAsync();
        Check.Equal(program.File, new StudioConfigStore(folder).LoadOrCreate().Sources.Single(s => s.Program is not null).Program!.Path);
        tile.SwitchCommand.Execute(tile.Key);
        await SceneTests.Until(() => main.LiveName == "Editor", "it is not opened a second time", seconds: 30);
        Check.Equal(2, program.Starts);

        // It is open now: it is shown at once, not started.
        await ShowAsync(main, "First");
        await ShowAsync(main, "Editor");
        Check.Equal(2, program.Starts);
    });

    [Test]
    public static void SomethingElseCanBeChosenWhileAProgramOpens() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var program = new TestProgram(main, "Lime|#00FF00|frame|1500");
        using var red = new TestWindow("Red window", Colors.Red);
        await SceneTests.AddWindowAsync(main, "First", red);
        var tile = await AddProgramAsync(main, "Slow", program.File);
        tile.SwitchCommand.Execute(tile.Key);
        await SceneTests.Until(() => tile.IsOpening && program.Starts == 1, "it is not started");
        await ShowAsync(main, "First");
        Check.That(!tile.IsOpening, "the card still says that it is opening");
        await SceneTests.Until(() => main.Studio.WindowNow(main.Studio.PartsOf(tile.Scene)[0]) is not null, "its window is not found by itself", seconds: 20);
        await Task.Delay(1000);
        Check.Equal("First", main.LiveName, "a program that was given up goes live");
        await ShowAsync(main, "Slow");
        Check.Equal((1, Colors.Lime), (program.Starts, await SceneTests.ColorAsync(main, folder, 960, 700)));
    });

    [Test]
    public static void ASplashScreenIsNotShown() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var program = new TestProgram(main, "Main window|#00FF00|frame|0|1500");
        var tile = await AddProgramAsync(main, "Big one", program.File);
        tile.SwitchCommand.Execute(tile.Key);
        await SceneTests.Until(() => main.LiveName == "Big one", "it does not go live", seconds: 30);
        await Task.Delay(900);
        Check.Equal("Main window", main.Studio.WindowNow(main.Studio.PartsOf(tile.Scene)[0])?.Title);
        Check.Equal(Colors.Lime, await SceneTests.ColorAsync(main, folder, 960, 700));
    });

    [Test]
    public static void TheUserIsAskedWhenNoWindowComes() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var program = new TestProgram(main, "Lime|#00FF00|frame");
        SceneDefinition? asked = null;
        var said = "";
        main.AddSceneRequested += scene =>
        {
            asked = scene;
            said = new AddSceneViewModel(main, scene, () => []).Problem ?? "";
        };
        var tile = await AddProgramAsync(main, "Quiet", program.File);
        var (wait, gone) = (StudioController.OpeningWait, StudioController.GoneWait);
        StudioController.GoneWait = TimeSpan.FromSeconds(1);
        try
        {
            main.Studio.StartProgram = _ => null; // it ends at once
            tile.SwitchCommand.Execute(tile.Key);
            await SceneTests.Until(() => asked == tile.Scene, "nobody is asked for a window", seconds: 10);
            Check.That(!tile.IsOpening && main.IsNothingLive, "it is still opening");
            Check.That(said.Contains("found no window"), "nobody says why: " + said);
        }
        finally { (StudioController.OpeningWait, StudioController.GoneWait) = (wait, gone); }

        // The page for the change has the program chosen, and its path to correct.
        var edit = new AddSceneViewModel(main, tile.Scene, () => []);
        Check.Equal((program.File, true), (edit.ProgramPath, edit.Choices.Single().IsChosen));
        edit.Name = "Still quiet";
        await SceneTests.DoneAsync(edit);
        Check.Equal(program.File, main.Studio.Config.Sources.Single(s => s.OneWindow).Program!.Path, "a new name changes the program");

        // Its file is gone: that is said, and another one can be given.
        asked = null;
        main.Studio.StartProgram = file => file.Start();
        tile = main.Scenes.Single();
        tile.Scene.Items.Where(i => main.Studio.Config.FindSource(i.SourceId)?.Program is not null).ToList()
            .ForEach(i => main.Studio.Config.FindSource(i.SourceId)!.Program = new ProgramFile(Path.Combine(folder, "gone.exe"), "Gone"));
        tile.SwitchCommand.Execute(tile.Key);
        await SceneTests.Until(() => asked == tile.Scene, "nobody is asked for another file");
        Check.That(main.ErrorText!.Contains("no longer at") && said == main.ErrorText, main.ErrorText);
        main.DismissErrorCommand.Execute(null);
    });

    [Test]
    public static void TwoClosedProgramsOpenSideBySide() => PanelTests.InPanel(null, async (main, folder) =>
    {
        using var lime = new TestProgram(main, "Lime|#00FF00|frame");
        using var blue = new TestProgram(main, "Blue|#0000FF|frame");
        var add = new AddSceneViewModel(main, open: () => []);
        add.Enter(SceneType.Split);
        add.ProgramPath = lime.File;
        Check.That(add.IsRightActive && !add.ConfirmCommand.CanExecute(null), "the right half is next");
        add.ProgramPath = blue.File;
        Check.Sequence([lime.File, blue.File], add.Choices.Where(c => c.Program is not null).OrderBy(c => c.Mark).Select(c => c.Program!.Path));
        add.Name = "Both";
        await SceneTests.DoneAsync(add);
        var tile = main.Scenes.Single();
        TestProgram.Start(main, lime, blue);
        tile.SwitchCommand.Execute(tile.Key);
        await SceneTests.Until(() => main.LiveName == "Both", "they do not go live", seconds: 40);
        await Task.Delay(900);
        Check.Equal((Colors.Lime, Colors.Blue), (await SceneTests.ColorAsync(main, folder, 480, 560), await SceneTests.ColorAsync(main, folder, 1440, 560)));

        // A second scene with one of them reads the same window.
        await AddProgramAsync(main, "Only blue", blue.File);
        Check.Equal(2, main.Studio.Config.Sources.Count(s => s.Program is not null), "one program has two sources");
        await ShowAsync(main, "Only blue");
        Check.Equal(Colors.Blue, await SceneTests.ColorAsync(main, folder, 960, 700));
        Check.Equal((1, 1), (lime.Starts, blue.Starts));
    });

    // ------------------------------------------------------------------

    private static async Task<SceneTileViewModel> AddProgramAsync(MainViewModel main, string name, string file)
    {
        var add = new AddSceneViewModel(main, open: () => []) { AskForProgram = () => file };
        add.Enter(SceneType.Window);
        add.BrowseProgramCommand.Execute(null);
        add.Name = name;
        await SceneTests.DoneAsync(add);
        return main.Scenes.Single(s => s.DisplayName == name);
    }

    private static async Task ShowAsync(MainViewModel main, string name)
    {
        var tile = main.Scenes.Single(s => s.DisplayName == name);
        tile.SwitchCommand.Execute(tile.Key);
        await SceneTests.Until(() => main.LiveName == name, $"“{name}” does not go live");
        await Task.Delay(900);
    }
}

/// <summary>
/// A program of its own that opens a window: this test program under another name. What it plays is told by a variable:
/// title|colour|frame or none|milliseconds until the window comes|milliseconds of a splash screen before it.
/// </summary>
internal sealed class TestProgram : IDisposable
{
    public const string Variable = "TS_TEST_PROGRAM";
    private const string Prefix = "TestProgram-";
    private readonly string _play;
    private readonly List<int> _started = [];

    /// <param name="main">The panel that starts it; null when the test does, with <see cref="StartNow"/>.</param>
    /// <param name="play">What it does.</param>
    public TestProgram(MainViewModel? main, string play)
    {
        _play = play;
        File = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!, $"{Prefix}{Guid.NewGuid().ToString("N")[..6]}.exe");
        var image = System.IO.File.ReadAllBytes(Environment.ProcessPath!);
        // The tests are a console program, and Windows would give it a terminal; this one has only its window.
        const int PeHeaderAt = 0x3C, SubsystemAt = 0x5C;
        image[BitConverter.ToInt32(image, PeHeaderAt) + SubsystemAt] = 2;
        System.IO.File.WriteAllBytes(File, image);
        if (main is not null) Start(main, this);
    }

    /// <summary>A program without a window that plays a very quiet tone.</summary>
    public static TestProgram WithTone(int hertz)
    {
        var program = new TestProgram(null, "tone|" + hertz);
        program.StartNow();
        return program;
    }

    private void StartNow()
    {
        var start = new ProcessStartInfo(File) { UseShellExecute = false, Environment = { [Variable] = _play } };
        using var process = Process.Start(start)!;
        _started.Add(process.Id);
    }

    public string File { get; }
    public int Starts => _started.Count;

    /// <summary>The panel starts these; each one gets its part.</summary>
    public static void Start(MainViewModel main, params TestProgram[] programs) => main.Studio.StartProgram = file =>
    {
        var program = programs.Single(p => p.File == file.Path);
        Environment.SetEnvironmentVariable(Variable, program._play);
        try
        {
            var id = file.Start();
            program._started.Add(id ?? 0);
            return id;
        }
        finally { Environment.SetEnvironmentVariable(Variable, null); }
    };

    public void Close()
    {
        foreach (var id in _started)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                if (!process.ProcessName.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                process.Kill();
                process.WaitForExit(5000);
            }
            catch (ArgumentException) { /* it is closed */ }
        }
    }

    public void Dispose()
    {
        Close();
        for (var i = 0; i < 20; i++)
        {
            try { System.IO.File.Delete(File); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }

    public static bool IsMe => Path.GetFileName(Environment.ProcessPath)!.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>The other side: this process is the program.</summary>
    public static int Run(string play)
    {
        var parts = play.Split('|');
        if (parts[0] == "tone") return PlayTone(int.Parse(parts[1]));
        int Number(int at) => parts.Length > at ? int.Parse(parts[at]) : 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            await Task.Delay(Number(3));
            if (Number(4) is > 0 and var splash)
            {
                using (new TestWindow("Loading", Colors.Red)) await Task.Delay(splash);
                await Task.Delay(300);
            }
            _ = new TestWindow(parts[0], (Color)ColorConverter.ConvertFromString(parts[1]), frame: parts[2] == "frame");
            await Task.Delay(TimeSpan.FromMinutes(2)); // never left behind
            app.Shutdown();
        };
        return app.Run();
    }

    /// <summary>One second that repeats, 40 dB below full.</summary>
    private static int PlayTone(int hertz)
    {
        const int rate = 48000;
        using var wave = new MemoryStream();
        using var write = new BinaryWriter(wave);
        write.Write("RIFF"u8); write.Write(36 + rate * 2); write.Write("WAVEfmt "u8); write.Write(16);
        write.Write((short)1); write.Write((short)1); write.Write(rate); write.Write(rate * 2); write.Write((short)2); write.Write((short)16);
        write.Write("data"u8); write.Write(rate * 2);
        for (var i = 0; i < rate; i++) write.Write((short)(327 * Math.Sin(2 * Math.PI * hertz * i / rate)));
        var bytes = wave.ToArray();
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        const uint async = 1, memory = 4, loop = 8;
        PlaySound(pinned.AddrOfPinnedObject(), 0, async | memory | loop);
        Thread.Sleep(TimeSpan.FromMinutes(1)); // never left behind
        return 0;
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")] private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
}
