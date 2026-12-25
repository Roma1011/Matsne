namespace Matsne.Cli;

/// <summary>What the command line can do, in words.</summary>
internal static class Help
{
    public static void Print() => Console.WriteLine(@"Matsne CLI

Every command except mcp, windows and password drives OBS, so it works only with the OBS engine
(Settings → What builds the viewers' picture).

  mcp                    For AI programs: lets them work with Matsne (Settings → AI assistants)
  status                 Connection, video settings, scenes and source status
  setup                  Create/repair Matsne's profile and scene collection (backs up first)
  sync [--watch]         Bind window sources to their current windows and apply crops
  scene <key|name>       Show a scene of the panel, by its name
  layout coding ""<name>"" Live Coding layout: ""Code only"" or ""Code + slides""
  fit <source> [scene]   Resize a source window so it is captured 1:1 (slides, code, database, browser, app)
  projector [snap]       Open the 1920x1080 audience window (or re-size an open one)
  browser                Start the clean browser (its own empty profile)
  camera [""<name>""]      List cameras (* = in use), or switch to the one whose name contains <name>
  scene-camera [<scene|live> on|off|toggle]
                         Camera in the corner of a scene: list the switches, or turn one on or off
  blur on|off            Blur the background behind you on the camera (NVIDIA RTX)
  mirror on|off [camera] Flip the camera left-right like a mirror (or back), in every scene
  snapshot [scene] [file] Save a 1920x1080 PNG of a scene (default: the live one)
  windows                List capturable windows
  password [--from-obs]  Save the OBS WebSocket password (DPAPI-encrypted)");
}
