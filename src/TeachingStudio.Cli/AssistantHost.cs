using System.Diagnostics;
using System.Reflection;
using TeachingStudio.Core.Assistants;

namespace TeachingStudio.Cli;

/// <summary>
/// "Matsne.Cli mcp": what an AI program starts to work with Matsne. It passes on what is asked for to the panel
/// and opens Matsne when it is closed. It reads no settings itself: some AI programs run what they start in a
/// container of Windows, where the settings folder is another one.
/// </summary>
internal static class AssistantHost
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(1), Start = TimeSpan.FromSeconds(25);

    /// <param name="ownData">Speak to the panel that was started with --data.</param>
    public static async Task<int> RunAsync(bool ownData)
    {
        using var stop = AssistantStop.Listen(AppContext.BaseDirectory);
        if (stop.WaitOne(0))
        {
            Console.Error.WriteLine("Matsne is being installed or removed.");
            return 3;
        }
        ThreadPool.RegisterWaitForSingleObject(stop, (_, _) => Environment.Exit(0), null, Timeout.Infinite, executeOnlyOnce: true);

        var version = (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];
        var pipe = AssistantPipe.NameFor(ownData);
        var server = new McpServer(version, async (call, cancel) =>
        {
            if (await AssistantPipe.AskAsync(pipe, call, Short, cancel) is { } answer) return answer;
            if (ownData || !OpenMatsne()) return new AssistantAnswer("Matsne is not open. Ask the user to open it.", true);
            return await AssistantPipe.AskAsync(pipe, call, Start, cancel) ??
                   new AssistantAnswer("Matsne was opened but does not answer yet. Try again in a moment, or ask the user to look at its window.", true);
        });
        // Nothing but answers may be written there.
        await server.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput());
        return 0;
    }

    /// <summary>Matsne was removed: the AI programs forget it.</summary>
    public static int Disconnect()
    {
        AssistantApp.DisconnectAll(AssistantPlaces.OfThisUser(), Environment.ProcessPath!);
        return 0;
    }

    /// <summary>Setup has replaced a program with an earlier name: the AI programs that started it start this one.</summary>
    public static int TakeOver(string oldProgram)
    {
        AssistantApp.TakeOver(AssistantPlaces.OfThisUser(), oldProgram, Environment.ProcessPath!);
        return 0;
    }

    /// <summary>
    /// By Explorer, like a double click: started from here, Matsne would live in the AI program's container, with
    /// empty settings.
    /// </summary>
    private static bool OpenMatsne()
    {
        var program = Path.Combine(AppContext.BaseDirectory, "Matsne.exe");
        if (!File.Exists(program)) return false;
        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, $"\"{program}\"") { UseShellExecute = false })?.Dispose();
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
