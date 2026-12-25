using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The pages of Settings. Nothing is changed until Save, except the theme, which can be seen at once, and the page AI
/// assistants, which changes other programs.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private string _passwordStatus = "";

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        _studio = main.Studio;
        Assistants = new AssistantsViewModel(main);
        var c = _studio.Config;

        UseBuiltInEngine = c.Engine == OutputEngine.BuiltIn;
        Host = c.Connection.Host;
        Port = c.Connection.Port;
        AutoConnect = c.Connection.AutoConnect;
        PixelPerfectOnSwitch = c.PixelPerfectOnSwitch;
        ShowInScreenshots = !c.HideControlPanelFromCapture;
        PreviewEnabled = c.PreviewEnabled;
        PreviewIntervalMs = c.PreviewIntervalMs;
        BrowserPath = c.DemoBrowser.BrowserPath;
        StartUrl = c.DemoBrowser.StartUrl;
        AppMode = c.DemoBrowser.AppMode;
        foreach (var scene in c.PanelScenes()) Hotkeys.Add(new HotkeyBindingViewModel(scene.Key, scene.DisplayName, scene.Hotkey));
        if (c.FindScene(StudioDefaults.ShareScene) is { } share) Hotkeys.Add(new HotkeyBindingViewModel(share.Key, "Free share: choose a window", share.Hotkey));
        foreach (var key in ToolKeys) Hotkeys.Add(new HotkeyBindingViewModel(key.Key, key.Name, key.Get(c) ?? "") { Heading = key.Heading });
        Hotkeys[0].Heading = "What viewers see";
        RecordFolder = c.Recording.Folder;
        RecordFolderHint = $"Leave it empty for {new RecordingSettings().FolderOrDefault}. If Windows Security does not let Matsne write there, " +
                           $"files go to {RecordingSettings.FallbackFolder}.";
        RecordMicrophone = c.Recording.RecordMicrophone;
        RecordSize = PictureSize.Named(c.Recording.Height);
        SaveChapters = c.Recording.SaveChapters;
        _theme = c.Panel.Theme;
        _language = StudentTexts.For(c.Tools.StudentLanguage);
        Microphones.Add(new MicrophoneChoice("", "Windows' default microphone"));
        try
        {
            foreach (var mic in TeachingStudio.Engine.Microphone.List())
                Microphones.Add(new MicrophoneChoice(mic.Id, mic.Name + (mic.IsDefault ? " (default now)" : "")));
        }
        catch (Exception e)
        {
            MicrophoneProblem = "The microphones could not be listed: " + e.Message;
        }
        if (c.Recording.Microphone.Length > 0 && Microphones.All(m => m.Id != c.Recording.Microphone))
            Microphones.Add(new MicrophoneChoice(c.Recording.Microphone, (c.Recording.MicrophoneName ?? "Microphone") + " (not connected)"));
        SelectedMicrophone = Microphones.First(m => m.Id == c.Recording.Microphone);
        _breakTitle = c.Tools.BreakTitle;
        _breakNote = c.Tools.BreakNote;
        _breakOver = c.Tools.BreakOver;

        var ws = ObsConfigFiles.ReadWebSocketConfig();
        ObsServerText = ws is null
            ? "OBS WebSocket settings were not found for this Windows user."
            : $"OBS's WebSocket server is {(ws.ServerEnabled ? "on" : "off")}, on port {ws.Port}, {(ws.AuthRequired ? "with a password" : "without a password")}.";
        if (ws is { AuthRequired: false })
            ObsServerText += " Turn authentication on in OBS: Tools, WebSocket Server Settings.";
        RefreshPasswordStatus();

        UseObsPasswordCommand = new RelayCommand(UseObsPassword);
        OpenConfigFolderCommand = new RelayCommand(() => Open(_studio.Store.Folder));
        OpenBackupsCommand = new RelayCommand(() => Open(ObsConfigFiles.BackupRoot));
        OpenRecordingsCommand = new RelayCommand(() => Open(new RecordingSettings { Folder = RecordFolder }.FolderOrDefault));
        OpenLogsCommand = new RelayCommand(() => { if (_main.LogFile is { } log) Open(log.Folder); }, () => _main.LogFile is not null);
        SaveReportCommand = new AsyncCommand(SaveReportAsync, e => ReportText = "The report could not be saved: " + e.Message, () => _main.LogFile is not null);
        ResetHotkeysCommand = new RelayCommand(() =>
        {
            var defaults = StudioDefaults.CreateReady();
            // The user's own scenes get the free ones of the hotkeys for scenes, in the order of the panel.
            var free = new Queue<string>(StudioDefaults.SceneHotkeys.Except(Hotkeys.Select(h => defaults.FindScene(h.Key)?.Hotkey).OfType<string>()));
            foreach (var h in Hotkeys)
                h.Gesture = ToolKeys.FirstOrDefault(k => k.Key == h.Key) is { } tool ? tool.Get(defaults) ?? ""
                    : defaults.FindScene(h.Key)?.Hotkey ?? (free.TryDequeue(out var hotkey) ? hotkey : "");
        });
    }

    /// <summary>A hotkey that is not a scene's: its row, and where the settings keep it.</summary>
    private sealed record ToolKey(string Key, string Name, Func<StudioConfig, string?> Get, Action<StudioConfig, string> Set, string? Heading = null);

    private static readonly ToolKey[] ToolKeys =
    [
        new("#whiteboard", "Whiteboard", c => c.WhiteboardHotkey, (c, k) => c.WhiteboardHotkey = k),
        new("#break", "Break", c => c.BreakHotkey, (c, k) => c.BreakHotkey = k),
        new("#camera-switch", "Camera in the live scene", c => c.CameraHotkey, (c, k) => c.CameraHotkey = k),
        new("#pen", "Pen", c => c.DrawHotkey, (c, k) => c.DrawHotkey = k, "Tools"),
        new("#clear-ink", "Clear all ink", c => c.ClearInkHotkey, (c, k) => c.ClearInkHotkey = k),
        new("#zoom", "Zoom", c => c.ZoomHotkey, (c, k) => c.ZoomHotkey = k),
        new("#spotlight", "Spotlight", c => c.SpotlightHotkey, (c, k) => c.SpotlightHotkey = k),
        new("#timer", "Timer", c => c.TimerHotkey, (c, k) => c.TimerHotkey = k),
        new("#snapshot", "Snapshot", c => c.SnapshotHotkey, (c, k) => c.SnapshotHotkey = k),
        new("#record", "Record", c => c.RecordHotkey, (c, k) => c.RecordHotkey = k),
        new("#next-part", "Start session, then next part", c => c.NextPartHotkey, (c, k) => c.NextPartHotkey = k, "Session and panel"),
        new("#compact", "Compact bar", c => c.CompactHotkey, (c, k) => c.CompactHotkey = k),
    ];

    // ------------------------------------------------------------------ general

    private PanelTheme _theme;
    public bool IsDark { get => _theme == PanelTheme.Dark; set { if (value) Try(PanelTheme.Dark); } }
    public bool IsLight { get => _theme == PanelTheme.Light; set { if (value) Try(PanelTheme.Light); } }
    public bool IsWindows { get => _theme == PanelTheme.Windows; set { if (value) Try(PanelTheme.Windows); } }

    /// <summary>The colours change at once, so they can be judged; <see cref="Forget"/> brings the old ones back.</summary>
    private void Try(PanelTheme theme)
    {
        _theme = theme;
        PanelThemes.Apply(theme);
        foreach (var name in new[] { nameof(IsDark), nameof(IsLight), nameof(IsWindows) }) OnPropertyChanged(name);
    }

    /// <summary>The window closes: what was tried and not saved is undone.</summary>
    public void Forget() => PanelThemes.Apply(_studio.Config.Panel.Theme);

    // ------------------------------------------------------------------ AI assistants

    private AssistantsViewModel _assistants = null!;
    /// <summary>Only the pictures for the documentation give another one, with AI programs of their own.</summary>
    public AssistantsViewModel Assistants { get => _assistants; internal set => Set(ref _assistants, value); }

    // ------------------------------------------------------------------ what viewers read

    private StudentTexts _language;
    private string _breakTitle, _breakNote, _breakOver;

    public IReadOnlyList<StudentTexts> Languages => StudentTexts.All;
    public StudentTexts Language
    {
        get => _language;
        set
        {
            if (value is null || !Set(ref _language, value)) return;
            // The texts below follow, except those the teacher wrote.
            var draft = new StudioConfig { Tools = new TeachingToolsSettings { BreakTitle = BreakTitle, BreakNote = BreakNote, BreakOver = BreakOver } };
            StudioDefaults.SetStudentLanguage(draft, value);
            (BreakTitle, BreakNote, BreakOver) = (draft.Tools.BreakTitle, draft.Tools.BreakNote, draft.Tools.BreakOver);
        }
    }

    // ------------------------------------------------------------------ about

    private string? _reportText;
    public string VersionText => $"Version {AppInfo.Version}";
    public string Copyright => AppInfo.Copyright;
    public IReadOnlyList<string> News { get; } =
    [
        "A new name and a new logo: ShowBright is now Matsne. Your scenes, settings and recordings stay as they are.",
        "A recording is no longer lost when the computer goes off in the middle: it is saved up to there.",
        "Alerts for new followers, subscribers and donations, from Twitch and YouTube, over your picture.",
        "Move and size everything in a scene with the mouse, and put a logo, a text or the chat over it.",
        "Stream to YouTube in up to 4K with 60 pictures a second, and choose which programs viewers hear.",
        "Connect an AI program such as Claude, and tell it in your own words what you need: “Add these scenes.” Matsne asks you before it lets one in. Settings, AI assistants.",
        "A program on the panel no longer has to be open: give its path, and Matsne opens it when you show it.",
        "An empty panel that you fill yourself: add a program, slides, two windows side by side, a clean browser, the camera, a picture, the whiteboard or a break.",
        "Put the tiles in your own order, give them names and hotkeys, and take off what you don't need.",
        "Go live on Twitch and YouTube from Matsne itself: paste your stream key once, then press Go live.",
        "The first new name: Teaching Studio became ShowBright, for everyone who presents or streams.",
        "Words for every audience: the students' view is now the audience view, and a lesson is a session.",
        "Drag the camera with the mouse to any place, and pull its edges to make it larger or smaller.",
        "Sessions with a plan: parts with their minutes, the picture that belongs to each, and your notes.",
        "Timer, message, link with a QR code, and a picked name, right over the viewers' picture.",
        "Snapshots, chapters for recordings, and a summary page to send to the viewers.",
        "A check before the session: audience view, windows, camera, microphone and free space.",
        "A compact bar that stays in front of your slides, for presenting on one screen.",
        "Search with Ctrl+K: type what you want to do.",
        "The camera corner moves to any corner, in three sizes and three shapes.",
        "Whiteboard with pages and with squared, dotted or lined paper.",
        "A new panel with live pictures of every scene, in dark and light.",
    ];
    /// <summary>What became of the problem report.</summary>
    public string? ReportText { get => _reportText; private set => Set(ref _reportText, value); }

    private async Task SaveReportAsync()
    {
        var path = OutputFiles.New(_studio.Config.Recording.FolderOrDefault, $"Matsne report {DateTime.Now:yyyy-MM-dd HH-mm}", ".zip", _main.Log);
        await Task.Run(() => _main.LogFile!.SaveReport(path, _studio.Store, $"{AppInfo.Name} {AppInfo.Version}"));
        ReportText = $"Saved as {path}";
        _main.ShowInFolder(path);
    }

    // ------------------------------------------------------------------ the other pages

    /// <summary>Matsne builds the viewers' picture itself (otherwise OBS does).</summary>
    public bool UseBuiltInEngine { get; set; }
    public bool UseObsEngine
    {
        get => !UseBuiltInEngine;
        set => UseBuiltInEngine = !value;
    }

    public string Host { get; set; }
    public int Port { get; set; }
    public bool AutoConnect { get; set; }
    public bool PixelPerfectOnSwitch { get; set; }
    /// <summary>Matsne's own windows are in screenshots and screen recordings, for showing the program itself.</summary>
    public bool ShowInScreenshots { get; set; }
    public bool PreviewEnabled { get; set; }
    public int PreviewIntervalMs { get; set; }
    public string BrowserPath { get; set; }
    public string StartUrl { get; set; }
    public bool AppMode { get; set; }
    /// <summary>Texts of the break screen, as viewers read them.</summary>
    public string BreakTitle { get => _breakTitle; set => Set(ref _breakTitle, value); }
    public string BreakNote { get => _breakNote; set => Set(ref _breakNote, value); }
    public string BreakOver { get => _breakOver; set => Set(ref _breakOver, value); }
    /// <summary>Where recordings go; empty for the default folder.</summary>
    public string RecordFolder { get => _recordFolder; set => Set(ref _recordFolder, value); }
    private string _recordFolder = "";
    /// <summary>The folder as it would be used now; one that exists, for the dialog to begin with.</summary>
    public string CurrentFolder => new RecordingSettings { Folder = RecordFolder }.FolderOrDefault is var f && System.IO.Directory.Exists(f)
        ? f : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    public string RecordFolderHint { get; }
    public bool RecordMicrophone { get; set; }
    public IReadOnlyList<PictureSize> PictureSizes => PictureSize.All;
    public PictureSize RecordSize { get; set; }
    public bool SaveChapters { get; set; }
    public ObservableCollection<MicrophoneChoice> Microphones { get; } = [];
    public MicrophoneChoice SelectedMicrophone { get; set; }
    public string? MicrophoneProblem { get; }
    public string ObsServerText { get; }
    public string PasswordStatus { get => _passwordStatus; private set => Set(ref _passwordStatus, value); }
    public ObservableCollection<HotkeyBindingViewModel> Hotkeys { get; } = [];

    public ICommand UseObsPasswordCommand { get; }
    public ICommand OpenConfigFolderCommand { get; }
    public ICommand OpenBackupsCommand { get; }
    public ICommand OpenRecordingsCommand { get; }
    public ICommand ResetHotkeysCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand SaveReportCommand { get; }

    /// <summary>A new password typed in the PasswordBox; null = unchanged.</summary>
    public string? NewPassword { get; set; }

    private void RefreshPasswordStatus()
    {
        var password = _studio.Secrets.ResolvePassword(out var source);
        var stored = !string.IsNullOrEmpty(_studio.Secrets.LoadPassword());
        PasswordStatus = string.IsNullOrEmpty(password)
            ? "There is no password: OBS works without one, or its WebSocket server was never set up."
            : stored
                ? "The password is saved in Matsne, encrypted for your Windows account only. It is never shown."
                : "The password is read from OBS's own settings when connecting. Matsne does not copy or show it.";
    }

    private void UseObsPassword()
    {
        _studio.Secrets.SavePassword(null);
        NewPassword = null;
        RefreshPasswordStatus();
    }

    private static void Open(string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    /// <summary>The page the error of <see cref="SaveAsync"/> is about.</summary>
    public string ErrorPage { get; private set; } = "";

    /// <summary>Validates and writes the settings. Returns an error to show, or null on success.</summary>
    public async Task<string?> SaveAsync()
    {
        ErrorPage = "Engine";
        if (string.IsNullOrWhiteSpace(Host)) return "Enter the host of OBS, normally 127.0.0.1.";
        if (Port is < 1 or > 65535) return "The port must be between 1 and 65535.";
        ErrorPage = "Hotkeys";

        var parsed = new Dictionary<string, HotkeyGesture>();
        foreach (var h in Hotkeys)
        {
            try { parsed[h.Key] = HotkeyGesture.Parse(h.Gesture); }
            catch (FormatException ex) { return ex.Message; }
        }
        var duplicate = parsed.Values.Where(g => !g.IsEmpty).GroupBy(g => g).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            return $"{duplicate.Key} is used twice: for {string.Join(" and ", Hotkeys.Where(h => parsed[h.Key].Equals(duplicate.Key)).Select(h => h.Name))}.";

        var c = _studio.Config;
        var connectionChanged = !string.Equals(c.Connection.Host, Host.Trim(), StringComparison.OrdinalIgnoreCase) ||
                                c.Connection.Port != Port || !string.IsNullOrEmpty(NewPassword);
        var engine = UseBuiltInEngine ? OutputEngine.BuiltIn : OutputEngine.Obs;
        var engineChanged = c.Engine != engine;
        c.Engine = engine;

        if (!string.IsNullOrEmpty(NewPassword)) _studio.Secrets.SavePassword(NewPassword);
        NewPassword = null;

        c.Connection.Host = Host.Trim();
        c.Connection.Port = Port;
        c.Connection.AutoConnect = AutoConnect;
        c.PixelPerfectOnSwitch = PixelPerfectOnSwitch;
        c.HideControlPanelFromCapture = !ShowInScreenshots;
        c.PreviewEnabled = PreviewEnabled;
        c.PreviewIntervalMs = Math.Clamp(PreviewIntervalMs, 250, 10000);
        c.DemoBrowser.BrowserPath = BrowserPath.Trim();
        c.DemoBrowser.StartUrl = StartUrl.Trim();
        c.DemoBrowser.AppMode = AppMode;
        c.Recording.Folder = RecordFolder.Trim();
        c.Recording.RecordMicrophone = RecordMicrophone;
        c.Recording.Height = RecordSize.Height;
        c.Recording.SaveChapters = SaveChapters;
        c.Panel.Theme = _theme;
        c.Tools.StudentLanguage = Language.Code;
        c.Recording.Microphone = SelectedMicrophone.Id;
        c.Recording.MicrophoneName = SelectedMicrophone.Id.Length == 0 ? null : SelectedMicrophone.Name.Replace(" (default now)", "").Replace(" (not connected)", "");
        c.Tools.BreakTitle = BreakTitle.Trim();
        c.Tools.BreakNote = BreakNote.Trim();
        c.Tools.BreakOver = BreakOver.Trim();
        foreach (var h in Hotkeys)
        {
            if (ToolKeys.FirstOrDefault(k => k.Key == h.Key) is { } tool)
            {
                tool.Set(c, parsed[h.Key].ToString());
                continue;
            }
            var scene = c.FindScene(h.Key);
            if (scene is not null) scene.Hotkey = parsed[h.Key].ToString();
        }
        _studio.SaveConfig();
        _main.Log("Settings saved.", LogLevel.Success);
        await _main.ApplySettingsAsync(connectionChanged, engineChanged);
        return null;
    }
}

