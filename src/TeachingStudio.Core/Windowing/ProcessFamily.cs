using System.Runtime.InteropServices;

namespace TeachingStudio.Core.Windowing;

/// <summary>A program that was just started, and everything it starts in turn: a launcher's window is often another process's.</summary>
internal sealed class ProcessFamily(int? first, DateTime startedAt)
{
    private readonly HashSet<int> _members = first is { } id ? [id] : [];
    /// <summary>Windows gives the numbers of ended processes to new ones: whatever is older is not a member.</summary>
    private readonly long _since = startedAt.AddSeconds(-2).ToFileTimeUtc();

    public bool Contains(int processId) => _members.Contains(processId);

    /// <summary>Takes in what was started since the last time. True while one of them runs.</summary>
    public bool Update()
    {
        if (_members.Count == 0) return false;
        var running = Running();
        for (var before = 0; before != _members.Count;)
        {
            before = _members.Count;
            foreach (var (id, parent) in running)
                if (_members.Contains(parent) && !_members.Contains(id) && WindowEnumerator.GetCreationTime(id) >= _since) _members.Add(id);
        }
        return running.Any(p => _members.Contains(p.Id));
    }

    private static List<(int Id, int Parent)> Running()
    {
        var all = new List<(int, int)>();
        var snapshot = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == -1) return all;
        try
        {
            var entry = new Native.PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<Native.PROCESSENTRY32>() };
            for (var more = Native.Process32First(snapshot, ref entry); more; more = Native.Process32Next(snapshot, ref entry))
                all.Add(((int)entry.th32ProcessID, (int)entry.th32ParentProcessID));
        }
        finally { Native.CloseHandle(snapshot); }
        return all;
    }
}
