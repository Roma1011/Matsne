using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TeachingStudio.Core.Assistants;

/// <summary>
/// An assistant keeps Matsne's command line running for as long as it is open itself, and with it the files in the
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
    public static EventWaitHandle Listen(string folder) => Open("Matsne", folder);

    private static EventWaitHandle Open(string program, string folder) => new(false, EventResetMode.ManualReset, NameFor(program, folder));

    /// <summary>Ends those that run from this folder; new ones end at once until the result is disposed.</summary>
    public static IDisposable Hold(string folder)
    {
        // Until version 2.11 the program was called ShowBright, and its command line listens to that name.
        EventWaitHandle[] stops = [Listen(folder), Open("ShowBright", folder)];
        foreach (var stop in stops) stop.Set();
        return new Holding(stops);
    }

    private sealed class Holding(EventWaitHandle[] stops) : IDisposable
    {
        public void Dispose()
        {
            foreach (var stop in stops)
            {
                stop.Reset();
                stop.Dispose();
            }
        }
    }

    private static string NameFor(string program, string folder)
    {
        var place = Path.GetFullPath(folder).TrimEnd('\\').ToLowerInvariant();
        return $@"Local\{program}.Assistant.Stop." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(place)))[..16];
    }
}
