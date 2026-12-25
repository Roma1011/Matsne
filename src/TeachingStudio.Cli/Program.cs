using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;

// Matsne command line: the same engine as the control panel, for setup, diagnostics and
// automation (Stream Deck, scripts). Run without arguments for help.

// AI programs start this one. Before anything else: it must neither read settings nor write a word of its own.
if (args is ["mcp", ..]) return await TeachingStudio.Cli.AssistantHost.RunAsync(ownData: args.Contains("--data"));
if (args is ["mcp-disconnect"]) return TeachingStudio.Cli.AssistantHost.Disconnect();
if (args is ["mcp-take-over", var oldProgram]) return TeachingStudio.Cli.AssistantHost.TakeOver(oldProgram);

Console.OutputEncoding = System.Text.Encoding.UTF8;
var store = new StudioConfigStore();
await using var studio = new StudioController(store);
var command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";

try
{
    switch (command)
    {
        case "windows":
            foreach (var w in studio.Windows.GetWindows())
                Console.WriteLine($"{w.ExeName,-22} {w.ClassName,-28} {w.ClientWidth,5}x{w.ClientHeight,-5} {(w.IsMinimized ? "[min] " : "")}{w.Title}");
            return 0;

        case "password":
            if (args.Length > 1 && args[1] == "--from-obs")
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
            return 0;

        case "help" or "-h" or "--help" or "/?":
            PrintHelp();
            return 0;
    }

    // The other commands drive OBS. With the built-in engine the control panel builds the viewers' picture
    // itself, and switching OBS's scenes from here would change nothing viewers see.
    if (studio.Config.Engine == OutputEngine.BuiltIn)
    {
        Console.Error.WriteLine($"“{command}” drives OBS, but Matsne builds the viewers' picture itself (built-in engine). " +
                                "Use the control panel and its hotkeys, or switch to OBS in Settings → What builds the viewers' picture.");
        return 2;
    }

    var ws = ObsConfigFiles.ReadWebSocketConfig();
    if (ws is { ServerEnabled: false })
        Console.WriteLine("Note: OBS reports its WebSocket server as disabled (Tools → WebSocket Server Settings).");

    await studio.ConnectAsync();
    Console.WriteLine($"Connected: OBS {studio.Client.ObsVersion}, obs-websocket {studio.Client.WebSocketVersion}");

    switch (command)
    {
        case "status":
            await PrintStatusAsync(studio);
            break;

        case "setup":
            await studio.ProvisionAsync(new Progress<string>(m => Console.WriteLine("  " + m)));
            await Task.Delay(300);
            await PrintStatusAsync(studio);
            break;

        case "sync":
            do
            {
                foreach (var s in await studio.SyncAsync(force: args.Contains("--force")))
                    Console.WriteLine($"  {s.State,-10} {s.Name,-22} {s.Detail}");
                if (args.Contains("--watch")) await Task.Delay(2000);
            } while (args.Contains("--watch"));
            break;

        case "scene":
            await studio.SyncAsync();
            await studio.SwitchSceneAsync(Arg(1, "scene key or name"));
            Console.WriteLine($"Program scene: {Arg(1, "")}");
            break;

        case "layout":
            await studio.SetVariantAsync(Arg(1, "scene key"), Arg(2, "layout name"));
            Console.WriteLine("Layout changed.");
            break;

        case "projector":
            Console.WriteLine(args.Length > 1 && args[1] == "snap" ? await studio.SnapProjectorAsync() : await studio.OpenProjectorAsync());
            break;

        case "fit":
            await studio.SyncAsync();
            Console.WriteLine(await studio.FitWindowAsync(Arg(1, "source id"), args.Length > 2 ? args[2] : null));
            break;

        case "browser":
            Console.WriteLine(studio.LaunchDemoBrowser());
            break;

        case "camera":
        {
            if (args.Length > 1)
            {
                Console.WriteLine(await studio.SetCameraDeviceAsync(StudioDefaults.Camera, string.Join(' ', args.Skip(1))));
                break;
            }
            var devices = await studio.GetCameraDevicesAsync(StudioDefaults.Camera);
            if (devices.Count == 0) Console.WriteLine("OBS sees no camera.");
            foreach (var d in devices)
                Console.WriteLine($"  {(d.Selected ? "*" : " ")} {d.Name}{(d.Connected ? "" : "  (not connected)")}");
            Console.WriteLine("Switch with: camera \"<name>\"");
            break;
        }

        case "scene-camera":
        {
            if (args.Length < 2)
            {
                foreach (var s in studio.Config.Scenes)
                    Console.WriteLine($"  {s.Key,-14} {s.ObsName,-24} " +
                                      (s.HasCameraSwitch ? s.CameraOn ? "camera on" : "camera off" : "always shows the camera"));
                Console.WriteLine("Switch with: scene-camera <scene|live> on|off|toggle");
                break;
            }
            var key = args[1].Equals("live", StringComparison.OrdinalIgnoreCase)
                ? studio.Config.Scenes.FirstOrDefault(s => s.ObsName == studio.CurrentProgramScene)?.Key
                  ?? throw new InvalidOperationException("No Matsne scene is live.")
                : args[1];
            Console.WriteLine(Arg(2, "on, off or toggle").ToLowerInvariant() switch
            {
                "on" => await studio.SetSceneCameraAsync(key, true),
                "off" => await studio.SetSceneCameraAsync(key, false),
                "toggle" => await studio.ToggleSceneCameraAsync(key),
                _ => throw new ArgumentException("Use: scene-camera <scene|live> on|off|toggle"),
            });
            break;
        }

        case "blur":
        {
            var on = Arg(1, "on or off").ToLowerInvariant() switch
            {
                "on" => true,
                "off" => false,
                _ => throw new ArgumentException("Use: blur on|off"),
            };
            Console.WriteLine(await studio.SetBackgroundBlurAsync(StudioDefaults.Camera, on));
            break;
        }

        case "mirror":
        {
            var mirror = Arg(1, "on or off").ToLowerInvariant() switch
            {
                "on" => true,
                "off" => false,
                _ => throw new ArgumentException("Use: mirror on|off [camera source id]"),
            };
            var id = args.Length > 2 ? args[2] : StudioDefaults.Camera;
            await studio.SetSourceMirrorAsync(id, mirror);
            Console.WriteLine($"{studio.Config.FindSource(id)!.ObsName}: {(mirror ? "mirrored (flipped left-right)" : "not mirrored")}" +
                              (studio.IsStudioCollectionActive ? "" : " — saved; applied when Matsne's scene collection is active."));
            break;
        }

        case "snapshot":
        {
            // Saves exactly what a scene looks like on the 1920x1080 canvas (default: the live program scene).
            var scene = args.Length > 1 ? studio.Config.FindScene(args[1])?.ObsName ?? args[1] : studio.CurrentProgramScene;
            var file = Path.GetFullPath(args.Length > 2 ? args[2] : $"{scene.Replace(' ', '_').Replace("+", "and")}.png");
            await studio.SyncAsync();
            await File.WriteAllBytesAsync(file, await studio.Api.GetSourceScreenshotAsync(scene, studio.Config.Canvas.Width, "png", -1));
            Console.WriteLine($"Saved {scene} → {file}");
            break;
        }

        default:
            Console.Error.WriteLine($"Unknown command '{command}'.");
            PrintHelp();
            return 2;
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Error: " + ex.Message);
    return 1;
}

string Arg(int i, string name) => args.Length > i ? args[i] : throw new ArgumentException($"Missing argument: {name}");

static async Task PrintStatusAsync(StudioController studio)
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
    foreach (var s in await studio.SyncAsync())
        Console.WriteLine($"  {s.State,-10} {s.Name,-22} {s.Detail}");
    var projectors = studio.FindProjectorWindows();
    Console.WriteLine(projectors.Count == 0
        ? "Audience output: no program projector open"
        : "Audience output: " + string.Join(", ", projectors.Select(p => $"\"{p.Title}\" {p.ClientWidth}x{p.ClientHeight}")));
}

