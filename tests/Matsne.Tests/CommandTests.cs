using System.IO;
using Matsne.Cli;
using Matsne.Core.Studio;

namespace Matsne.Tests;

/// <summary>The command line, in a settings folder of its own.</summary>
public static class CommandTests
{
    [Test]
    public static async Task EveryCommandIsKnownAndExplained()
    {
        var (_, help, _) = await RunAsync("nonsense", OutputEngine.BuiltIn);
        foreach (var name in Commands.Names)
            Check.That(help.Contains($"\n  {name} ", StringComparison.Ordinal), $"the help says nothing about {name}");
        var explained = help.Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal) && l.Length > 2 && l[2] != ' ').Select(l => l.Trim().Split(' ')[0]);
        Check.Sequence(Commands.Names.Append("mcp").Order(), explained.Order());
    }

    [Test]
    public static async Task AnUnknownCommandIsSaidAndOneOfObsNeedsObs()
    {
        var (code, help, problem) = await RunAsync("nonsense", OutputEngine.Obs);
        Check.Equal((2, "Unknown command 'nonsense'."), (code, problem));
        Check.That(help.StartsWith("Matsne CLI", StringComparison.Ordinal), "no help");
        foreach (var name in new[] { "status", "scene", "blur" })
        {
            (code, var said, problem) = await RunAsync(name, OutputEngine.BuiltIn);
            Check.Equal((2, ""), (code, said));
            Check.That(problem.StartsWith($"“{name}” drives OBS", StringComparison.Ordinal), problem);
        }
    }

    [Test]
    public static async Task TheWindowsAreListedWithoutObs()
    {
        using var window = new TestWindow("A window for the list", System.Windows.Media.Colors.Navy);
        var (code, said, problem) = await RunAsync("windows", OutputEngine.BuiltIn);
        Check.Equal((0, ""), (code, problem));
        Check.That(said.Contains("A window for the list", StringComparison.Ordinal), "the window is not in the list");
    }

    private static async Task<(int Code, string Said, string Problem)> RunAsync(string name, OutputEngine engine, params string[] args)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Matsne.Tests", Guid.NewGuid().ToString("N"));
        var store = new StudioConfigStore(folder);
        var config = StudioDefaults.CreateReady();
        config.Engine = engine;
        store.Save(config);
        var (output, error) = (Console.Out, Console.Error);
        using var said = new StringWriter();
        using var problem = new StringWriter();
        try
        {
            Console.SetOut(said);
            Console.SetError(problem);
            await using var studio = new StudioController(store);
            var code = await Commands.RunAsync(studio, name, args);
            return (code, said.ToString().ReplaceLineEndings("\n").Trim(), problem.ToString().Trim());
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
            Directory.Delete(folder, recursive: true);
        }
    }
}
