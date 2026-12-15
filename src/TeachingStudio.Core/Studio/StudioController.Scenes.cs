using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Core.Studio;

/// <summary>
/// What a scene, or one half of it, shows: an open window, a program that may be closed, or a source the studio has (the
/// slides, the camera…).
/// </summary>
public sealed record ScenePart(string? SourceId, WindowInfo? Window = null, ProgramFile? Program = null);

/// <summary>What was taken off the panel, so that it can be put back.</summary>
public sealed record RemovedTile(string Key, string Name, int At, SceneDefinition? Scene, IReadOnlyList<SourceDefinition> Sources, bool WasLive);

/// <summary>The panel as the user fills it: adding, changing, ordering and removing what viewers can see.</summary>
public sealed partial class StudioController
{
    /// <summary>
    /// Adds a scene at the end of the panel. What viewers see stays as it is: a scene goes on air only when it is chosen.
    /// </summary>
    /// <param name="type">What the user wants to show.</param>
    /// <param name="name">Its name on the panel; a number is added when there is one with that name.</param>
    /// <param name="parts">What the picture shows; two are put beside each other. For a picture, nothing.</param>
    /// <param name="picture">The file of a picture; it is copied.</param>
    /// <param name="hotkey">Its hotkey, which has to be free; when left out, the first one that is.</param>
    public async Task<SceneDefinition> AddSceneAsync(SceneType type, string name, IReadOnlyList<ScenePart> parts, string? picture = null, string? hotkey = null)
    {
        var sources = AllDifferent(SourcesFor(type, name, await AwakeAsync(parts), picture));
        name = FreeName(name);
        var scene = new SceneDefinition
        {
            Key = "s" + Guid.NewGuid().ToString("N")[..8], Type = type,
            DisplayName = name, ObsName = FreeSceneObsName(name),
            Icon = IconOf(type), Description = Describe(type, sources),
            Hotkey = hotkey ?? StudioDefaults.FreeSceneHotkey(Config), Items = StudioDefaults.Layout(Config, sources),
        };
        Config.Tiles = [.. Config.PanelKeys(), scene.Key];
        Config.Scenes.Add(scene);
        SaveConfig();
        await ApplyInObsAsync(scene);
        await SyncAsync();
        return scene;
    }

    /// <summary>Shows something else in a scene. Its name, hotkey, place on the panel and camera switch stay.</summary>
    public async Task ChangeSceneAsync(string key, IReadOnlyList<ScenePart> parts, string? picture = null)
    {
        var scene = Config.FindScene(key) ?? throw new InvalidOperationException("This scene is no longer there.");
        if (scene.Type is not { } type) throw new InvalidOperationException("What this scene shows is chosen in Sources, Manage.");
        var sources = AllDifferent(SourcesFor(type, scene.DisplayName, await AwakeAsync(parts), picture));
        var before = scene.Items;
        var items = StudioDefaults.Layout(Config, sources);
        // The corner stays the same item, with everything the user set on it.
        if (before.FirstOrDefault(i => i.CameraCorner) is { } corner && items.FindIndex(i => i.CameraCorner) is >= 0 and var at) items[at] = corner;
        // So do the places the user gave the windows, and what lies over them.
        var (places, windows) = (before.Where(IsMain).ToList(), items.Where(IsMain).ToList());
        if (places.Count == windows.Count)
            foreach (var (was, now) in places.Zip(windows).Where(p => p.First.PlacedByHand)) (now.Box, now.PlacedByHand) = (was.Box, true);
        items.AddRange(before.Where(i => i.Extra));
        scene.Items = items;
        scene.Description = Describe(type, sources);
        var orphans = TakeOrphans(before);
        SaveConfig();
        if (UsesObs && IsReady)
        {
            foreach (var item in before.Where(i => !items.Contains(i) && i.ObsItemId is not null))
                await InObsAsync(() => Api.RemoveSceneItemAsync(scene.ObsName, item.ObsItemId!.Value));
            foreach (var source in orphans) await InObsAsync(() => Api.RemoveInputAsync(source.ObsName));
        }
        await ApplyInObsAsync(scene);
        UpdateOnAir();
        await SyncAsync(force: true);
    }

