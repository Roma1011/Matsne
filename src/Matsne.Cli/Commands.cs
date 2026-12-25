using System.Text;
using Matsne.Core.Obs;
using Matsne.Core.Studio;

namespace Matsne.Cli;

/// <summary>Every command by its name, and the method that carries it out. A new one is a line in a table and a method.</summary>
internal static class Commands
{
    /// <param name="studio">The studio with the user's settings.</param>
    /// <param name="args">What follows the name of the command.</param>
    private delegate Task Command(StudioController studio, string[] args);

    private static readonly Dictionary<string, Command> WithoutObs = new()
    {
        ["windows"] = ListWindowsAsync,
        ["password"] = SavePasswordAsync,
    };

    private static readonly Dictionary<string, Command> InObs = new()
    {
        ["status"] = PrintStatusAsync,
        ["setup"] = SetUpAsync,
        ["sync"] = SyncAsync,
        ["scene"] = ShowSceneAsync,
        ["layout"] = ChangeLayoutAsync,
        ["projector"] = OpenProjectorAsync,
        ["fit"] = FitWindowAsync,
        ["browser"] = StartBrowserAsync,
        ["camera"] = ChooseCameraAsync,
        ["scene-camera"] = SwitchSceneCameraAsync,
        ["blur"] = BlurAsync,
        ["mirror"] = MirrorAsync,
        ["snapshot"] = SaveSnapshotAsync,
    };

    /// <summary>The names of all commands, for tests.</summary>
    internal static IEnumerable<string> Names => WithoutObs.Keys.Concat(InObs.Keys);

    /// <returns>The exit code: 0 when it is done, 2 when there is no such command or it can't work with these settings.</returns>
    public static async Task<int> RunAsync(StudioController studio, string name, string[] args)
    {
        if (WithoutObs.TryGetValue(name, out var command))
        {
            await command(studio, args);
            return 0;
        }
        if (!InObs.TryGetValue(name, out command))
        {
            Console.Error.WriteLine($"Unknown command '{name}'.");
            Help.Print();
            return 2;
        }
        // With the built-in engine the control panel builds the viewers' picture itself, and switching OBS's scenes
        // from here would change nothing viewers see.
        if (studio.Config.Engine == OutputEngine.BuiltIn)
        {
            Console.Error.WriteLine($"“{name}” drives OBS, but Matsne builds the viewers' picture itself (built-in engine). " +
                                    "Use the control panel and its hotkeys, or switch to OBS in Settings → What builds the viewers' picture.");
            return 2;
        }
        await ConnectAsync(studio);
        await command(studio, args);
        return 0;
    }

    private static async Task ConnectAsync(StudioController studio)
    {
        if (ObsConfigFiles.ReadWebSocketConfig() is { ServerEnabled: false })
            Console.WriteLine("Note: OBS reports its WebSocket server as disabled (Tools → WebSocket Server Settings).");
        await studio.ConnectAsync();
        Console.WriteLine($"Connected: OBS {studio.Client.ObsVersion}, obs-websocket {studio.Client.WebSocketVersion}");
    }

    // ------------------------------------------------------------------ without OBS

    private static Task ListWindowsAsync(StudioController studio, string[] args)
    {
        foreach (var w in studio.Windows.GetWindows())
            Console.WriteLine($"{w.ExeName,-22} {w.ClassName,-28} {w.ClientWidth,5}x{w.ClientHeight,-5} {(w.IsMinimized ? "[min] " : "")}{w.Title}");
        return Task.CompletedTask;
    }

