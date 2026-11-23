namespace TeachingStudio.Core.Windowing;

/// <summary>The programs of the Start menu, by the names people know them by.</summary>
public static class StartMenu
{
    /// <summary>
    /// The programs whose name fits, best first: the very name, then names that begin with it, then those that contain it.
    /// Shortcuts to something else than a program (apps of the Microsoft Store, web pages) are left out.
    /// </summary>
    /// <param name="name">Part of the name; empty for all.</param>
    /// <param name="folders">Where to look; the Start menu when left out.</param>
    public static Task<IReadOnlyList<ProgramFile>> FindAsync(string name, params string[] folders)
    {
        // Shortcuts are read by an old part of Windows that wants a thread of its own kind; the panel's has the picture to draw.
        var result = new TaskCompletionSource<IReadOnlyList<ProgramFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(Find(name.Trim(), folders)); }
            catch (Exception e) { result.SetException(e); }
        }) { IsBackground = true, Name = "Start menu" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    /// <summary>How well a name fits: 0 is the very name, 3 is not at all.</summary>
    public static int Distance(string name, string wanted) =>
        name.Equals(wanted, StringComparison.CurrentCultureIgnoreCase) ? 0
        : name.StartsWith(wanted, StringComparison.CurrentCultureIgnoreCase) ? 1
        : name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase) ? 2 : 3;

    private static List<ProgramFile> Find(string wanted, string[] folders)
    {
        if (folders.Length == 0) folders = [Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var programs = new List<ProgramFile>();
        foreach (var link in folders.Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f, "*.lnk", options)))
        {
            var name = Path.GetFileNameWithoutExtension(link);
            if (Distance(name, wanted) == 3 || name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var program = ProgramFile.Read(link);
                if (!programs.Any(p => p.IsSameAs(program) && p.Name == program.Name)) programs.Add(program);
            }
            catch (InvalidOperationException)
            {
                // It leads to no program that can be shown.
            }
        }
        // In Windows 11, Notepad is an app of the Store without a shortcut. Its old file opens it.
        var notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        if (Distance("Notepad", wanted) < 3 && File.Exists(notepad) && ProgramFile.Read(notepad) is var app && !programs.Any(p => p.IsSameAs(app))) programs.Add(app with { Name = "Notepad" });
        return [.. programs.OrderBy(p => Distance(p.Name, wanted)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