    public void RenameScene(string key, string name)
    {
        if (Config.FindScene(key) is not { } scene || name.Trim() is not { Length: > 0 } wanted || wanted == scene.DisplayName) return;
        // OBS keeps the name it knows the scene by.
        scene.DisplayName = FreeName(wanted, except: scene);
        SaveConfig();
    }

    /// <summary>Gives a scene another hotkey, or none. Throws when something else has it.</summary>
    public void SetSceneHotkey(string key, string hotkey)
    {
        if (Config.FindScene(key) is not { } scene || scene.Hotkey == hotkey) return;
        if (StudioDefaults.UseOf(Config, hotkey, except: scene) is { } other)
            throw new InvalidOperationException($"{hotkey} is already the hotkey of {other}. Choose other keys.");
        scene.Hotkey = hotkey;
        SaveConfig();
    }

    /// <summary>The ids of what fills the picture of a scene the user added: one source, or the left and the right one.</summary>
    public IReadOnlyList<string> PartsOf(SceneDefinition scene) =>
        [.. scene.Items.Where(IsMain).Select(i => i.SourceId)];

    /// <summary>What the scene is there for: not its backdrop, the ink, the camera corner or what the user put over it.</summary>
    private static bool IsMain(SceneItemDefinition item) => item.OverlayOf is null && !item.CameraCorner && !item.Extra && item.SourceId != StudioDefaults.Background;

    /// <summary>The window a source shows, as it was at the last look; null when it shows none.</summary>
    public WindowInfo? WindowNow(string sourceId) => LastStatuses.FirstOrDefault(s => s.SourceId == sourceId)?.Window;

    /// <summary>Puts Free share, the whiteboard or the break on the panel. They are there once at the most.</summary>
    public void AddTile(string key)
    {
        if (Config.PanelKeys().Contains(key)) return;
        Config.Tiles = [.. Config.PanelKeys(), key];
        SaveConfig();
    }

    /// <summary>
    /// The user arranged the tiles. What is not among <paramref name="shown"/> (the whiteboard, while OBS is used) keeps
    /// its place.
    /// </summary>
    public void SetTileOrder(IReadOnlyList<string> shown)
    {
        var next = new Queue<string>(shown);
        List<string> keys = [.. Config.PanelKeys().Select(k => shown.Contains(k) && next.Count > 0 ? next.Dequeue() : k)];
        if (keys.SequenceEqual(Config.Tiles)) return;
        Config.Tiles = keys;
        SaveConfig();
    }

    /// <summary>
    /// Takes something off the panel, along with what only it used. If viewers see it, nothing is live afterwards.
    /// Returns what <see cref="RestoreTileAsync"/> needs to undo it; null when it is not there.
    /// </summary>
    public async Task<RemovedTile?> RemoveTileAsync(string key)
    {
        var keys = Config.PanelKeys().ToList();
        var at = keys.IndexOf(key);
        if (at < 0) return null;
        keys.RemoveAt(at);
        Config.Tiles = keys;
        // Free share, the whiteboard and the break are only no longer on the panel: their hotkeys go on working.
        if (key is StudioDefaults.ShareScene or LessonPlan.Whiteboard or LessonPlan.Break || Config.Scenes.FirstOrDefault(s => s.Key == key) is not { } scene)
        {
            SaveConfig();
            return new RemovedTile(key, key switch { LessonPlan.Whiteboard => "Whiteboard", LessonPlan.Break => "Break", _ => "Free share" }, at, null, [], false);
        }
        var live = LiveScene?.Key == key;
        if (live) TakeOffAir();
        Config.Scenes.Remove(scene);
        var orphans = TakeOrphans(scene.Items);
        SaveConfig();
        if (UsesObs && IsReady)
        {
            await InObsAsync(() => Api.RemoveSceneAsync(scene.ObsName));
            foreach (var source in orphans) await InObsAsync(() => Api.RemoveInputAsync(source.ObsName));
        }
        foreach (var item in scene.Items) item.ObsItemId = null;
        await SyncAsync();
        return new RemovedTile(key, scene.DisplayName, at, scene, orphans, live && !UsesObs);
    }