static string ReadSecret()
{
    var sb = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
        sb.Append(key.KeyChar);
    }
    Console.WriteLine();
    return sb.ToString();
}

static void PrintHelp() => Console.WriteLine("""
    Matsne CLI

    Every command except mcp, windows and password drives OBS, so it works only with the OBS engine
    (Settings → What builds the viewers' picture).

      mcp                    For AI programs: lets them work with Matsne (Settings → AI assistants)
      status                 Connection, video settings, scenes and source status
      setup                  Create/repair Matsne's profile and scene collection (backs up first)
      sync [--watch]         Bind window sources to their current windows and apply crops
      scene <key|name>       Show a scene of the panel, by its name
      layout coding "<name>" Live Coding layout: "Code only" or "Code + slides"
      fit <source> [scene]   Resize a source window so it is captured 1:1 (slides, code, database, browser, app)
      projector [snap]       Open the 1920x1080 audience window (or re-size an open one)
      browser                Start the clean browser (its own empty profile)
      camera ["<name>"]      List cameras (* = in use), or switch to the one whose name contains <name>
      scene-camera [<scene|live> on|off|toggle]
                             Camera in the corner of a scene: list the switches, or turn one on or off
      blur on|off            Blur the background behind you on the camera (NVIDIA RTX)
      mirror on|off [camera] Flip the camera left-right like a mirror (or back), in every scene
      snapshot [scene] [file] Save a 1920x1080 PNG of a scene (default: the live one)
      windows                List capturable windows
      password [--from-obs]  Save the OBS WebSocket password (DPAPI-encrypted)
    """);
