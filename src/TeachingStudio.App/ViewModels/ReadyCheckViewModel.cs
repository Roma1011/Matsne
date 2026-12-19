using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.App.ViewModels;

/// <summary>One line of the check before a lesson.</summary>
/// <param name="State">Good, Warning, Error, or Info (nothing to do, only to know).</param>
/// <param name="Fix">What the button says; null when there is nothing to click.</param>
public sealed record ReadyItem(string State, string Title, string Detail, string? Fix = null, ICommand? FixCommand = null)
{
    public string Icon => State switch { "Good" => "\uE73E", "Warning" => "\uE7BA", "Error" => "\uE711", _ => "\uE946" };
    public bool HasFix => Fix is not null;
    public override string ToString() => $"{Title}: {Detail}";
}

/// <summary>
/// The check before a lesson: whether viewers will see and hear what the teacher thinks, and whether the recording has
/// a place to go. It looks again every two seconds, so a line turns green as soon as its problem is gone.
/// </summary>
public sealed class ReadyCheckViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private IReadOnlyList<MicrophoneInfo>? _microphones;
    private string? _microphoneProblem;
    private (string Folder, bool Writable)? _folder;
    private bool _looking;

    public ReadyCheckViewModel(MainViewModel main)
    {
        _main = main;
        _studio = main.Studio;
        _timer.Tick += async (_, _) => await LookAsync();
        _timer.Start();
        _ = LookAsync();
    }

    public ObservableCollection<ReadyItem> Items { get; } = [];

    public string Verdict => Items.Count == 0 ? "Checking…"
        : Items.Count(i => i.State == "Error") is > 0 and var errors ? errors == 1 ? "One thing needs you" : $"{errors} things need you"
        : Items.Count(i => i.State == "Warning") is > 0 and var warnings ? warnings == 1 ? "Ready, with one thing to know" : $"Ready, with {warnings} things to know"
        : "Ready to start";

    public string VerdictState => Items.Any(i => i.State == "Error") ? "Error" : Items.Any(i => i.State == "Warning") ? "Warning" : "Good";

    public void Close() => _timer.Stop();

    private async Task LookAsync()
    {
        if (_looking) return;
        _looking = true;
        try
        {
            // Asking for microphones and trying the folder can take a moment: not on the screen's thread.
            var recording = _studio.Config.Recording;
            (_microphones, _microphoneProblem) = await Task.Run(ListMicrophones);
            if (_folder?.Folder != recording.FolderOrDefault)
            {
                var folder = recording.FolderOrDefault;
                _folder = (folder, await Task.Run(() => OutputFiles.CanWrite(folder)));
            }
            Show(Look().ToList());
        }
        finally
        {
            _looking = false;
        }
    }

    private static (IReadOnlyList<MicrophoneInfo>?, string?) ListMicrophones()
    {
        try { return (Engine.Microphone.List(), null); }
        catch (Exception e) { return (null, e.Message); }
    }

    /// <summary>Only what changed is replaced, so nothing moves under the mouse.</summary>
    private void Show(List<ReadyItem> now)
    {
        for (var i = 0; i < now.Count; i++)
        {
            if (i >= Items.Count) Items.Add(now[i]);
            else if (Items[i].ToString() != now[i].ToString() || Items[i].State != now[i].State) Items[i] = now[i];
        }
        while (Items.Count > now.Count) Items.RemoveAt(Items.Count - 1);
        OnPropertyChanged(nameof(Verdict));
        OnPropertyChanged(nameof(VerdictState));
    }

    internal IEnumerable<ReadyItem> Look()
    {
        yield return _studio.UsesObs ? Obs() : StudentsView();
        yield return LiveScene();
        yield return Call();
        if (Camera() is { } camera) yield return camera;
        yield return Microphone();
        yield return RecordingFolder();
        if (Power() is { } power) yield return power;
        if (Screenshots() is { } screenshots) yield return screenshots;
        yield return Hotkeys();
    }

    /// <summary>Switched on for a video of ShowBright itself, and easily forgotten afterwards.</summary>
    private ReadyItem? Screenshots() => _studio.Config.HideControlPanelFromCapture ? null
        : new("Warning", "Whole screen", "If you share your whole screen, others also see the panel, your notes and the list of names.", "Hide them", new RelayCommand(() =>
        {
            _studio.Config.HideControlPanelFromCapture = true;
            _studio.SaveConfig();
            CaptureGuard.Hide(true);
            _ = LookAsync();
        }));

    private ReadyItem Obs() => !_studio.IsConnected
        ? new ReadyItem("Error", "OBS", "ShowBright is not connected to OBS.", "Setup guide", _main.OpenSetupGuideCommand)
        : _studio.FindProjectorWindows().Count == 0
            ? new ReadyItem("Error", "Audience output", "The OBS output window is not open, so there is nothing to share in Meet.", "Open it", _main.OpenProjectorCommand)
            : new ReadyItem("Good", "Audience output", "The OBS output window is open.");

    private ReadyItem StudentsView()
    {
        if (!_main.IsStudentViewOpen)
            return new ReadyItem("Error", "Audience view", "It is closed, so there is nothing to share in Meet.", "Open it", _main.OpenProjectorCommand);
        var (w, h) = _main.StudentViewSize;
        var canvas = _studio.Config.Canvas;
        return w == canvas.Width && h == canvas.Height
            ? new ReadyItem("Good", "Audience view", $"Open at {w}×{h}, so viewers get every pixel.")
            : new ReadyItem("Warning", "Audience view", $"Open at {w}×{h} instead of {canvas.Width}×{canvas.Height}: small text is less sharp.", "Bring it back to size", _main.OpenProjectorCommand);
    }

    private ReadyItem LiveScene()
    {
        if (_main.Tools.CoverName is { } cover) return new ReadyItem("Info", "On air", $"Viewers see the {cover.ToLowerInvariant()} instead of a scene.");
        if (_main.IsNothingLive)
            return _main.HasNoTiles
                ? new ReadyItem("Warning", "On air", "The panel is empty, so viewers see an empty picture.", "Add a scene", _main.AddSceneCommand)
                : new ReadyItem("Warning", "On air", "Nothing is live yet: viewers see an empty picture. Click a scene on the panel.");
        return _main.LiveProblem is { } problem
            ? new ReadyItem("Warning", "On air", $"{_main.LiveName}. {problem}")
            : new ReadyItem("Good", "On air", $"{_main.LiveName}, with everything it shows.");
    }

    private ReadyItem Call()
    {
        var call = _studio.Windows.GetWindows().FirstOrDefault(VideoCallWindows.IsCall);
        return call is null
            ? new ReadyItem("Info", "Video call", "No call window is open yet. In Meet choose Present now, then A window, then the audience view.")
            : new ReadyItem("Good", "Video call", $"“{FreeShareViewModel.Shorten(call.Title)}” is open. It never appears in the viewers' picture.");
    }

    private ReadyItem? Camera()
    {
        if (_studio.MainCamera is not { Enabled: true } camera) return null;
        var on = _studio.LiveScene is { } live && live.Items.Any(i => i.SourceId == camera.Id && live.IsItemVisible(i));
        var status = _studio.LastStatuses.FirstOrDefault(s => s.SourceId == camera.Id);
        if (status is { State: SourceState.Error or SourceState.Unassigned or SourceState.Missing })
            return new ReadyItem("Warning", "Camera", status.Detail, "Choose camera", _main.OpenSetupGuideCommand);
        if (on && status is { State: SourceState.Warning }) return new ReadyItem("Warning", "Camera", status.Detail, "Choose camera", _main.OpenSetupGuideCommand);
        return new ReadyItem(on ? "Good" : "Info", "Camera", on ? "Viewers see you in this scene." : (_main.IsNothingLive ? "Off." : "Off in this scene.") + " The camera light is on only while viewers see you.");
    }

    private ReadyItem Microphone()
    {
        var settings = _studio.Config.Recording;
        if (!settings.RecordMicrophone) return new ReadyItem("Info", "Microphone", "Recordings are made without sound, as set in Settings.", "Change", _main.SettingsPageCommand("Recording"));
        if (_microphones is null) return new ReadyItem("Warning", "Microphone", "The microphones could not be listed. " + _microphoneProblem);
        if (settings.Microphone.Length > 0)
            return _microphones.FirstOrDefault(m => m.Id == settings.Microphone) is { } chosen
                ? new ReadyItem("Good", "Microphone", $"Recordings use {chosen.Name}.")
                : new ReadyItem("Warning", "Microphone", $"{settings.MicrophoneName ?? "The chosen microphone"} is not connected. Recordings would have no sound.", "Choose another", _main.SettingsPageCommand("Recording"));
        return _microphones.FirstOrDefault(m => m.IsDefault) is { } standard
            ? new ReadyItem("Good", "Microphone", $"Recordings use {standard.Name}, Windows' default.")
            : new ReadyItem("Warning", "Microphone", "Windows has no microphone. Recordings would have no sound.");
    }

    private ReadyItem RecordingFolder()
    {
        var folder = _folder?.Folder ?? _studio.Config.Recording.FolderOrDefault;
        var change = _main.SettingsPageCommand("Recording");
        if (_folder is { Writable: false })
            return new ReadyItem("Warning", "Recordings", $"Windows does not let ShowBright write to {folder}. Recordings go to {RecordingSettings.FallbackFolder} instead.", "Change folder", change);
        try
        {
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace / 1073741824.0;
            // About 3 GB an hour at the most.
            return free < 6
                ? new ReadyItem("Warning", "Recordings", $"Only {free:0.#} GB are free for {folder}. Two hours need up to 6 GB.", "Change folder", change)
                : new ReadyItem("Good", "Recordings", $"{free:0} GB free in {folder}.");
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return new ReadyItem("Info", "Recordings", $"They go to {folder}. How much space is free there is not known.");
        }
    }

    /// <summary>Null on a computer without a battery.</summary>
    private static ReadyItem? Power()
    {
        if (!GetSystemPowerStatus(out var power) || power.BatteryFlag is 128 or 255) return null;
        var percent = power.BatteryLifePercent == 255 ? "" : $" ({power.BatteryLifePercent}%)";
        return power.ACLineStatus == 1
            ? new ReadyItem("Good", "Power", $"Plugged in{percent}. The screen stays on while the audience view is open.")
            : new ReadyItem("Warning", "Power", $"Running on battery{percent}. Plug the charger in: a slowed-down computer drops pictures.");
    }

    private ReadyItem Hotkeys() => _main.HotkeyProblems.Count == 0
        ? new ReadyItem("Good", "Hotkeys", "All of them work, also during a slide show.")
        : new ReadyItem("Warning", "Hotkeys", string.Join(" ", _main.HotkeyProblems), "Change", _main.SettingsPageCommand("Hotkeys"));

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