    private static Task SavePasswordAsync(StudioController studio, string[] args)
    {
        if (args is ["--from-obs", ..])
        {
            var obs = ObsConfigFiles.ReadWebSocketConfig() ?? throw new InvalidOperationException("OBS WebSocket settings not found.");
            studio.Secrets.SavePassword(obs.Password);
            Console.WriteLine("Saved the password from OBS's WebSocket settings (encrypted for this Windows user).");
        }
        else
        {
            Console.Write("OBS WebSocket password: ");
            studio.Secrets.SavePassword(ReadSecret());
            Console.WriteLine("Saved (encrypted for this Windows user).");
        }
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ the studio in OBS

    private static async Task PrintStatusAsync(StudioController studio, string[] args)
    {
        var (profile, _) = await studio.Api.GetProfileListAsync();
        var v = await studio.Api.GetVideoSettingsAsync();
        var scale = await studio.Api.GetProfileParameterAsync("Video", "ScaleType");
        Console.WriteLine($"Profile: {profile} · Scene collection: {studio.CurrentSceneCollection}");
        Console.WriteLine($"Video: base {v.BaseWidth}x{v.BaseHeight}, output {v.OutputWidth}x{v.OutputHeight}, " +
                          $"{v.FpsNumerator}/{v.FpsDenominator} fps, downscale {scale}");
        var scenes = await studio.Api.GetSceneListAsync();
        Console.WriteLine($"Program scene: {scenes.CurrentProgramScene}");
        Console.WriteLine("Scenes: " + string.Join(", ", scenes.Scenes));
        Console.WriteLine("Sources:");
        PrintSources(await studio.SyncAsync());
        var projectors = studio.FindProjectorWindows();
        Console.WriteLine(projectors.Count == 0
            ? "Audience output: no program projector open"
            : "Audience output: " + string.Join(", ", projectors.Select(p => $"\"{p.Title}\" {p.ClientWidth}x{p.ClientHeight}")));
    }

    private static async Task SetUpAsync(StudioController studio, string[] args)
    {
        await studio.ProvisionAsync(new Progress<string>(m => Console.WriteLine("  " + m)));
        await Task.Delay(300);
        await PrintStatusAsync(studio, args);
    }

    private static async Task SyncAsync(StudioController studio, string[] args)
    {
        var (force, watch) = (args.Contains("--force"), args.Contains("--watch"));
        PrintSources(await studio.SyncAsync(force));
        while (watch)
        {
            await Task.Delay(2000);
            PrintSources(await studio.SyncAsync(force));
        }
    }

    private static async Task ShowSceneAsync(StudioController studio, string[] args)
    {
        var scene = Arg(args, 0, "scene key or name");
        await studio.SyncAsync();
        await studio.SwitchSceneAsync(scene);
        Console.WriteLine($"Program scene: {scene}");
    }

    private static async Task ChangeLayoutAsync(StudioController studio, string[] args)
    {
        await studio.SetVariantAsync(Arg(args, 0, "scene key"), Arg(args, 1, "layout name"));
        Console.WriteLine("Layout changed.");
    }

    private static async Task OpenProjectorAsync(StudioController studio, string[] args) =>
        Console.WriteLine(args is ["snap", ..] ? await studio.SnapProjectorAsync() : await studio.OpenProjectorAsync());

    private static async Task FitWindowAsync(StudioController studio, string[] args)
    {
        var source = Arg(args, 0, "source id");
        await studio.SyncAsync();
        Console.WriteLine(await studio.FitWindowAsync(source, args.ElementAtOrDefault(1)));
    }

    private static Task StartBrowserAsync(StudioController studio, string[] args)
    {
        Console.WriteLine(studio.LaunchDemoBrowser());
        return Task.CompletedTask;
    }

    /// <summary>Saves exactly what a scene looks like on the 1920x1080 canvas (default: the live program scene).</summary>
    private static async Task SaveSnapshotAsync(StudioController studio, string[] args)
    {
        var scene = args.Length > 0 ? studio.Config.FindScene(args[0])?.ObsName ?? args[0] : studio.CurrentProgramScene;
        var file = Path.GetFullPath(args.ElementAtOrDefault(1) ?? $"{scene.Replace(' ', '_').Replace("+", "and")}.png");
        await studio.SyncAsync();
        await File.WriteAllBytesAsync(file, await studio.Api.GetSourceScreenshotAsync(scene, studio.Config.Canvas.Width, "png", -1));
        Console.WriteLine($"Saved {scene} → {file}");
    }

    // ------------------------------------------------------------------ the camera

    private static async Task ChooseCameraAsync(StudioController studio, string[] args)
    {
        if (args.Length > 0)
        {
            Console.WriteLine(await studio.SetCameraDeviceAsync(StudioDefaults.Camera, string.Join(' ', args)));
            return;
        }
        var devices = await studio.GetCameraDevicesAsync(StudioDefaults.Camera);
        if (devices.Count == 0) Console.WriteLine("OBS sees no camera.");
        foreach (var d in devices)
            Console.WriteLine($"  {(d.Selected ? "*" : " ")} {d.Name}{(d.Connected ? "" : "  (not connected)")}");
        Console.WriteLine("Switch with: camera \"<name>\"");
    }

    private static async Task SwitchSceneCameraAsync(StudioController studio, string[] args)
    {
        const string usage = "scene-camera <scene|live> on|off|toggle";
        if (args.Length == 0)
        {
            foreach (var s in studio.Config.Scenes)
                Console.WriteLine($"  {s.Key,-14} {s.ObsName,-24} " +
                                  (s.HasCameraSwitch ? s.CameraOn ? "camera on" : "camera off" : "always shows the camera"));
            Console.WriteLine($"Switch with: {usage}");
            return;
        }
        var scene = args[0].Equals("live", StringComparison.OrdinalIgnoreCase)
            ? studio.Config.Scenes.FirstOrDefault(s => s.ObsName == studio.CurrentProgramScene)?.Key
              ?? throw new InvalidOperationException("No Matsne scene is live.")
            : args[0];
        Console.WriteLine(Arg(args, 1, "on, off or toggle").Equals("toggle", StringComparison.OrdinalIgnoreCase)
            ? await studio.ToggleSceneCameraAsync(scene)
            : await studio.SetSceneCameraAsync(scene, OnOrOff(args, 1, usage)));
    }

    private static async Task BlurAsync(StudioController studio, string[] args) =>
        Console.WriteLine(await studio.SetBackgroundBlurAsync(StudioDefaults.Camera, OnOrOff(args, 0, "blur on|off")));

    private static async Task MirrorAsync(StudioController studio, string[] args)
    {
        var mirror = OnOrOff(args, 0, "mirror on|off [camera source id]");
        var id = args.ElementAtOrDefault(1) ?? StudioDefaults.Camera;
        await studio.SetSourceMirrorAsync(id, mirror);
        Console.WriteLine($"{studio.Config.FindSource(id)!.ObsName}: {(mirror ? "mirrored (flipped left-right)" : "not mirrored")}" +
                          (studio.IsStudioCollectionActive ? "" : " — saved; applied when Matsne's scene collection is active."));
    }

    // ------------------------------------------------------------------ small helpers

    private static string Arg(string[] args, int at, string what) =>
        args.ElementAtOrDefault(at) ?? throw new ArgumentException($"Missing argument: {what}");

    private static bool OnOrOff(string[] args, int at, string usage) => Arg(args, at, "on or off").ToLowerInvariant() switch
    {
        "on" => true,
        "off" => false,
        _ => throw new ArgumentException($"Use: {usage}"),
    };

    private static void PrintSources(IEnumerable<SourceStatus> sources)
    {
        foreach (var s in sources) Console.WriteLine($"  {s.State,-10} {s.Name,-22} {s.Detail}");
    }

    private static string ReadSecret()
    {
        var secret = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key != ConsoleKey.Backspace) secret.Append(key.KeyChar);
            else if (secret.Length > 0) secret.Length--;
        }
        Console.WriteLine();
        return secret.ToString();
    }
}
