using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>Engine, connection, password, hotkeys, quality and demo browser settings.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private string _passwordStatus = "";

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        _studio = main.Studio;
        var c = _studio.Config;

        UseBuiltInEngine = c.Engine == OutputEngine.BuiltIn;
        Host = c.Connection.Host;
        Port = c.Connection.Port;
        AutoConnect = c.Connection.AutoConnect;
        PixelPerfectOnSwitch = c.PixelPerfectOnSwitch;
        HideFromCapture = c.HideControlPanelFromCapture;
        PreviewEnabled = c.PreviewEnabled;
        PreviewIntervalMs = c.PreviewIntervalMs;
        BrowserPath = c.DemoBrowser.BrowserPath;
        StartUrl = c.DemoBrowser.StartUrl;
        AppMode = c.DemoBrowser.AppMode;
        foreach (var scene in c.Scenes)
            Hotkeys.Add(scene.Key == StudioDefaults.ShareScene
                ? new HotkeyBindingViewModel(scene.Key, "FREE SHARE (choose a window)", scene.Hotkey)
                : new HotkeyBindingViewModel(scene));
        Hotkeys.Add(new HotkeyBindingViewModel(CameraHotkeyKey, "Camera on/off (live scene)", c.CameraHotkey ?? ""));
        Hotkeys.Add(new HotkeyBindingViewModel(DrawHotkeyKey, "Pen on/off", c.DrawHotkey ?? ""));
        Hotkeys.Add(new HotkeyBindingViewModel(ClearInkHotkeyKey, "Clear all ink", c.ClearInkHotkey ?? ""));
        Hotkeys.Add(new HotkeyBindingViewModel(ZoomHotkeyKey, "Zoom on/off", c.ZoomHotkey ?? ""));
        Hotkeys.Add(new HotkeyBindingViewModel(SpotlightHotkeyKey, "Spotlight on/off", c.SpotlightHotkey ?? ""));
        Hotkeys.Add(new HotkeyBindingViewModel(WhiteboardHotkeyKey, "Whiteboard on/off", c.WhiteboardHotkey ?? ""));
        Hotkeys.Add(new HotkeyBindingViewModel(BreakHotkeyKey, "Break on/off", c.BreakHotkey ?? ""));
        BreakTitle = c.Tools.BreakTitle;
        BreakNote = c.Tools.BreakNote;
        BreakOver = c.Tools.BreakOver;

        var ws = ObsConfigFiles.ReadWebSocketConfig();
        ObsServerText = ws is null
            ? "OBS WebSocket settings were not found for this Windows user."
            : $"OBS WebSocket server: {(ws.ServerEnabled ? "enabled" : "DISABLED")} · port {ws.Port} · authentication {(ws.AuthRequired ? "on" : "OFF")}";
        if (ws is { AuthRequired: false })
            ObsServerText += " — turn authentication on in OBS (Tools → WebSocket Server Settings).";
        RefreshPasswordStatus();

        UseObsPasswordCommand = new RelayCommand(UseObsPassword);
        OpenConfigFolderCommand = new RelayCommand(() => Open(_studio.Store.Folder));
        OpenBackupsCommand = new RelayCommand(() => Open(ObsConfigFiles.BackupRoot));
        ResetHotkeysCommand = new RelayCommand(() =>
        {
            var defaults = StudioDefaults.Create().Scenes;
            foreach (var h in Hotkeys)
                h.Gesture = h.Key switch
                {
                    CameraHotkeyKey => StudioDefaults.CameraHotkey,
                    DrawHotkeyKey => StudioDefaults.DrawHotkey,
                    ClearInkHotkeyKey => StudioDefaults.ClearInkHotkey,
                    ZoomHotkeyKey => StudioDefaults.ZoomHotkey,
                    SpotlightHotkeyKey => StudioDefaults.SpotlightHotkey,
                    WhiteboardHotkeyKey => StudioDefaults.WhiteboardHotkey,
                    BreakHotkeyKey => StudioDefaults.BreakHotkey,
                    _ => defaults.FirstOrDefault(d => d.Key == h.Key)?.Hotkey ?? "",
                };
        });
    }

    /// <summary>Row keys of the hotkeys that are not scene keys.</summary>
    private const string CameraHotkeyKey = "#camera-switch";
    private const string DrawHotkeyKey = "#pen";
    private const string ClearInkHotkeyKey = "#clear-ink";
    private const string ZoomHotkeyKey = "#zoom";
    private const string SpotlightHotkeyKey = "#spotlight";
    private const string WhiteboardHotkeyKey = "#whiteboard";
    private const string BreakHotkeyKey = "#break";

    /// <summary>Teaching Studio builds the students' picture itself (otherwise OBS does).</summary>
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
    public bool HideFromCapture { get; set; }
    public bool PreviewEnabled { get; set; }
    public int PreviewIntervalMs { get; set; }
    public string BrowserPath { get; set; }
    public string StartUrl { get; set; }
    public bool AppMode { get; set; }
    /// <summary>Texts of the break screen, as students read them.</summary>
    public string BreakTitle { get; set; }
    public string BreakNote { get; set; }
    public string BreakOver { get; set; }
    public string ObsServerText { get; }
    public string PasswordStatus { get => _passwordStatus; private set => Set(ref _passwordStatus, value); }
    public ObservableCollection<HotkeyBindingViewModel> Hotkeys { get; } = [];

    public ICommand UseObsPasswordCommand { get; }
    public ICommand OpenConfigFolderCommand { get; }
    public ICommand OpenBackupsCommand { get; }
    public ICommand ResetHotkeysCommand { get; }

    /// <summary>A new password typed in the PasswordBox; null = unchanged.</summary>
    public string? NewPassword { get; set; }

    private void RefreshPasswordStatus()
    {
        var password = _studio.Secrets.ResolvePassword(out var source);
        var stored = !string.IsNullOrEmpty(_studio.Secrets.LoadPassword());
        PasswordStatus = string.IsNullOrEmpty(password)
            ? "No password available — OBS authentication is off or the WebSocket server has never been configured."
            : stored
                ? "Password: saved in Teaching Studio, encrypted with Windows DPAPI for your account only. It is never shown."
                : "Password: read from OBS's own WebSocket settings when connecting. Teaching Studio does not copy or show it.";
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

    /// <summary>Validates and writes the settings. Returns an error to show, or null on success.</summary>
    public async Task<string?> SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(Host)) return "Host is required (normally 127.0.0.1).";
        if (Port is < 1 or > 65535) return "Port must be between 1 and 65535.";

        var parsed = new Dictionary<string, HotkeyGesture>();
        foreach (var h in Hotkeys)
        {
            try { parsed[h.Key] = HotkeyGesture.Parse(h.Gesture); }
            catch (FormatException ex) { return ex.Message; }
        }
        var duplicate = parsed.Values.Where(g => !g.IsEmpty).GroupBy(g => g).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) return $"{duplicate.Key} is assigned more than once.";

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
        c.HideControlPanelFromCapture = HideFromCapture;
        c.PreviewEnabled = PreviewEnabled;
        c.PreviewIntervalMs = Math.Clamp(PreviewIntervalMs, 250, 10000);
        c.DemoBrowser.BrowserPath = BrowserPath.Trim();
        c.DemoBrowser.StartUrl = StartUrl.Trim();
        c.DemoBrowser.AppMode = AppMode;
        c.Tools.BreakTitle = BreakTitle.Trim();
        c.Tools.BreakNote = BreakNote.Trim();
        c.Tools.BreakOver = BreakOver.Trim();
        foreach (var h in Hotkeys)
        {
            switch (h.Key)
            {
                case CameraHotkeyKey: c.CameraHotkey = parsed[h.Key].ToString(); continue;
                case DrawHotkeyKey: c.DrawHotkey = parsed[h.Key].ToString(); continue;
                case ClearInkHotkeyKey: c.ClearInkHotkey = parsed[h.Key].ToString(); continue;
                case ZoomHotkeyKey: c.ZoomHotkey = parsed[h.Key].ToString(); continue;
                case SpotlightHotkeyKey: c.SpotlightHotkey = parsed[h.Key].ToString(); continue;
                case WhiteboardHotkeyKey: c.WhiteboardHotkey = parsed[h.Key].ToString(); continue;
                case BreakHotkeyKey: c.BreakHotkey = parsed[h.Key].ToString(); continue;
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

public sealed class HotkeyBindingViewModel : ObservableObject
{
    private string _gesture;
    private string? _warning;

    public HotkeyBindingViewModel(SceneDefinition scene) : this(scene.Key, scene.ObsName, scene.Hotkey)
    {
    }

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
                ? $"{g} is taken away from every app while Teaching Studio runs (PowerPoint F5 = start slide show, editors F5 = debug). Add Ctrl+Alt to keep them working."
                : null;
        }
        catch (FormatException ex)
        {
            Warning = ex.Message;
        }
    }
}
