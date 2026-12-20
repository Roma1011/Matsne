using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Engine;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The Record button: records the audience view, exactly what viewers see, to an MP4 file with the microphone.
/// Never the desktop: the recording is made from the audience view window alone, which holds nothing else.
/// </summary>
public sealed class RecordingViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly Func<int, Task<PictureSource>> _picture;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private LectureRecorder? _recorder;
    private bool _busy;
    private bool _toldAudio;
    private string? _lastFile;
    private DateTime _startedAt;

    /// <summary>Recording started or ended.</summary>
    public event Action? StateChanged;

    /// <param name="main">The control panel.</param>
    /// <param name="picture">Returns the window that shows the picture for a video of this height: the audience view, opened if needed, or a larger one.</param>
    public RecordingViewModel(MainViewModel main, Func<int, Task<PictureSource>> picture)
    {
        _main = main;
        _studio = main.Studio;
        _picture = picture;
        ToggleCommand = new AsyncCommand(ToggleAsync, _main.OnError, () => !_busy && (IsRecording || (_main.IsStudioReady && !_studio.UsesObs)));
        OpenFolderCommand = new RelayCommand(OpenFolder);
        _timer.Tick += (_, _) => Tick();
    }

    public ICommand ToggleCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public bool IsRecording => _recorder is { IsRecording: true };

    /// <summary>Height of the picture that is recorded; 0 while nothing is.</summary>
    internal int PictureHeight { get; private set; }

    /// <summary>On the button: "Record", or the time recorded so far.</summary>
    public string ButtonText => _recorder is { } r ? $"{r.Elapsed:hh\\:mm\\:ss}" : "Record";

    /// <summary>What the button does now, for screen readers and the compact bar.</summary>
    public string ActionText => IsRecording ? "Stop recording" : "Start recording";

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
            if (_studio.UsesObs) return "With OBS, record in OBS itself (Start Recording). The Record button records the built-in engine's audience view.";
            return $"Record exactly what viewers see, with your microphone, to an MP4 file in {_studio.Config.Recording.FolderOrDefault}. " +
                   (_studio.Config.Recording.Height > _studio.Config.Canvas.Height ? $"Click to start{key}." : $"Opens the audience view if it is closed{key}.") + " Never your desktop or other windows.";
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
            var settings = _studio.Config.Recording;
            var (width, height) = PictureSize.Of(_studio.Config.Canvas, settings.Height);
            PictureHeight = height;
            var window = await _picture(height);
            var path = OutputFiles.New(settings.FolderOrDefault, FileName(DateTime.Now), ".mp4", _main.Log);
            var recorder = new LectureRecorder(window, path, width, height,
                settings.RecordMicrophone ? settings.Microphone : null);
            await recorder.StartAsync();
            if (!recorder.IsRecording)
            {
                recorder.Dispose();
                throw new InvalidOperationException("Recording could not start: " + (recorder.Error ?? "unknown reason."));
            }
            _recorder = recorder;
            KeepUnfinished(path);
            _startedAt = DateTime.Now - recorder.Elapsed;
            _toldAudio = false;
            _main.Log($"Recording to {Path.GetFileName(path)}, " + (recorder.MicrophoneName is { } mic ? $"with sound from {mic}." : "without sound."),
                LogLevel.Success);
            if (recorder.Height < height) _main.Log($"This computer's graphics card can't record a picture this large, so it is {recorder.Width}×{recorder.Height}.", LogLevel.Warning);
            TellAudioProblem();
            _timer.Start();
        }
        finally
        {
            if (_recorder is null) PictureHeight = 0;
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

    /// <summary>Windows shuts down or the user signs out: there is no time to wait politely, but enough to close the file.</summary>
    public void FinishNow()
    {
        if (_recorder is not { } recorder) return;
        if (recorder.StopAsync().Wait(TimeSpan.FromSeconds(4))) Finish(recorder);
    }

    /// <summary>Remembers which file is being written, for <see cref="RescueAsync"/>.</summary>
    private void KeepUnfinished(string? path)
    {
        _studio.Config.Recording.Unfinished = path;
        try { _studio.SaveConfig(); } catch (IOException) { /* then it stays as it is: it can be played anyway */ }
    }

    /// <summary>The last recording broke off because the program or the computer stopped: it is finished now, up to there.</summary>
    public async Task RescueAsync()
    {
        if (_studio.Config.Recording.Unfinished is not { } path) return;
        KeepUnfinished(null);
        if (!File.Exists(path)) return;
        try
        {
            if (await Task.Run(() => RecordingFile.Complete(path)) is not { } length) return;
            if (length == TimeSpan.Zero)
            {
                _main.Log($"Matsne or the computer stopped right after a recording began. Nothing of it was saved in {Path.GetFileName(path)}.", LogLevel.Warning);
                return;
            }
            _lastFile = path;
            _main.Log($"Matsne or the computer stopped while recording. What was recorded until then is saved: {path} ({length:hh\\:mm\\:ss}).", LogLevel.Warning);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _main.Log($"Matsne or the computer stopped while recording to {path}. The file could not be finished: {e.Message}", LogLevel.Warning);
        }
    }

    private void Tick()
    {
        if (_recorder is { } recorder && recorder.Finished.IsCompleted)
        {
            // It stopped on its own (the audience view was closed, or the disk is full).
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
        PictureHeight = 0;
        recorder.Dispose();
        KeepUnfinished(null);
        var size = File.Exists(recorder.Path) ? new FileInfo(recorder.Path).Length : 0;
        if (recorder.Error is { } error) _main.Log(error, LogLevel.Warning);
        if (size > 0)
        {
            _lastFile = recorder.Path;
            _main.Log($"Recording saved: {recorder.Path} ({recorder.Elapsed:hh\\:mm\\:ss}, {Math.Max(1, size / 1048576.0):0} MB)." +
                      (recorder.FramesDropped > recorder.FramesWritten / 50 ? $" {recorder.FramesDropped} frames were skipped because the computer was busy." : ""),
                LogLevel.Success);
            if (recorder.FormNote is { } note) _main.Log(note, LogLevel.Warning);
            SaveChapters(recorder.Path, recorder.Elapsed);
        }
        else if (recorder.Error is null)
        {
            _main.Log($"The recording is gone: {recorder.Path} was moved or deleted while it was being written.", LogLevel.Error);
        }
        Changed();
    }

    /// <summary>"SQL joins 2026-12-23 18-05" while a lesson with a plan is taught, else "Lecture 2026-12-23 18-05".</summary>
    private string FileName(DateTime now) =>
        $"{(_main.Lesson is { IsRunning: true, Run.Plan.Name: { Length: > 0 } name } ? name : "Session")} {now:yyyy-MM-dd HH-mm}";

    /// <summary>
    /// Writes the chapters beside the recording: paste them into the description of the video and YouTube shows them in
    /// its timeline.
    /// </summary>
    private void SaveChapters(string recording, TimeSpan length)
    {
        if (!_studio.Config.Recording.SaveChapters) return;
        var chapters = RecordingChapters.Of(_main.Journal.Entries, _startedAt, _startedAt + length);
        if (chapters.Count < 2) return; // one chapter is no help
        var path = Path.ChangeExtension(recording, ".chapters.txt");
        try
        {
            File.WriteAllText(path, RecordingChapters.ToText(chapters));
            _main.Log($"{chapters.Count} chapters saved beside it, in {Path.GetFileName(path)}.", LogLevel.Success);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _main.Log("The chapters could not be saved: " + e.Message, LogLevel.Warning);
        }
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
        foreach (var name in new[] { nameof(IsRecording), nameof(ActionText), nameof(ButtonText), nameof(Level), nameof(HasSoundProblem), nameof(ToolTip) })
            OnPropertyChanged(name);
        StateChanged?.Invoke();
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
}
