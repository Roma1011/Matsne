using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>Everything the search (Ctrl+K) can find, as it is at the moment: only what can be done now, by its current name.</summary>
internal sealed class PaletteItems(MainViewModel main)
{
    public IReadOnlyList<PaletteItem> All()
    {
        var items = new List<PaletteItem>();
        var (tools, ink, cards, lesson, config) = (main.Tools, main.Ink, main.Cards, main.Lesson, main.Studio.Config);

        foreach (var tile in main.Scenes)
            items.Add(new PaletteItem(tile.DisplayName, "Show", tile.Icon, tile.SwitchCommand, tile.Key, tile.Hotkey, "scene live " + tile.Description));
        Add("Add a scene", "Panel", "\uE710", main.AddSceneCommand, "", "new tile card window program picture camera slides");
        foreach (var tile in main.Scenes)
            items.Add(new PaletteItem($"Change {tile.DisplayName}", "Panel", "\uE70F", new RelayCommand(() => main.EditTile(tile.Key)), null, "", "edit rename hotkey window"));
        if (!main.UsesObs)
            foreach (var tile in main.Scenes)
                items.Add(new PaletteItem($"Arrange {tile.DisplayName}", "Panel", "\uF246", new RelayCommand(() => main.ArrangeTile(tile.Key)), null, "", "layout logo text overlay move size place picture over"));
        items.Add(new PaletteItem("Free share: choose a window", "Show", main.Share.Tile.Icon, main.Share.ChooseCommand, null, main.Share.Tile.Hotkey, "share any app program"));
        if (!main.UsesObs)
        {
            Add(tools.IsWhiteboard ? "Close whiteboard" : "Whiteboard", "Show", "\uEE56", tools.ToggleWhiteboardCommand, tools.WhiteboardHotkey, "board draw");
            Add(tools.IsBreak ? "End break" : "Break with a countdown", "Show", "\uEC32", tools.ToggleBreakCommand, tools.BreakHotkey, "pause coffee");
        }
        Add(main.LiveCameraOn ? "Turn camera off" : "Turn camera on", "Tool", "\uE714", main.ToggleLiveCameraCommand, config.CameraHotkey, "webcam corner");
        if (!main.UsesObs)
        {
            Add(tools.IsZoomed ? "Zoom out" : "Zoom in around the mouse", "Tool", "\uE8A3", tools.ToggleZoomCommand, tools.ZoomHotkey, "enlarge magnify");
            foreach (var level in tools.Levels) Add($"Zoom {level.Text}", "Tool", "\uE8A3", level.SelectCommand, "", "enlarge");
            Add(tools.Spotlight ? "Spotlight off" : "Spotlight", "Tool", "\uEA80", tools.ToggleSpotlightCommand, tools.SpotlightHotkey, "dark focus");
            Add(tools.ShowPointer ? "Hide the circle around the mouse" : "Show a circle around the mouse", "Tool", "\uE8B0", tools.TogglePointerCommand, "", "pointer cursor click");
            Add(tools.ShowKeys ? "Stop showing pressed keys" : "Show pressed keys", "Tool", "\uE765", tools.ToggleKeysCommand, "", "keyboard shortcuts");
            Add("Take a snapshot", "Tool", "\uE722", main.SnapshotCommand, main.SnapshotHotkey, "picture screenshot save copy");
            Add(main.Recording.IsRecording ? "Stop recording" : "Start recording", "Tool", "\uE7C8", main.Recording.ToggleCommand, main.Recording.Hotkey, "record video mp4");
            Add(cards.IsTimerOn ? "Stop the timer" : $"Start a {config.Cards.TimerMinutes} minute timer", "Tool", "\uE916", cards.ToggleTimerCommand, cards.Hotkey, "countdown exercise");
            Add("Pick a name", "Tool", "\uE716", cards.PickCommand, "", "random name");
            if (cards.AnyShown) Add("Take everything off the picture", "Tool", "\uE894", new RelayCommand(cards.HideAll), "", "hide timer message link name");
        }
        Add(ink.IsDrawing ? "Pen off" : "Draw", "Tool", "\uE76D", ink.ToggleDrawingCommand, ink.DrawHotkey, "pen annotate ink");
        Add("Clear all ink", "Tool", "\uE74D", ink.ClearCommand, ink.ClearHotkey, "erase delete drawing");

        Add("Start the session", "Session", "\uE768", lesson.StartCommand, lesson.IsRunning ? "" : main.NextPartHotkey, "plan begin clock lesson");
        Add("Next part of the session", "Session", "\uE893", lesson.NextCommand, main.NextPartHotkey, "plan lesson");
        Add("End the session", "Session", "\uE71A", lesson.EndCommand, "", "plan stop finish lesson");
        Add("Save a summary for viewers", "Session", "\uE8A5", lesson.SummaryCommand, "", "page html export");
        Add("Prepare sessions", "Session", "\uE70F", lesson.EditCommand, "", "plan edit new lesson");

        if (main.Live.IsRunning) Add("End the live stream", "Tool", "\uE93E", main.Live.StopCommand, "", "stop twitch youtube broadcast");
        Add(main.Live.IsRunning ? "Live stream" : "Go live on Twitch or YouTube", "Open", "\uE93E", main.Live.OpenCommand, "", "stream key broadcast youtube twitch online");
        Add("Open audience view", "Open", "\uE7F4", main.OpenProjectorCommand, "", "output window meet share");
        Add("Check before the session", "Open", "\uE9D5", main.ReadyCheckCommand, "", "ready test microphone");
        Add("Compact bar", "Open", "\uE73F", main.CompactCommand, main.CompactHotkey, "small dock mini");
        Add("Sources", "Open", "\uE737", main.OpenSourcesCommand, "", "windows programs manage");
        Add("Setup guide", "Open", "\uE7BE", main.OpenSetupGuideCommand, "", "camera screen help start");
        Add("Open the recordings folder", "Open", "\uE8B7", main.Recording.OpenFolderCommand, "", "files videos snapshots");
        Add("Start the clean browser", "Open", "\uE774", main.LaunchBrowserCommand, "", "edge chrome demo");
        foreach (var (page, words) in new[]
                 {
                     ("General", "theme light dark language privacy screenshot screen recording capture film hide show"), ("Viewers' picture", "break texts language quality"), ("Hotkeys", "keys shortcuts"),
                     ("Recording", "microphone folder chapters"), ("Clean browser", "edge chrome demo"), ("AI assistants", "mcp claude cursor codex chatgpt copilot agent connect api artificial intelligence"), ("Engine", "obs websocket"), ("About", "version log problem report news"),
                 })
            items.Add(new PaletteItem($"Settings: {page}", "Open", "\uE713", main.OpenSettingsCommand, page, "", words));

        return items.Where(i => i.Command.CanExecute(i.Parameter)).ToList();

        void Add(string title, string group, string icon, ICommand command, string? hotkey, string words) =>
            items.Add(new PaletteItem(title, group, icon, command, null, hotkey ?? "", words));
    }
}