    /// <summary>Undoes <see cref="RemoveTileAsync"/>: the same tile at the same place, live again if it was.</summary>
    public async Task RestoreTileAsync(RemovedTile removed)
    {
        var keys = Config.PanelKeys().ToList();
        if (keys.Contains(removed.Key)) return;
        if (removed.Scene is { } scene)
        {
            foreach (var source in removed.Sources.Where(s => Config.FindSource(s.Id) is null)) Config.Sources.Add(source);
            // An assistant may have added others meanwhile: they keep the name and the hotkey they got.
            scene.DisplayName = FreeName(scene.DisplayName);
            if (StudioDefaults.UseOf(Config, scene.Hotkey) is not null) scene.Hotkey = StudioDefaults.FreeSceneHotkey(Config);
            Config.Scenes.Add(scene);
        }
        keys.Insert(Math.Min(removed.At, keys.Count), removed.Key);
        Config.Tiles = keys;
        SaveConfig();
        if (removed.Scene is null) return;
        await ApplyInObsAsync(removed.Scene);
        await SyncAsync();
        if (removed.WasLive && LiveScene is null) await PutOnAirAsync(removed.Scene);
    }

    /// <summary>The ready-made scenes of earlier versions come back onto the panel.</summary>
    public async Task BringBackEarlierAsync()
    {
        StudioDefaults.BringBackEarlier(Config);
        SaveConfig();
        await SyncAsync(force: true);
    }

    // ------------------------------------------------------------------ sources of these scenes

    /// <summary>The ids of the sources for a scene. Those that are not there yet are made.</summary>
    private List<string> SourcesFor(SceneType type, string name, IReadOnlyList<ScenePart> parts, string? picture) => type switch
    {
        SceneType.Slides => [ReadySource(StudioDefaults.Slides)],
        SceneType.Browser => [ReadySource(StudioDefaults.Browser)],
        SceneType.Camera => [ReadySource(StudioDefaults.Camera)],
        SceneType.Picture => [PictureSource(name, picture ?? throw new InvalidOperationException("Choose a picture."))],
        SceneType.Window when parts.Count == 1 => [SourceOf(parts[0])],
        SceneType.Split when parts.Count == 2 && parts[0].SourceId == parts[1].SourceId && parts[0].Window?.Handle == parts[1].Window?.Handle &&
                             (parts[0].Program is { } first ? parts[1].Program is { } second && first.IsSameAs(second) : parts[1].Program is null) =>
            throw new InvalidOperationException("Choose two different windows: one can't be on both halves."),
        SceneType.Split when parts.Count == 2 => [SourceOf(parts[0]), SourceOf(parts[1])],
        _ => throw new InvalidOperationException(type == SceneType.Split ? "Choose what each half shows." : "Choose a window."),
    };

    /// <summary>The slides can be chosen as such and as the window of the running slide show.</summary>
    private static List<string> AllDifferent(List<string> sources) => sources.Distinct().Count() == sources.Count
        ? sources
        : throw new InvalidOperationException("Choose two different windows: one can't be on both halves.");

    private string ReadySource(string id)
    {
        if (Config.FindSource(id) is null)
            Config.Sources.Add(StudioDefaults.CreateReady().FindSource(id) ?? throw new InvalidOperationException($"There is no source called “{id}”."));
        else if (Config.FindSource(id) is { Match.IsEmpty: true, Kind: SourceKind.Window } forgotten)
            forgotten.Match = StudioDefaults.CreateReady().FindSource(id)!.Match; // removed in Sources before
        return id;
    }

