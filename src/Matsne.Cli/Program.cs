using Matsne.Cli;
using Matsne.Core.Studio;

// Matsne command line: the same engine as the control panel, for setup, diagnostics and
// automation (Stream Deck, scripts). Run without arguments for help.

// AI programs start this one. Before anything else: it must neither read settings nor write a word of its own.
if (args is ["mcp", ..]) return await AssistantHost.RunAsync(ownData: args.Contains("--data"));
if (args is ["mcp-disconnect"]) return AssistantHost.Disconnect();
if (args is ["mcp-take-over", var oldProgram]) return AssistantHost.TakeOver(oldProgram);

Console.OutputEncoding = System.Text.Encoding.UTF8;
var name = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
if (name is "help" or "-h" or "--help" or "/?")
{
    Help.Print();
    return 0;
}

try
{
    await using var studio = new StudioController(new StudioConfigStore());
    return await Commands.RunAsync(studio, name, args[1..]);
}
catch (Exception ex)
{
    Console.Error.WriteLine("Error: " + ex.Message);
    return 1;
}
