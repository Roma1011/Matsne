using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

// What .NET Framework 4.8 lacks of what Setup uses, under the names it has in .NET 10: the same sources are built for
// .NET 10 in the tests, where this file is left out.

namespace TeachingStudio
{
    internal static class Compat
    {
        extension(Path)
        {
            public static bool IsPathFullyQualified(string path) =>
                path.StartsWith(@"\\", StringComparison.Ordinal) || (path.Length > 2 && path[1] == ':' && path[2] is '\\' or '/');

            /// <summary>Only for a path inside the folder, which is all Setup asks for.</summary>
            public static string GetRelativePath(string folder, string path)
            {
                var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
                var full = Path.GetFullPath(path);
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..] : full;
            }
        }

        extension(Environment)
        {
            public static int ProcessId => Process.GetCurrentProcess().Id;
            public static string? ProcessPath => typeof(Compat).Assembly.Location is { Length: > 0 } path ? path : null;
        }

        extension(SHA256)
        {
            public static byte[] HashData(byte[] data)
            {
                using var sha = SHA256.Create();
                return sha.ComputeHash(data);
            }
        }

        extension(Convert)
        {
            public static string ToHexString(byte[] data) => BitConverter.ToString(data).Replace("-", "");
        }

        public static IEnumerable<string> Order(this IEnumerable<string> lines, StringComparer by) => lines.OrderBy(line => line, by);

        public static bool WaitForExit(this Process process, TimeSpan time) => process.WaitForExit((int)time.TotalMilliseconds);

        /// <summary>Ends the program with everything it started.</summary>
        public static void Kill(this Process process, bool entireProcessTree)
        {
            if (!entireProcessTree)
            {
                process.Kill();
                return;
            }
            var taskkill = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe");
            using var kill = Process.Start(new ProcessStartInfo(taskkill, $"/PID {process.Id} /T /F") { UseShellExecute = false, CreateNoWindow = true });
            kill?.WaitForExit(5000);
        }
    }
}

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit;
}

namespace System
{
    internal readonly struct Index(int value, bool fromEnd = false)
    {
        public int GetOffset(int length) => fromEnd ? length - value : value;
        public static implicit operator Index(int value) => new(value);
        public static Index End => new(0, fromEnd: true);
    }

    internal readonly struct Range(Index start, Index end)
    {
        public Index Start { get; } = start;
        public Index End { get; } = end;
        public static Range StartAt(Index start) => new(start, Index.End);
        public static Range EndAt(Index end) => new(0, end);
    }
}