    private string SourceOf(ScenePart part)
    {
        if (part.Program is { } file) return ProgramSource(file);
        if (part.Window is not { } window) return ReadySource(part.SourceId ?? throw new InvalidOperationException("Choose a window."));
        // A running slide show and the clean browser have rules of their own: without black bars, and found again by themselves.
        var ready = StudioDefaults.CreateReady();
        foreach (var id in new[] { StudioDefaults.Slides, StudioDefaults.Browser })
            if (ready.FindSource(id)!.Match.Accepts(window, Windows)) return ReadySource(id);
        // The same window in two scenes is read once.
        if (Config.Sources.FirstOrDefault(s => s.OneWindow && _bindings.GetValueOrDefault(s.Id)?.Handle == window.Handle) is { } same) return same.Id;

        // The file of a Windows app is no name for people ("CalculatorApp"), its title is.
        var program = window.ClassName == WindowEnumerator.AppFrameClass ? window.Title : WindowMatchRule.ProgramName(window.ExeName);
        var source = new SourceDefinition
        {
            ObsName = FreeSourceName(program), Kind = SourceKind.Window, OneWindow = true, LastTitle = window.Title,
            Match = WindowMatchRule.FromWindow(window, includeTitle: false), Fallback = WindowFallback.ExactTitleOnly,
            Description = "The window you chose. When it closes, the next one you open in the same program takes its place.",
        };
        Config.Sources.Add(source);
        _bindings[source.Id] = new Binding { Initialized = !UsesObs, Handle = window.Handle };
        return source.Id;
    }

    private string PictureSource(string name, string file)
    {
        if (!File.Exists(file)) throw new InvalidOperationException("The picture is no longer there. Choose it again.");
        Directory.CreateDirectory(PictureFolder);
        var copy = Path.Combine(PictureFolder, Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(file).ToLowerInvariant());
        File.Copy(file, copy);
        var source = new SourceDefinition
        {
            ObsName = FreeSourceName(name), Kind = SourceKind.Picture, PictureFile = copy,
            Description = "A picture. ShowBright keeps a copy, so you can move or delete the original.",
        };
        Config.Sources.Add(source);
        return source.Id;
    }

    private string PictureFolder => Path.Combine(Store.Folder, "pictures");

