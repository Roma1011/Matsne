using System.Diagnostics;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Core.Studio;

/// <summary>Programs the user gave by their file: they are opened when they are wanted, and shown once their window is there.</summary>
public sealed partial class StudioController
{
    /// <summary>How long a program may take until its window is there.</summary>
    internal static TimeSpan OpeningWait { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>A program that ended, or handed over to another one, and has no window after this time will have none.</summary>
    internal static TimeSpan GoneWait { get; set; } = TimeSpan.FromSeconds(8);
    /// <summary>A window without a frame may be a splash screen; it is taken only when it stays.</summary>
    private static readonly TimeSpan SplashWait = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SettleWait = TimeSpan.FromSeconds(0.4);
    /// <summary>So long after the start, a new window of the program takes the place of its first one.</summary>
    private static readonly TimeSpan StartsFor = TimeSpan.FromSeconds(90);

    /// <summary>The source whose program is being opened, and the windows that were there before.</summary>
    private sealed record Opening(string SourceId, HashSet<IntPtr> Before);
    private Opening? _opening;

    /// <summary>Starts a program and returns its process id (tests start what they like).</summary>
    internal Func<ProgramFile, int?> StartProgram { get; set; } = program => program.Start();

    /// <summary>The source of a program; one that shows it already serves two scenes.</summary>
    private string ProgramSource(ProgramFile file)
    {
        if (Config.Sources.FirstOrDefault(s => s.Program is { } p && p.IsSameAs(file)) is { } same)
        {
            if (!file.NeedsClick) TrustProgram(same.Id); // chosen by the user this time
            return same.Id;
        }
        var source = new SourceDefinition
        {
            ObsName = FreeSourceName(file.Name), Kind = SourceKind.Window, OneWindow = true, Program = file,
            Match = new WindowMatchRule { Executables = [file.ExeName] }, Fallback = WindowFallback.ExactTitleOnly,
            Description = $"The program {file.Path}. When it is not open, ShowBright opens it.",
        };
        Config.Sources.Add(source);
        return source.Id;
    }

    /// <summary>
    /// The sources of a scene whose programs have to be opened before it can be shown. Empty when everything is there, and
    /// also when a window is missing that ShowBright can't open by itself.
    /// </summary>
    public IReadOnlyList<string> ProgramsToOpen(SceneDefinition scene)
    {
        if (!LacksItsWindow(scene)) return [];
        var parts = PartsOf(scene);
        var closed = parts.Where(IsClosed).ToList();
        return parts.Count == PartsNeeded(scene) && closed.All(id => Config.FindSource(id)?.Program is not null) ? closed : [];
    }

    /// <summary>The user wants this program: from now on an assistant may have it opened too.</summary>
    public void TrustProgram(string sourceId)
    {
        if (Config.FindSource(sourceId) is { Program: { NeedsClick: true } program } source) source.Program = program with { NeedsClick = false };
    }

    /// <summary>
    /// The user wants to see this program: a window of it that is open is taken, otherwise it is started. Returns true when
    /// its window is there; false when none came that is surely its own, so that the user can choose. Nothing goes on air here.
    /// </summary>
    public async Task<bool> OpenProgramAsync(string sourceId, CancellationToken cancel)
    {
        if (Config.FindSource(sourceId) is not { Program: { } program } source) return false;
        if (!_bindings.TryGetValue(sourceId, out var binding)) _bindings[sourceId] = binding = new Binding { Initialized = !UsesObs };

        // Asked for by a click, any window of the program will do: also one that was open beside the one that closed.
        var open = Windows.GetShareableWindows();
        if (open.Where(w => Fits(source, w, isStarting: false) && !WindowGeometry.HidesFromCapture(w.Handle))
                .OrderBy(w => IsAnothers(source, w)).ThenBy(w => w.Title != source.LastTitle).ThenBy(w => w.IsMinimized).ThenBy(w => w.ZOrder).FirstOrDefault() is { } there)
        {
            await TakeAsync(there, startsUntil: default);
            return true;
        }

        var before = open.Select(w => w.Handle).ToHashSet();
        var front = WindowGeometry.Foreground;
        var opening = _opening = new Opening(sourceId, before);
        (binding.NotThese, binding.StartsUntil) = (before, DateTime.UtcNow + StartsFor);
        try
        {
            var startedAt = DateTime.UtcNow;
            // Windows may ask the user first whether the program may start.
            var family = new ProcessFamily(await Task.Run(() => StartProgram(program), CancellationToken.None), startedAt);
            var clock = Stopwatch.StartNew();
            var since = new Dictionary<IntPtr, TimeSpan>();
            TimeSpan? gone = null;
            while (clock.Elapsed < OpeningWait)
            {
                await Task.Delay(200, cancel);
                var (windows, isRunning) = await Task.Run(() => (Windows.GetShareableWindows(), family.Update()), cancel);
                var foreground = WindowGeometry.Foreground;
                // New ones, and one that was open and came to the front because the program was started again.
                var its = windows.Where(w => !w.IsMinimized && (!before.Contains(w.Handle) || (w.Handle == foreground && foreground != front)) && IsIts(w, family, isRunning)).ToList();
                foreach (var handle in since.Keys.Where(h => its.All(w => w.Handle != h)).ToList()) since.Remove(handle);
                foreach (var w in its) since.TryAdd(w.Handle, clock.Elapsed);
                var ready = its.Where(w => clock.Elapsed - since[w.Handle] >= (WindowGeometry.HasFrame(w.Handle) ? SettleWait : SplashWait)).ToList();
                if (ready.Where(w => !WindowGeometry.HidesFromCapture(w.Handle))
                        .OrderBy(w => !w.ExeName.Equals(program.ExeName, StringComparison.OrdinalIgnoreCase)).ThenBy(w => before.Contains(w.Handle)).ThenBy(w => w.ZOrder).FirstOrDefault() is { } found)
                {
                    _opening = null;
                    await TakeAsync(found, DateTime.UtcNow + StartsFor);
                    return true;
                }
                if (its.Count > 0 && ready.Count == its.Count)
                    throw new InvalidOperationException($"{program.Name} hides itself from every screen capture, so viewers would see only black.");
                gone = isRunning || its.Count > 0 ? null : gone ?? clock.Elapsed;
                if (clock.Elapsed - gone >= GoneWait) break;
            }
            return false;
        }
        finally
        {
            if (ReferenceEquals(_opening, opening)) _opening = null;
        }

        bool IsIts(WindowInfo w, ProcessFamily family, bool isRunning) =>
            program.CanHaveOpened(w.ExeName, Windows.GetExePath(w.ProcessId)) || family.Contains(w.ProcessId) ||
            // calc.exe ends at once and leaves the window to the Calculator app.
            (program.IsPartOfWindows && !isRunning && w.ClassName == WindowEnumerator.AppFrameClass && !before.Contains(w.Handle));

        async Task TakeAsync(WindowInfo w, DateTime startsUntil)
        {
            // Without a fallback, OBS is told about the window in the next pass.
            (binding.Initialized, binding.Handle, binding.Fallback, binding.StartsUntil) = (true, w.Handle, null, startsUntil);
            source.LastTitle = w.Title;
            source.ProgramWindow = w.ExeName.Equals(program.ExeName, StringComparison.OrdinalIgnoreCase) ? null : w.ExeName;
            SaveConfig();
            await SyncAsync();
        }
    }
}
