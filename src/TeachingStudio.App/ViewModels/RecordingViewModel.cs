using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Studio;
using TeachingStudio.Engine;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The Record button: records the students' view, exactly what students see, to an MP4 file with the microphone.
/// Never the desktop: the recording is made from the students' view window alone, which holds nothing else.
/// </summary>
public sealed class RecordingViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly Func<Task<IntPtr>> _studentView;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private LectureRecorder? _recorder;
    private bool _busy;
    private bool _toldAudio;
    private string? _lastFile;

    /// <param name="main">The control panel.</param>
    /// <param name="studentView">Opens the students' view if needed and returns its window.</param>
    public RecordingViewModel(MainViewModel main, Func<Task<IntPtr>> studentView)
    {
        _main = main;
        _studio = main.Studio;
        _studentView = studentView;
        ToggleCommand = new AsyncCommand(ToggleAsync, _main.OnError, () => !_busy && (IsRecording || (_main.IsStudioReady && !_studio.UsesObs)));
        OpenFolderCommand = new RelayCommand(OpenFolder);
        _timer.Tick += (_, _) => Tick();
    }

    public ICommand ToggleCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public bool IsRecording => _recorder is { IsRecording: true };

    /// <summary>On the button: "Record", or the time recorded so far.</summary>
    public string ButtonText => _recorder is { } r ? $"{r.Elapsed:hh\\:mm\\:ss}" : "Record";

    /// <summary>The microphone is heard: 0 to 1, for the small level bar.</summary>
    public double Level => _recorder?.AudioLevel ?? 0;

    /// <summary>Recording goes on, but without sound.</summary>
    public bool HasSoundProblem => _recorder is { } r && (r.AudioError is not null || (_studio.Config.Recording.RecordMicrophone && r.MicrophoneName is null));

    public string ToolTip
    {
        get
        {
            var key = string.IsNullOrEmpty(Hotkey) ? "" : $" ({Hotkey})";
            if (_recorder is { } r)
                return $"Recording to {r.Path}" +
                       (r.MicrophoneName is { } mic ? $"\nSound: {mic}" : "\nNo sound" + (r.AudioError is { } e ? $": {e}" : "")) +
                       $"\nClick to stop and save{key}.";
            if (_studio.UsesObs) return "With OBS, record in OBS itself (Start Recording). The Record button records the built-in engine's students' view.";
            return $"Record exactly what students see, with your microphone, to an MP4 file in {_studio.Config.Recording.FolderOrDefault}. " +
                   $"Opens the students' view if it is closed{key}. Never your desktop or other windows.";
        }
    }

    /// <summary>The hotkey as registered, for the tooltip.</summary>
    public string Hotkey { get; set; } = "";

    /// <summary>Starts or stops (from the button and the hotkey).</summary>
    public Task ToggleAsync() => IsRecording ? StopAsync() : StartAsync();

    public async Task StartAsync()
    {
        if (_recorder is not null || _busy) return;
        if (_studio.UsesObs) throw new InvalidOperationException("With OBS, record in OBS itself (Start Recording).");
        _busy = true;
        Changed();
        try
        {
            var window = await _studentView();
            var settings = _studio.Config.Recording;
            var path = WritablePath(settings.FolderOrDefault, $"Lecture {DateTime.Now:yyyy-MM-dd HH-mm}");
            var recorder = new LectureRecorder(window, path, (int)_studio.Config.Canvas.Width, (int)_studio.Config.Canvas.Height,
                settings.RecordMicrophone ? settings.Microphone : null);
            await recorder.StartAsync();
            if (!recorder.IsRecording)
            {
                recorder.Dispose();
                throw new InvalidOperationException("Recording could not start: " + (recorder.Error ?? "unknown reason."));
            }
            _recorder = recorder;
            _toldAudio = false;
            _main.Log($"Recording: {Path.GetFileName(path)} · " + (recorder.MicrophoneName is { } mic ? $"sound: {mic}" : "no sound"),
                LogLevel.Success);
            TellAudioProblem();
            _timer.Start();
        }
        finally
        {
            _busy = false;
            Changed();
        }
    }

    public async Task StopAsync()
    {
        if (_recorder is not { } recorder || _busy) return;
        _busy = true;
        Changed();
        try
        {
            await recorder.StopAsync();
            Finish(recorder);
        }
        finally
        {
            _busy = false;
            Changed();
        }
    }

    private void Tick()
    {
        if (_recorder is { } recorder && recorder.Finished.IsCompleted)
        {
            // It stopped on its own (the students' view was closed, or the disk is full).
            Finish(recorder);
            return;
        }
        TellAudioProblem();
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(Level));
    }

    private void Finish(LectureRecorder recorder)
    {
        _timer.Stop();
        _recorder = null;
        recorder.Dispose();
        var size = File.Exists(recorder.Path) ? new FileInfo(recorder.Path).Length : 0;
        if (recorder.Error is { } error) _main.Log(error, LogLevel.Warning);
        if (size > 0)
        {
            _lastFile = recorder.Path;
            _main.Log($"Recording saved: {recorder.Path} ({recorder.Elapsed:hh\\:mm\\:ss}, {size / 1048576.0:0} MB)" +
                      (recorder.FramesDropped > recorder.FramesWritten / 50 ? $" · {recorder.FramesDropped} frames skipped because the computer was busy" : ""),
                LogLevel.Success);
        }
        Changed();
    }

    /// <summary>Says once that the recording has no sound, and why.</summary>
    private void TellAudioProblem()
    {
        if (_toldAudio || _recorder is not { } r || !_studio.Config.Recording.RecordMicrophone || r.AudioError is not { } error) return;
        _toldAudio = true;
        _main.Log("Recording without sound: " + error, LogLevel.Warning);
        Changed();
    }

    private void Changed()
    {
        foreach (var name in new[] { nameof(IsRecording), nameof(ButtonText), nameof(Level), nameof(HasSoundProblem), nameof(ToolTip) })
            OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }

    internal void RefreshToolTip() => OnPropertyChanged(nameof(ToolTip));

    private void OpenFolder()
    {
        var folder = _studio.Config.Recording.FolderOrDefault;
        Directory.CreateDirectory(folder);
        // The last recording is selected; otherwise the folder opens.
        var arguments = _lastFile is not null && File.Exists(_lastFile) ? $"/select,\"{_lastFile}\"" : $"\"{folder}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true });
    }

    /// <summary>
    /// A new file in <paramref name="folder"/>, which is created when it is missing. When Windows does not let Teaching
    /// Studio write there, the recording goes to <see cref="RecordingSettings.FallbackFolder"/> and the log says why.
    /// </summary>
    private string WritablePath(string folder, string name)
    {
        if (TryWritable(folder, name, out var path, out var problem)) return path;
        var fallback = RecordingSettings.FallbackFolder;
        var why = IsBlockedByWindows(problem)
            ? $"Windows Security does not let Teaching Studio write to {folder} (Controlled folder access protects Videos, Documents, Pictures and the Desktop). " +
              "To record there: Windows Security → Virus & threat protection → Ransomware protection → Allow an app through Controlled folder access → add TeachingStudio.exe."
            : $"{folder} can't be used: {problem!.Message}";
        if (!string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), Path.GetFullPath(fallback).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) &&
            TryWritable(fallback, name, out path, out _))
        {
            _main.Log($"{why} This recording is saved in {fallback}.", LogLevel.Warning);
            return path;
        }
        throw new InvalidOperationException(why + " Choose another folder in Settings → Recording.");
    }

    /// <summary>Creates the folder if needed and checks that a file can be made there (an empty one, removed again).</summary>
    private static bool TryWritable(string folder, string name, out string path, out Exception? problem)
    {
        path = "";
        problem = null;
        try
        {
            Directory.CreateDirectory(folder);
            path = UniquePath(folder, name);
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            problem = e;
            return false;
        }
    }

    /// <summary>Controlled folder access says "not found" or "access denied" to the apps it blocks.</summary>
    private static bool IsBlockedByWindows(Exception? e) =>
        e is UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException ||
        e?.HResult is unchecked((int)0x80070002) or unchecked((int)0x80070003) or unchecked((int)0x80070005);

    /// <summary>A new file name: an existing recording is never overwritten.</summary>
    private static string UniquePath(string folder, string name)
    {
        var path = Path.Combine(folder, name + ".mp4");
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name} ({i}).mp4");
        return path;
    }
}