    /// <summary>Copies of pictures whose scenes were removed in earlier runs (in this run they may still be brought back).</summary>
    private void RemoveUnusedPictures()
    {
        try
        {
            if (!Directory.Exists(PictureFolder)) return;
            var used = Config.Sources.Select(s => s.PictureFile).OfType<string>().Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(PictureFolder).Where(f => !used.Contains(Path.GetFileName(f)))) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The next start tries again.
        }
    }

    /// <summary>Removes the sources that were made for a scene and that no scene shows any more.</summary>
    private List<SourceDefinition> TakeOrphans(IEnumerable<SceneItemDefinition> items)
    {
        var orphans = items.Select(i => i.SourceId).Distinct().Select(Config.FindSource).OfType<SourceDefinition>()
            .Where(s => (s.OneWindow || s.Kind is SourceKind.Picture or SourceKind.Text) && !Config.IsUsed(s.Id)).ToList();
        foreach (var source in orphans)
        {
            Config.Sources.Remove(source);
            _bindings.Remove(source.Id);
            Live.StopWindow(source.Id);
        }
        return orphans;
    }

    /// <summary>
    /// The window of a source that shows one chosen window: that one while it is open. Once it closed, only a window opened
    /// after that takes its place. After a restart, the one with the title it had, else the front one that no other scene has.
    /// </summary>
    private WindowInfo? FindOneWindow(SourceDefinition source, IntPtr bound)
    {
        if (!_bindings.TryGetValue(source.Id, out var binding)) _bindings[source.Id] = binding = new Binding { Initialized = !UsesObs };
        var open = OpenWindows();
        if (open.FirstOrDefault(w => w.Handle == bound && IsOf(source, w)) is { } same)
        {
            source.LastTitle = same.Title;
            // While a Windows app is minimized, only its empty frame is left.
            return same.ExeName == WindowEnumerator.FrameHost ? same with { ExeName = source.Match.Executables[0] } : same;
        }
        var isStarting = DateTime.UtcNow < binding.StartsUntil;
        var fitting = open.Where(w => Fits(source, w, isStarting)).ToList();
        if (bound != IntPtr.Zero && !isStarting) binding.NotThese = [.. fitting.Select(w => w.Handle)];
        var free = fitting.Where(w => !binding.NotThese.Contains(w.Handle) && !IsAnothers(source, w) && !IsForOpening(w)).ToList();
        var found = free.FirstOrDefault(w => w.Title == source.LastTitle) ?? free.OrderBy(w => w.IsMinimized).ThenBy(w => w.ZOrder).FirstOrDefault();
        if (found is not null) source.LastTitle = found.Title;
        return found;
    }

    /// <summary>Another scene shows this window, or did before the restart.</summary>
    private bool IsAnothers(SourceDefinition source, WindowInfo w) => Config.UsedSources().Any(other => other.OneWindow && other.Id != source.Id &&
        (_bindings.GetValueOrDefault(other.Id) is { Handle: var handle } && handle != IntPtr.Zero
            ? handle == w.Handle
            : other.LastTitle == w.Title && source.LastTitle != w.Title && other.Match.Accepts(w, Windows)));

    /// <summary>While a program is opened for one scene, no other one takes the window that comes; and that one only when it is complete.</summary>
    private bool IsForOpening(WindowInfo w) => _opening is { } opening && !opening.Before.Contains(w.Handle);

    /// <summary>This window may be found for a source by itself. A program started with arguments, or by another one, is known by its title only.</summary>
    private bool Fits(SourceDefinition source, WindowInfo w, bool isStarting)
    {
        if (source.Program is not { } program || program.IsItself(w.ExeName)) return source.Match.Accepts(w, Windows);
        if (VideoCallWindows.IsCall(w)) return false;
        return (isStarting && program.CanHaveOpened(w.ExeName, Windows.GetExePath(w.ProcessId))) || (w.Title == source.LastTitle && IsOf(source, w));
    }

    /// <summary>The same program still, whatever its title is now (Windows gives the number of a closed window to new ones).</summary>
    private static bool IsOf(SourceDefinition source, WindowInfo w) =>
        source.Match.Executables.Contains(w.ExeName, StringComparer.OrdinalIgnoreCase) || w.ExeName.Equals(source.ProgramWindow, StringComparison.OrdinalIgnoreCase) ||
        (w is { IsMinimized: true, ClassName: WindowEnumerator.AppFrameClass } && w.ExeName == WindowEnumerator.FrameHost);

    private (long At, IReadOnlyList<WindowInfo> Windows) _openWindows;

    /// <summary>What the user can choose from, looked up once for all sources of a pass. Never a video call.</summary>
    private IReadOnlyList<WindowInfo> OpenWindows()
    {
        var now = Environment.TickCount64;
        if (_openWindows.Windows is null || now - _openWindows.At > 200) _openWindows = (now, Windows.GetShareableWindows());
        return _openWindows.Windows;
    }

    /// <summary>
    /// A minimized Windows app is asleep: Windows does not say which one it is until its window is back. The others are
    /// taken as they are.
    /// </summary>
    private async Task<IReadOnlyList<ScenePart>> AwakeAsync(IReadOnlyList<ScenePart> parts)
    {
        var awake = parts.ToList();
        for (var i = 0; i < awake.Count; i++)
        {
            if (awake[i].Window is not { } window) continue;
            var until = DateTime.UtcNow + (window.ExeName == WindowEnumerator.FrameHost && WindowGeometry.StartRestoring(window.Handle) ? RestoreWait : TimeSpan.Zero);
            WindowInfo? now;
            while ((now = Windows.Describe(window.Handle)) is { ExeName: WindowEnumerator.FrameHost } && DateTime.UtcNow < until) await Task.Delay(50);
            if (now is null or { ExeName: WindowEnumerator.FrameHost } || VideoCallWindows.IsCall(now))
                throw new InvalidOperationException($"“{window.Title}” can't be shown: it was closed, or it shows a video call now. Choose another window.");
            awake[i] = new ScenePart(null, now);
        }
        return awake;
    }

    /// <summary>A chosen window of this scene that is not open now: the user can choose another one.</summary>
    public bool LacksItsWindow(SceneDefinition scene) =>
        scene.Type is SceneType.Window or SceneType.Split &&
        (PartsOf(scene) is var parts && parts.Count < PartsNeeded(scene) || parts.Any(IsClosed)); // fewer: its source was removed in Sources

    private static int PartsNeeded(SceneDefinition scene) => scene.Type == SceneType.Split ? 2 : 1;

    private bool IsClosed(string sourceId) => Config.FindSource(sourceId) is { OneWindow: true, Enabled: true } &&
                                              LastStatuses.Any(s => s.SourceId == sourceId && s.State == SourceState.Missing);

    // ------------------------------------------------------------------ names and OBS

    private string FreeName(string name, SceneDefinition? except = null) =>
        Free(name.Trim().Length == 0 ? "Scene" : name.Trim(), n => Config.Scenes.Any(s => s != except && s.DisplayName.Equals(n, StringComparison.CurrentCultureIgnoreCase)));

    /// <summary>In OBS a scene and a source can't have the same name.</summary>
    private string FreeSceneObsName(string name) =>
        Free($"{name} (scene)", n => Config.Scenes.Any(s => s.ObsName.Equals(n, StringComparison.OrdinalIgnoreCase)));

    private string FreeSourceName(string name) =>
        Free(name.Trim().Length == 0 ? "Window" : name.Trim(), n => Config.Sources.Any(s => s.ObsName.Equals(n, StringComparison.OrdinalIgnoreCase)) ||
                                                                  Config.Scenes.Any(s => s.ObsName.Equals(n, StringComparison.OrdinalIgnoreCase)));

    private static string Free(string name, Func<string, bool> isTaken)
    {
        var free = name;
        for (var i = 2; isTaken(free); i++) free = $"{name} {i}";
        return free;
    }

    private static string IconOf(SceneType type) => type switch
    {
        SceneType.Slides => "\uE786",
        SceneType.Browser => "\uE774",
        SceneType.Split => "\uE90D",
        SceneType.Camera => "\uE714",
        SceneType.Picture => "\uE8B9",
        _ => "\uE737",
    };

    private string Describe(SceneType type, List<string> sources) => type switch
    {
        SceneType.Slides => "The PowerPoint slide show only, never the window you edit in",
        SceneType.Browser => "A browser without your tabs, history and sign-ins",
        SceneType.Split => $"{NameOf(sources[0])} on the left, {NameOf(sources[1])} on the right",
        SceneType.Camera => "Your camera on the whole picture",
        SceneType.Picture => "A picture",
        _ => $"One window of {NameOf(sources[0])}",
    };

    private string NameOf(string sourceId) => sourceId == StudioDefaults.Slides ? "the slides" : sourceId == StudioDefaults.Camera ? "the camera"
        : sourceId == StudioDefaults.Browser ? "the clean browser" : Config.FindSource(sourceId)?.DisplayName ?? "a window";

    /// <summary>With OBS, a scene is made there too; before OBS is connected, Set up studio makes it later.</summary>
    private async Task ApplyInObsAsync(SceneDefinition scene)
    {
        if (!UsesObs || !IsReady) return;
        await new StudioProvisioner(Api, Config, Windows).ApplySceneAsync(scene);
        SaveConfig();
    }

    /// <summary>What OBS no longer has need not be removed there.</summary>
    private static async Task InObsAsync(Func<Task> remove)
    {
        try { await remove(); }
        catch (ObsRequestException) { }
    }
}
