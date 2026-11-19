using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TeachingStudio.Core.Assistants;

/// <summary>
/// An assistant keeps ShowBright's command line running for as long as it is open itself, and with it the files in the
/// program folder. Setup asks it to end, and keeps it away until the files are replaced. (This file is part of Setup too.)
/// </summary>
#if SETUP
internal
#else
public
#endif
static class AssistantStop
{
    /// <summary>What the command line waits for.</summary>
    public static EventWaitHandle Listen(string folder) => new(false, EventResetMode.ManualReset, NameFor(folder));

    /// <summary>Ends those that run from this folder; new ones end at once until the result is disposed.</summary>
    public static IDisposable Hold(string folder)
    {
        var stop = Listen(folder);
        stop.Set();
        return new Holding(stop);
    }

    private sealed class Holding(EventWaitHandle stop) : IDisposable
    {
        public void Dispose()
        {
            stop.Reset();
            stop.Dispose();
        }
    }

    private static string NameFor(string folder)
    {
        var place = Path.GetFullPath(folder).TrimEnd('\\').ToLowerInvariant();
        return @"Local\ShowBright.Assistant.Stop." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(place)))[..16];
    }
}
