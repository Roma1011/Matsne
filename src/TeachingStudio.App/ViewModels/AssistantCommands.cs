using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using TeachingStudio.App.Services;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Assistants;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// Does what an AI assistant asks for (<see cref="AssistantTools"/>) in the panel. It fills the panel like the user does in
/// its windows. What the user has not allowed yet, a small window asks when it is needed; going live, recording, stream keys, the
/// list of names and the settings are out of its reach.
/// </summary>
public sealed class AssistantCommands(MainViewModel main)
{
    /// <summary>One that does not say who it is.</summary>
    internal const string NoName = "An AI assistant";
    private const int MaxName = 60, MaxNotes = 4000, MaxPrograms = 60;
    /// <summary>Assistants give up on an answer after a minute, some earlier.</summary>
    internal static TimeSpan ShowWait { get; set; } = TimeSpan.FromSeconds(25);
    /// <summary>How long the user has to answer, together with <see cref="ShowWait"/> less than a minute.</summary>
    internal static TimeSpan AnswerWait { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>After a no, an assistant that simply tries again does not bring the question back.</summary>
    internal static TimeSpan QuietAfterNo { get; set; } = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions Written = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string[] Looking = ["get_panel", "list_windows", "find_programs", "get_sessions"];

    private readonly StudioController _studio = main.Studio;
    /// <summary>One after another, also when two assistants ask at once.</summary>
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly HashSet<string> _met = [];
    private (DateTime Until, bool AboutViewers) _no;

    /// <summary>Something that was asked for and can't be done; the text is for the assistant and its user.</summary>
    private sealed class NotDone(string why) : Exception(why);

    /// <summary>Viewers would see something else, and the user has to agree to that first; the text says what.</summary>
    private sealed class AsksFirst(string wish) : Exception(wish);

    /// <summary>Where the programs of the Start menu are; tests have a menu of their own.</summary>
    internal string[] StartMenuFolders { get; set; } = [];
    /// <summary>The open windows; tests give their own.</summary>
    internal Func<IReadOnlyList<WindowInfo>> OpenWindows { get; set; } = main.Studio.Windows.GetShareableWindows;

    private AssistantSettings Settings => _studio.Config.Assistants;
    private string Seen => main.IsNothingLive ? "nothing" : main.LiveName;

    /// <summary>Called on the panel's thread.</summary>
    public async Task<AssistantAnswer> RunAsync(AssistantCall call)
    {
        var who = NameOf(call.Client);
        if (await AskUserAsync(who, null) is { } no) return new AssistantAnswer(no, true);
        if (_met.Add(who)) main.Log($"{who} is connected to ShowBright.");
        Arguments arguments;
        try { arguments = new Arguments(call.Tool, call.Arguments); }
        catch (NotDone e) { return new AssistantAnswer(e.Message, true); }
        try
        {
            return await TryAsync(who, call.Tool, arguments);
        }
        catch (AsksFirst first)
        {
            // Asked without holding up others; then everything is looked at again, for much can have changed meanwhile.
            if (await AskUserAsync(who, first.Message) is { } not) return new AssistantAnswer(not, true);
            arguments.MayShow = true;
            return await TryAsync(who, call.Tool, arguments);
        }
    }

    /// <summary>
    /// Makes sure that the user has allowed it, and asks when not. Returns null when it is allowed, otherwise what to tell
    /// the assistant.
    /// </summary>
    /// <param name="who">The assistant.</param>
    /// <param name="wish">What viewers would see; null for working in ShowBright at all.</param>
    private async Task<string?> AskUserAsync(string who, string? wish)
    {
        const string No = "The user has just said no in ShowBright. Do not try it again unless they ask you to.";
        var aboutViewers = wish is not null;
        var until = DateTime.UtcNow + AnswerWait;
        for (;;)
        {
            if (aboutViewers ? Settings.MayShow : Settings.Allowed) return null;
            if (_no.AboutViewers == aboutViewers && DateTime.UtcNow < _no.Until) return No;
            var left = until - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return Unanswered();
            var question = main.AssistantQuestion;
            var mine = question is null || (!aboutViewers && !question.IsAboutViewers);
            if (question is null)
            {
                main.Log(aboutViewers ? $"{who} asks for your agreement. {wish}" : $"{who} asks whether it may work in ShowBright.");
                question = main.AskAboutAssistant(who, wish);
            }

            var answered = await Task.WhenAny(question.Answered, Task.Delay(left)) == question.Answered;
            if (!mine) continue; // it was about something else; now there is room for this one
            if (!answered || question.Answered.IsCanceled)
            {
                // Whether it may work here can still be answered later. A late yes to showing something would do nothing.
                if (aboutViewers) question.Withdraw();
                return Unanswered();
            }
            if (!question.Answered.Result)
            {
                // Several calls can have waited for the same answer; it is told once.
                if (DateTime.UtcNow >= _no.Until || _no.AboutViewers != aboutViewers) main.Log(aboutViewers ? $"You did not let {Inside(who)} change what viewers see." : $"You did not let {Inside(who)} work in ShowBright.");
                _no = (DateTime.UtcNow + QuietAfterNo, aboutViewers);
                return No;
            }
            if (!aboutViewers && !Settings.Allowed)
            {
                main.AllowAssistants(alsoShow: false);
                main.Log("AI assistants may work in ShowBright.", LogLevel.Success);
            }
            if (aboutViewers && question.Always && !Settings.MayShow)
            {
                main.AllowAssistants(alsoShow: true);
                main.Log("AI assistants may change what viewers see.", LogLevel.Success);
            }
            return null;
        }

        string Unanswered() => aboutViewers
            ? "ShowBright asked the user, who did not answer in time. Nothing was changed. Ask them whether you should try again; a small window of ShowBright then waits for their click on Allow."
            : "ShowBright is asking the user right now, in a small window of its own. Tell them to click Allow there, then try again.";
    }

    private async Task<AssistantAnswer> TryAsync(string who, string tool, Arguments arguments)
    {
        try
        {
            Func<Task<string>>? later;
            await _turn.WaitAsync();
            try
            {
                var (text, then) = await main.ForAssistantAsync(who, () => DoAsync(tool, arguments));
                if (then is null) return new AssistantAnswer(text);
                later = then;
            }
            finally
            {
                _turn.Release();
            }
            return new AssistantAnswer(await later());
        }
        catch (Exception e) when (e is not AsksFirst)
        {
            if (e is not (NotDone or InvalidOperationException or IOException or UnauthorizedAccessException)) main.LogFile?.Write(e, "Assistant");
            if (!Looking.Contains(tool)) main.Log($"{who} could not do something: {e.Message}", LogLevel.Warning);
            return new AssistantAnswer(e.Message, true);
        }
    }

    /// <summary>The name as it is written in the middle of a sentence.</summary>
    internal static string Inside(string who) => who == NoName ? "an AI assistant" : who;

    /// <summary>What an assistant calls itself, as people know it. It comes from outside: short, and without anything odd.</summary>
    internal static string NameOf(string client)
    {
        var name = Clean(client, 40);
        var lower = name.ToLowerInvariant();
        return lower.Contains("claude-code") || lower.Contains("claude code") ? "Claude Code"
            : lower.StartsWith("claude") || lower.StartsWith("local-agent-mode") ? "Claude"
            : lower.StartsWith("cursor") ? "Cursor"
            : lower.StartsWith("codex") ? "Codex"
            : lower.StartsWith("visual studio code") || lower.StartsWith("vscode") ? "Visual Studio Code"
            : name.Length == 0 ? NoName : name;
    }

    /// <summary>The answer, or the part of it that takes a while: others can go on meanwhile.</summary>
    private async Task<(string Text, Func<Task<string>>? Later)> DoAsync(string tool, Arguments a)
    {
        switch (tool)
        {
            case "get_panel": return (Panel(), null);
            case "list_windows": return (Windows(), null);
            case "find_programs": return (await ProgramsAsync(a.Text("name") ?? ""), null);
            case "add_scene": return (await AddAsync(a), null);
            case "change_scene": return (await ChangeAsync(a), null);
            case "remove_scene": return (await RemoveAsync(a), null);
            case "arrange_scenes": return (Arrange(a.Texts("scenes")), null);
            case "show_scene": return await ShowAsync(a, a.Needed("scene"), a.Number("minutes", 1, LessonPlan.MaxMinutes));
            case "show_on_screen": return (Overlay(a, a.Needed("what"), a.Number("minutes", 1, 180), a.Text("text")), null);
            case "hide_from_screen": return (HideOverlay(a, a.Needed("what")), null);
            case "get_sessions": return (Sessions(), null);
            case "save_session": return (SaveSession(a), null);
            default: throw new NotDone($"ShowBright has no tool called {tool}.");
        }
    }

    // ------------------------------------------------------------------ looking

    private string Panel()
    {
        var config = _studio.Config;
        return new JsonObject
        {
            ["viewers_see"] = Seen,
            ["audience_view_is_open"] = main.IsStudentViewOpen,
            ["streaming_now"] = main.Live.IsRunning,
            ["recording_now"] = main.Recording.IsRecording,
            ["changing_what_viewers_see"] = Settings.MayShow ? "allowed" : "ShowBright asks the user each time",
            ["scenes"] = new JsonArray([.. config.PanelKeys().Select(Describe)]),
        }.ToJsonString(Written);

        JsonNode Describe(string key)
        {
            if (config.PanelScenes().FirstOrDefault(s => s.Key == key) is not { } scene) return new JsonObject { ["id"] = key, ["name"] = TileName(key), ["shows"] = KindOf(key) };
            var node = new JsonObject { ["id"] = key, ["name"] = scene.DisplayName, ["shows"] = KindOf(scene.Type) };
            var parts = _studio.PartsOf(scene);
            if (scene.Type == SceneType.Window && parts.Count > 0) node["program"] = PartName(parts[0]);
            if (scene.Type == SceneType.Split && parts.Count == 2) (node["left"], node["right"]) = (PartName(parts[0]), PartName(parts[1]));
            if (scene.Type is SceneType.Window or SceneType.Split) node["is_open"] = !_studio.LacksItsWindow(scene);
            if (scene.Type is null) node["description"] = scene.Description;
            node["hotkey"] = scene.Hotkey;
            if (scene.Hotkey.Length > 0 && main.HotkeyProblemOf(key) is { } problem) node["hotkey_does_not_work"] = problem;
            if (scene.HasCameraSwitch) node["camera_in_corner"] = scene.CameraOn;
            node["is_what_viewers_see"] = main.Tools.CoverName is null && _studio.LiveScene?.Key == key;
            return node;
        }
    }

    private string PartName(string sourceId) => sourceId switch
    {
        StudioDefaults.Slides => "slides",
        StudioDefaults.Camera => "camera",
        StudioDefaults.Browser => "clean_browser",
        _ => _studio.WindowNow(sourceId) is { } window
            ? $"{_studio.Config.FindSource(sourceId)?.DisplayName}, window “{Clean(window.Title, 120)}”"
            : _studio.Config.FindSource(sourceId)?.DisplayName ?? "nothing",
    };

    private string Windows() => new JsonObject
    {
        ["windows"] = new JsonArray([.. OpenWindows().Select(w => new JsonObject
        {
            ["id"] = $"w{w.Handle}", ["program"] = ProgramOf(w), ["title"] = Clean(w.Title, 200), ["minimized"] = w.IsMinimized,
        })]),
    }.ToJsonString(Written);

    private static string ProgramOf(WindowInfo w) => w.ClassName == WindowEnumerator.AppFrameClassName ? w.Title : WindowMatchRule.ProgramName(w.ExeName);

    private async Task<string> ProgramsAsync(string name)
    {
        var found = (await StartMenu.FindAsync(name, StartMenuFolders)).Select(p => p.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        var result = new JsonObject { ["programs"] = new JsonArray([.. found.Take(MaxPrograms).Select(n => JsonValue.Create(n))]) };
        if (found.Count > MaxPrograms) result["note"] = $"There are {found.Count - MaxPrograms} more. Search with a part of the name.";
        if (found.Count == 0) result["note"] = "Nothing in the Start menu has this in its name. If the program is open, list_windows has its window.";
        return result.ToJsonString(Written);
    }

    // ------------------------------------------------------------------ filling the panel

    private async Task<string> AddAsync(Arguments a)
    {
        var (kind, name) = (a.Needed("shows"), a.Text("name"));
        name = name is null ? null : Clean(name, MaxName);
        foreach (var (argument, needs) in new[] { ("program", "program"), ("left", "side_by_side"), ("right", "side_by_side"), ("picture", "picture") })
            if (kind != needs && a.Text(argument) is not null) throw new NotDone($"“{argument}” goes only with shows: {needs}.");
        var hotkey = a.Text("hotkey") is { } keys ? Hotkey(keys, null) : null;

        if (kind is "whiteboard" or "break" or "free_share")
        {
            var key = kind switch { "whiteboard" => LessonPlan.Whiteboard, "break" => LessonPlan.Break, _ => StudioDefaults.ShareScene };
            if (_studio.UsesObs && kind != "free_share") throw new NotDone("The whiteboard and the break need ShowBright's own engine, and OBS is chosen in Settings.");
            if (_studio.Config.PanelKeys().Contains(key)) throw new NotDone($"{TileName(key)} is on the panel already.");
            main.AddTile(key, TileName(key));
            return $"{TileName(key)} is on the panel, last in the order. Its id is {key}.{(name is null && hotkey is null ? "" : " It keeps its own name and hotkey.")}";
        }

        SceneType type;
        List<ScenePart> parts = [];
        string? picture = null;
        string suggested;
        switch (kind)
        {
            case "slides": (type, suggested) = (SceneType.Slides, "PowerPoint slides"); break;
            case "clean_browser": (type, suggested) = (SceneType.Browser, "Clean browser"); break;
            case "camera": (type, suggested) = (SceneType.Camera, "Camera"); break;
            case "picture":
                picture = PictureAt(a.Needed("picture"));
                (type, suggested) = (SceneType.Picture, Path.GetFileNameWithoutExtension(picture));
                break;
            case "program":
                parts = [await PartAsync(a.Needed("program"), half: false)];
                (type, suggested) = (SceneType.Window, NameOf(parts[0]));
                break;
            case "side_by_side":
                parts = [await PartAsync(a.Needed("left"), half: true), await PartAsync(a.Needed("right"), half: true)];
                (type, suggested) = (SceneType.Split, $"{NameOf(parts[0])} and {NameOf(parts[1])}");
                break;
            default: throw new NotDone($"“shows” can't be {kind}.");
        }
        if (type is SceneType.Slides or SceneType.Browser or SceneType.Camera && _studio.Config.PanelScenes().FirstOrDefault(s => s.Type == type) is { } there)
            throw new NotDone($"It is on the panel already: “{there.DisplayName}” ({there.Key}).");

        var scene = await main.AddSceneAsync(type, string.IsNullOrEmpty(name) ? FreeShareViewModel.Shorten(suggested) : name, parts, picture, hotkey);
        return $"“{scene.DisplayName}” is on the panel, last in the order. Its id is {scene.Key}{HotkeyText(scene)}. Viewers still see {Seen}.{Remarks(scene)}";
    }

    private async Task<string> ChangeAsync(Arguments a)
    {
        var scene = Scene(a.Needed("scene"));
        var name = a.Text("name") is { } wanted ? Clean(wanted, MaxName) : null;
        if (name is { Length: 0 }) throw new NotDone("The new name is empty.");
        var hotkey = a.Text("hotkey") is { } keys ? Hotkey(keys, scene) : null;
        var camera = a.Flag("camera");
        var (program, left, right, file) = (a.Text("program"), a.Text("left"), a.Text("right"), a.Text("picture"));
        if (name is null && hotkey is null && camera is null && program is null && left is null && right is null && file is null) throw new NotDone("Say what should change.");
        if (program is not null && scene.Type != SceneType.Window) throw new NotDone($"{scene.DisplayName} does not show a program. Remove it and add another scene.");
        if ((left ?? right) is not null && scene.Type != SceneType.Split) throw new NotDone($"{scene.DisplayName} does not have two halves. Remove it and add another scene.");
        if (file is not null && scene.Type != SceneType.Picture) throw new NotDone($"{scene.DisplayName} does not show a picture. Remove it and add another scene.");
        if (camera is not null && !scene.HasCameraSwitch) throw new NotDone($"{scene.DisplayName} has no place for the camera in its corner.");
        var changesPicture = program is not null || left is not null || right is not null || file is not null || (camera is { } on && on != scene.CameraOn);

        // First everything that can be wrong, so that nothing is half changed.
        List<ScenePart>? parts = program is not null ? [await PartAsync(program, half: false)] : null;
        if ((left ?? right) is not null)
        {
            var before = _studio.PartsOf(scene);
            if (before.Count < 2 && (left is null || right is null)) throw new NotDone("One half of it is gone. Give both, left and right.");
            parts = [left is null ? new ScenePart(before[0]) : await PartAsync(left, half: true), right is null ? new ScenePart(before[1]) : await PartAsync(right, half: true)];
        }
        var picture = file is null ? null : PictureAt(file);
        if (changesPicture && _studio.LiveScene?.Key == scene.Key) NeedsShowing(a, $"It would change “{scene.DisplayName}”, which viewers see now.");

        if (name is not null || hotkey is not null || parts is not null || picture is not null)
            await main.ChangeSceneAsync(scene, name ?? scene.DisplayName, hotkey ?? scene.Hotkey, parts, picture);
        if (camera is { } wish && wish != scene.CameraOn) await main.ToggleSceneCameraAsync(scene.Key);
        return $"“{scene.DisplayName}” is changed{HotkeyText(scene)}.{(camera is null ? "" : $" The camera in its corner is {(scene.CameraOn ? "on" : "off")}.")}{Remarks(scene)}";
    }

    private async Task<string> RemoveAsync(Arguments a)
    {
        var key = KeyOf(a.Needed("scene"));
        var name = NameOnPanel(key);
        if (_studio.LiveScene?.Key == key && key != StudioDefaults.ShareScene) NeedsShowing(a, $"It would remove “{name}”, which viewers see now. They would see nothing until you show something else.");
        // The whiteboard and the break can be planned without being on the panel.
        var planned = key is LessonPlan.Whiteboard or LessonPlan.Break ? [] : _studio.Config.Lessons.Where(l => l.Parts.Any(p => p.Show == key)).Select(l => $"“{l.Name}”").ToList();
        await main.RemoveTileAsync(key);
        return $"“{name}” is off the panel. The user can bring it back with Undo within twenty seconds.{(planned.Count == 0 ? "" : $" Parts of the session {string.Join(", ", planned)} have no picture without it.")}";
    }

    private string Arrange(IReadOnlyList<string> scenes)
    {
        var first = scenes.Select(KeyOf).ToList();
        if (first.Distinct().Count() < first.Count) throw new NotDone("One of them is there twice.");
        // With OBS, the whiteboard and the break keep their places unseen.
        var shown = main.Tiles.OfType<PanelTileViewModel>().Select(t => t.Key).ToList();
        main.ArrangeTiles([.. first.Where(shown.Contains), .. shown.Except(first)]);
        var order = string.Join(", ", main.Tiles.OfType<PanelTileViewModel>().Select(t => t.Name));
        main.Log($"The order on the panel is now: {order}.", LogLevel.Success);
        return $"The order on the panel is now: {order}.";
    }

    /// <summary>What is worth knowing about a scene that was just added or changed.</summary>
    private string Remarks(SceneDefinition scene)
    {
        var text = "";
        var sources = _studio.PartsOf(scene).Select(_studio.Config.FindSource).OfType<SourceDefinition>().ToList();
        if (scene.Type is SceneType.Window or SceneType.Split && sources.FirstOrDefault(s => s.Program is not null && _studio.WindowNow(s.Id) is null)?.Program is { } closed)
            text += closed.NeedsClick
                ? $" {closed.Name} is not open. It is none of the installed programs, so ShowBright starts it for the first time only when the user clicks the scene."
                : $" {closed.Name} is not open; ShowBright opens it when the scene is shown.";
        if (sources.Any(s => s.OneWindow && s.Match.Executables.Any(ShareCandidateViewModel.IsBrowser) && s.Program?.Arguments?.Contains("--app", StringComparison.Ordinal) != true))
            text += " " + ShareCandidateViewModel.BrowserHint + " A scene that shows clean_browser hides the user's own tabs.";
        if (scene.Type == SceneType.Slides) text += " It shows something as soon as the user starts the slide show in PowerPoint.";
        return text;
    }

    private string HotkeyText(SceneDefinition scene) => scene.Hotkey.Length == 0 ? ", without a hotkey"
        : main.HotkeyProblemOf(scene.Key) is { } problem ? $", but its hotkey does not work: {problem.TrimEnd('.')}" : $", and its hotkey is {scene.Hotkey}";

    // ------------------------------------------------------------------ what viewers see

    /// <summary>Called when everything else is in order, just before something changes: the user is asked for nothing that can't be done.</summary>
    private void NeedsShowing(Arguments a, string wish)
    {
        if (!Settings.MayShow && !a.MayShow) throw new AsksFirst(wish);
    }

    private async Task<(string, Func<Task<string>>?)> ShowAsync(Arguments a, string what, int? minutes)
    {
        var scene = FindScene(what);
        var key = scene?.Key ?? KeyOf(what, offPanelToo: true);
        if (minutes is not null && key != LessonPlan.Break) throw new NotDone("“minutes” goes only with break.");
        switch (key)
        {
            case StudioDefaults.ShareScene:
                throw new NotDone("With Free share the user picks the window themself. To show a certain window, add a scene for it.");
            case LessonPlan.Whiteboard or LessonPlan.Break when _studio.UsesObs:
                throw new NotDone("The whiteboard and the break need ShowBright's own engine, and OBS is chosen in Settings.");
            case LessonPlan.Whiteboard:
                NeedsShowing(a, "It would show viewers the whiteboard.");
                await main.ShowPlannedAsync(key, 0);
                return ("Viewers see the whiteboard now." + Audience(), null);
            case LessonPlan.Break:
                NeedsShowing(a, $"It would show viewers the break{(minutes is null ? "" : $" of {Minutes(minutes.Value)}")}, with its countdown.");
                main.Tools.StartBreak(minutes);
                return ("Viewers see the break with its countdown now." + Audience(), null);
        }

        NeedsShowing(a, $"It would show viewers “{scene!.DisplayName}”.");
        var showing = main.ShowForAssistantAsync(scene);
        if (showing.IsCompleted) return (Result(await showing), null);
        return ("", async () =>
        {
            if (await Task.WhenAny(showing, Task.Delay(ShowWait)) == showing) return Result(await showing);
            return $"ShowBright is still opening the program. Viewers see “{scene!.DisplayName}” by itself when its window is there; until then they see {Seen}.";
        });

        string Result(string? problem) => problem is null ? $"Viewers see “{scene!.DisplayName}” now." + Audience() : throw new NotDone(problem);
    }

    /// <summary>It would be wrong to tell the user that people see it.</summary>
    private string Audience() => main.UsesObs || main.IsStudentViewOpen || main.Live.IsRunning || main.Recording.IsRecording ? "" : " But the audience view is closed, so nobody is watching yet: the user opens it in ShowBright.";

    private static string Minutes(int minutes) => minutes == 1 ? "1 minute" : $"{minutes} minutes";

    private string Overlay(Arguments a, string what, int? minutes, string? text)
    {
        var cards = main.Cards;
        if (!cards.CanShow) throw new NotDone("This needs ShowBright's own engine, and OBS is chosen in Settings.");
        if (minutes is not null && what != "timer") throw new NotDone("“minutes” goes only with timer.");
        if (text is not null && what == "timer") throw new NotDone("“text” goes only with message and link.");
        switch (what)
        {
            case "timer":
                NeedsShowing(a, $"It would put a timer{(minutes is null ? "" : $" of {Minutes(minutes.Value)}")} on the picture.");
                if (minutes is not null) cards.TimerMinutes = minutes.Value.ToString();
                cards.StopTimer();
                cards.ToggleTimer();
                return $"Viewers see a timer of {cards.TimerMinutes} minutes." + Audience();
            case "message":
                var message = Clean(text ?? "", 300, keepLines: true) is { Length: > 0 } words ? words : throw new NotDone("Give the message as text.");
                NeedsShowing(a, $"It would put this message on the picture: “{message}”");
                cards.Message = message;
                if (cards.ShowMessageCommand.CanExecute(null)) cards.ShowMessageCommand.Execute(null);
                return "Viewers see the message." + Audience();
            case "link":
                var link = Clean(text ?? "", 300) is { Length: > 0 } address ? address : throw new NotDone("Give the link as text.");
                NeedsShowing(a, $"It would put this link on the picture: {link}");
                cards.Link = link;
                if (cards.ShowLinkCommand.CanExecute(null)) cards.ShowLinkCommand.Execute(null);
                return "Viewers see the link." + Audience();
            default: throw new NotDone($"“what” can't be {what}.");
        }
    }

    private string HideOverlay(Arguments a, string what)
    {
        var cards = main.Cards;
        if (what is not ("timer" or "message" or "link" or "everything")) throw new NotDone($"“what” can't be {what}.");
        if (cards.AnyShown) NeedsShowing(a, what == "everything" ? "It would take the timer, the message and the link off the picture." : $"It would take the {what} off the picture.");
        switch (what)
        {
            case "timer": cards.StopTimer(); break;
            case "message": if (cards.IsMessageShown) cards.HideMessageCommand.Execute(null); break;
            case "link": if (cards.IsLinkShown) cards.HideLinkCommand.Execute(null); break;
            default: cards.HideAll(); break;
        }
        main.Log(what == "everything" ? "Nothing is over the picture any more." : $"The {what} is no longer over the picture.");
        return what == "everything" ? "Nothing is over the viewers' picture any more." : $"The {what} is no longer over the viewers' picture.";
    }

    // ------------------------------------------------------------------ sessions

    private string Sessions() => new JsonObject
    {
        ["sessions"] = new JsonArray([.. _studio.Config.Lessons.Select(plan => new JsonObject
        {
            ["name"] = plan.Name, ["minutes"] = plan.TotalMinutes(), ["is_chosen"] = main.Lesson.Selected?.Id == plan.Id,
            ["is_running"] = main.Lesson.IsRunning && main.Lesson.Run?.Plan?.Id == plan.Id,
            ["parts"] = new JsonArray([.. plan.Parts.Select(Describe)]),
        })]),
    }.ToJsonString(Written);

    private JsonNode Describe(LessonPart part)
    {
        var node = new JsonObject { ["title"] = part.Title, ["minutes"] = part.Minutes };
        if (main.Lesson.NameOfShow(part.Show) is { Length: > 0 } show) node["scene"] = show;
        if (part.Notes.Length > 0) node["notes"] = part.Notes;
        return node;
    }

    private string SaveSession(Arguments a)
    {
        var name = Clean(a.Needed("name"), 80);
        if (name.Length == 0) throw new NotDone("The session needs a name.");
        var parts = a.Objects("parts").Select(p => new LessonPart
        {
            Title = Clean(p.Needed("title"), 120) is { Length: > 0 } title ? title : throw new NotDone("A part has no title."),
            Minutes = p.Number("minutes", 1, LessonPlan.MaxMinutes) ?? throw new NotDone("“minutes” is missing in a part."),
            Show = p.Text("scene") is { Length: > 0 } scene ? PlannedKey(scene) : null,
            Notes = Clean(p.Text("notes") ?? "", MaxNotes, keepLines: true),
        }).ToList();
        if (parts.Count is 0 or > 100) throw new NotDone("A session has between 1 and 100 parts.");
        // The window for sessions keeps what it shows and would write over this.
        if (Application.Current.Windows.OfType<LessonWindow>().Any(w => w.IsVisible)) throw new NotDone("The user is working on the sessions in ShowBright now. Ask them to close that window first.");

        var plans = _studio.Config.Lessons;
        var there = plans.FirstOrDefault(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (there is not null && a.Flag("replace") != true) throw new NotDone($"There is a session called “{there.Name}” already. Choose another name, or replace it when the user agrees.");
        var plan = new LessonPlan { Name = name, Parts = parts };
        if (there is null) plans.Add(plan);
        else (plan.Id, plans[plans.IndexOf(there)]) = (there.Id, plan);
        if (!main.Lesson.IsRunning) _studio.Config.CurrentLesson = plan.Id;
        _studio.SaveConfig();
        main.Lesson.Reload();
        var text = $"The session “{plan.Name}” is {(there is null ? "prepared" : "replaced")}: {parts.Count} parts, {plan.TotalMinutes()} minutes.";
        main.Log(text, LogLevel.Success);
        return text + (main.Lesson.IsRunning ? " Another session is running, and goes on as it was." : " The user starts it on the panel.");
    }

    private string PlannedKey(string what)
    {
        var key = FindScene(what)?.Key ?? KeyOf(what, offPanelToo: true);
        return key != StudioDefaults.ShareScene ? key : throw new NotDone("Free share can't be planned: the user picks the window themself.");
    }

    // ------------------------------------------------------------------ which scene

    private SceneDefinition? FindScene(string what)
    {
        var scenes = _studio.Config.PanelScenes().ToList();
        return scenes.FirstOrDefault(s => s.Key == what) ?? scenes.FirstOrDefault(s => s.DisplayName.Equals(what.Trim(), StringComparison.CurrentCultureIgnoreCase));
    }

    private SceneDefinition Scene(string what) => FindScene(what) ?? throw new NotDone(
        KeyOf(what, offPanelToo: true) is var key ? $"{TileName(key)} can't be changed; it can only be moved or removed." : "");

    /// <summary>The key of a scene, or of the whiteboard, the break or Free share.</summary>
    private string KeyOf(string what) => KeyOf(what, offPanelToo: false);

    private string KeyOf(string what, bool offPanelToo)
    {
        if (FindScene(what) is { } scene) return scene.Key;
        var key = Simple(what) switch
        {
            "whiteboard" => LessonPlan.Whiteboard, "break" => LessonPlan.Break, "free share" => StudioDefaults.ShareScene,
            _ => what == StudioDefaults.ShareScene ? what : null,
        };
        if (key is not null && (offPanelToo || _studio.Config.PanelKeys().Contains(key))) return key;
        var names = string.Join(", ", _studio.Config.PanelKeys().Select(k => $"“{NameOnPanel(k)}”"));
        throw new NotDone($"There is no “{Clean(what, 80)}” on the panel. {(names.Length == 0 ? "It is empty." : $"There are: {names}.")}");
    }

    private string NameOnPanel(string key) => _studio.Config.PanelScenes().FirstOrDefault(s => s.Key == key)?.DisplayName ?? TileName(key);
    private static string TileName(string key) => key switch { LessonPlan.Whiteboard => "Whiteboard", LessonPlan.Break => "Break", _ => "Free share" };
    private static string KindOf(string key) => key switch { LessonPlan.Whiteboard => "whiteboard", LessonPlan.Break => "break", _ => "free_share" };
    private static string KindOf(SceneType? type) => type switch
    {
        SceneType.Window => "program", SceneType.Slides => "slides", SceneType.Split => "side_by_side", SceneType.Browser => "clean_browser",
        SceneType.Camera => "camera", SceneType.Picture => "picture", _ => "something the user has set up",
    };

    // ------------------------------------------------------------------ programs, windows and files

    private static string NameOf(ScenePart part) =>
        part.Program?.Name ?? (part.Window is { } w ? ProgramOf(w) : part.SourceId switch { StudioDefaults.Slides => "Slides", StudioDefaults.Camera => "Camera", _ => "Browser" });

    /// <summary>What a program, a window or a half is called in the arguments, looked up.</summary>
    private async Task<ScenePart> PartAsync(string what, bool half)
    {
        what = what.Trim();
        if (half)
            switch (Simple(what))
            {
                case "slides" or "powerpoint slides": return new ScenePart(StudioDefaults.Slides);
                case "camera": return new ScenePart(StudioDefaults.Camera);
                case "clean browser": return new ScenePart(StudioDefaults.Browser);
            }
        if (what.Length > 1 && what[0] == 'w' && long.TryParse(what[1..], out var handle))
            return new ScenePart(null, OpenWindows().FirstOrDefault(w => w.Handle == (nint)handle) ?? throw new NotDone($"The window {what} is not open any more. Look again with list_windows."));
        if (what.IndexOfAny(['\\', '/', ':', '%']) >= 0) return new ScenePart(null, null, await ProgramAtAsync(what));
        if (what.Length == 0) throw new NotDone("Say which program.");

        var found = await StartMenu.FindAsync(what, StartMenuFolders);
        var best = found.Where(p => StartMenu.Distance(p.Name, what) == StartMenu.Distance(found[0].Name, what)).ToList();
        if (best.Count == 1) return new ScenePart(null, null, best[0]);
        if (best.Count > 1)
        {
            // Two shortcuts of one name to different programs: only the path tells them apart.
            var sameName = best.Select(p => p.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() == 1;
            throw new NotDone($"Several programs fit “{Clean(what, 60)}”: {string.Join(", ", best.Take(12).Select(p => sameName ? p.Path : p.Name).Distinct())}. Give the whole {(sameName ? "path" : "name")} of one.");
        }
        // Apps of the Microsoft Store are in no folder of the Start menu.
        var windows = OpenWindows().Where(w => StartMenu.Distance(ProgramOf(w), what) == 0 || StartMenu.Distance(w.Title, what) == 0).ToList();
        if (windows.Count == 1) return new ScenePart(null, windows[0]);
        throw new NotDone($"There is no program called “{Clean(what, 60)}” in the Start menu. Search with find_programs, or ask the user to open it and take its window from list_windows.");
    }

    private async Task<ProgramFile> ProgramAtAsync(string typed)
    {
        var path = FileHere(typed);
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new NotDone("Give the .exe file of the program itself, or its name as in the Start menu.");
        var program = ProgramFile.Read(path);
        if (program.IsInstalled) return program;
        // Programs installed for this user only are in a folder where everything can be put.
        return (await StartMenu.FindAsync("", StartMenuFolders)).Any(p => p.Path.Equals(program.Path, StringComparison.OrdinalIgnoreCase)) ? program : program with { NeedsClick = true };
    }

    private static string PictureAt(string typed)
    {
        var path = FileHere(typed);
        if (!File.Exists(path)) throw new NotDone($"There is no file at {path}.");
        PictureFiles.Open(path); // says in words why it can't be shown
        return path;
    }

    /// <summary>
    /// The whole path of a file on this computer. Another computer is not even asked: Windows would tell it who the user is.
    /// </summary>
    private static string FileHere(string typed)
    {
        var path = Environment.ExpandEnvironmentVariables(typed.Trim()).Trim('"', ' ');
        if (path.Contains('"')) throw new NotDone("Give only the path of the file, without anything behind it.");
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
            throw new NotDone("Only files on this computer can be used, not on the network.");
        if (!Path.IsPathFullyQualified(path)) throw new NotDone($@"“{Clean(path, 120)}” is not a whole path, such as C:\Program Files\Player\player.exe.");
        path = Path.GetFullPath(path);
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown)
            throw new NotDone("Only files on this computer can be used, not on the network.");
        return path;
    }

    /// <summary>The hotkey as ShowBright writes it; "" for none. It has to be free.</summary>
    private string Hotkey(string typed, SceneDefinition? scene)
    {
        if (typed.Trim().Length == 0) return "";
        // "1" would be read as the number of a key.
        var keys = string.Join('+', typed.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(k => k is [>= '0' and <= '9'] ? "D" + k : k));
        HotkeyGesture gesture;
        try { gesture = HotkeyGesture.Parse(keys); }
        catch (FormatException e) { throw new NotDone($"{e.Message} Write it like Ctrl+Alt+F9."); }
        if (gesture.IsEmpty || (gesture.Modifiers & ~System.Windows.Input.ModifierKeys.Shift) == 0) throw new NotDone("A hotkey works in every program, so it needs Ctrl, Alt or Win, such as Ctrl+Alt+F9.");
        var hotkey = gesture.ToString();
        if (StudioDefaults.UseOf(_studio.Config, hotkey, except: scene) is { } other) throw new NotDone($"{hotkey} is already the hotkey of {other}. Choose other keys.");
        return hotkey;
    }

    private static string Simple(string text) => text.Trim().ToLowerInvariant().Replace('_', ' ').Replace('-', ' ');

    /// <summary>One line, without control characters, not longer than allowed.</summary>
    internal static string Clean(string text, int max, bool keepLines = false)
    {
        var clean = new string([.. text.ReplaceLineEndings("\n").Select(c => c == '\n' && keepLines ? c : char.IsControl(c) || c is '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') ? ' ' : c)]).Trim();
        return clean.Length <= max ? clean : clean[..(char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max)].TrimEnd();
    }

    /// <summary>The arguments of a tool, compared with what it takes: a wrong name is said, not passed over.</summary>
    private sealed class Arguments
    {
        private readonly JsonObject _given;

        /// <summary>The user has agreed to what this call shows to viewers.</summary>
        public bool MayShow { get; set; }

        public Arguments(string tool, JsonObject given) : this(given, AssistantTools.List().FirstOrDefault(t => (string?)t!["name"] == tool)?["inputSchema"]) { }

        private Arguments(JsonObject given, JsonNode? schema)
        {
            _given = given;
            var known = (schema?["properties"] as JsonObject)?.Select(p => p.Key).ToList() ?? [];
            if (given.Select(p => p.Key).FirstOrDefault(k => !known.Contains(k)) is { } strange)
                throw new NotDone($"“{Clean(strange, 40)}” is unknown here. {(known.Count == 0 ? "Nothing can be given." : $"Known are: {string.Join(", ", known)}.")}");
        }

        public string? Text(string name) => _given[name] switch
        {
            null => null,
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            _ => throw new NotDone($"“{name}” is a text."),
        };

        public string Needed(string name) => Text(name) ?? throw new NotDone($"“{name}” is missing.");

        public int? Number(string name, int from, int to)
        {
            if (_given[name] is not { } node) return null;
            var number = node is JsonValue value ? value.TryGetValue<double>(out var d) ? d : value.TryGetValue<string>(out var text) && double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : double.NaN : double.NaN;
            return number >= from && number <= to ? (int)Math.Round(number) : throw new NotDone($"“{name}” is a number from {from} to {to}.");
        }

        public bool? Flag(string name) => _given[name] switch
        {
            null => null,
            JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
            JsonValue value when value.TryGetValue<string>(out var text) && bool.TryParse(text, out var flag) => flag,
            _ => throw new NotDone($"“{name}” is true or false."),
        };

        public IReadOnlyList<string> Texts(string name) => _given[name] is JsonArray { Count: > 0 } list
            ? [.. list.Select(n => n is JsonValue v && v.TryGetValue<string>(out var text) ? text : throw new NotDone($"“{name}” is a list of texts."))]
            : throw new NotDone($"“{name}” is a list of texts.");

        public IReadOnlyList<Arguments> Objects(string name)
        {
            var schema = AssistantTools.List().First(t => (string?)t!["name"] == "save_session")!["inputSchema"]!["properties"]![name]!["items"];
            return _given[name] is JsonArray { Count: > 0 } list
                ? [.. list.Select(n => n is JsonObject o ? new Arguments(o, schema) : throw new NotDone($"“{name}” is a list of objects."))]
                : throw new NotDone($"“{name}” is a list with at least one part.");
        }
    }
}