/// <summary>A microphone in Settings; an empty id is Windows' default microphone.</summary>
public sealed record MicrophoneChoice(string Id, string Name)
{
    public override string ToString() => Name;
}

public sealed class HotkeyBindingViewModel : ObservableObject
{
    private string _gesture;
    private string? _warning;

    public HotkeyBindingViewModel(string key, string name, string gesture)
    {
        Key = key;
        Name = name;
        _gesture = gesture;
        UpdateWarning();
        ClearCommand = new RelayCommand(() => Gesture = "");
    }

    public string Key { get; }
    public string Name { get; }
    /// <summary>The title above this row, when a group begins with it.</summary>
    public string? Heading { get; set; }
    public ICommand ClearCommand { get; }

    public string Gesture
    {
        get => _gesture;
        set { if (Set(ref _gesture, value)) UpdateWarning(); }
    }

    public string? Warning { get => _warning; private set => Set(ref _warning, value); }

    private void UpdateWarning()
    {
        try
        {
            var g = HotkeyGesture.Parse(Gesture);
            Warning = g.CollidesWithAppShortcuts
                ? $"While Matsne runs, {g} no longer reaches any other app: in PowerPoint F5 starts the slide show, in editors the program. Add Ctrl+Alt."
                : null;
        }
        catch (FormatException ex)
        {
            Warning = ex.Message;
        }
    }
}
