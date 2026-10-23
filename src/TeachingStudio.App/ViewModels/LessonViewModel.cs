using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The Lesson tab: a lesson prepared beforehand, taught part by part. It shows how much time is left in the part and
/// when the lesson will end, and puts on air what was planned for each part. Viewers see nothing of the plan itself.
/// </summary>
public sealed class LessonViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly LessonJournal _journal;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private LessonPlan? _selected;
    private LessonRun? _run;
    private bool _toldOver;
    private string _markText = "";

    public LessonViewModel(MainViewModel main, LessonJournal journal)
    {
        _main = main;
        _studio = main.Studio;
        _journal = journal;
        StartCommand = new AsyncCommand(StartAsync, main.OnError, () => !IsRunning);
        NextCommand = new AsyncCommand(() => GoToAsync(_run!.Current + 1), main.OnError, () => IsRunning && _run!.NextPart is not null);
        PreviousCommand = new AsyncCommand(() => GoToAsync(_run!.Current - 1), main.OnError, () => IsRunning && _run!.Current > 0);
        EndCommand = new RelayCommand(End, () => IsRunning);
        MarkCommand = new RelayCommand(AddMark, () => IsRunning || main.Recording.IsRecording);
        SummaryCommand = new AsyncCommand(SaveSummaryAsync, main.OnError, () => _run is not null);
        EditCommand = new RelayCommand(() => EditRequested?.Invoke());
        _timer.Tick += (_, _) => Tick();
        Reload();
    }

    public ICommand StartCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand PreviousCommand { get; }
    public ICommand EndCommand { get; }
    /// <summary>Notes the moment: it becomes a chapter of the recording.</summary>
    public ICommand MarkCommand { get; }
    public ICommand SummaryCommand { get; }
    public ICommand EditCommand { get; }

    /// <summary>The window in which lessons are prepared should open.</summary>
    public event Action? EditRequested;

    // ------------------------------------------------------------------ choosing

    public ObservableCollection<LessonPlan> Lessons { get; } = [];
    public bool HasLessons => Lessons.Count > 0;
    public ObservableCollection<LessonPartRow> Parts { get; } = [];
    public bool HasParts => Parts.Count > 0;

    public LessonPlan? Selected
    {
        get => _selected;
        set
        {
            // A list that is filled again lets go of its choice for a moment.
            if (value is null && Lessons.Count > 0) return;
            if (!Set(ref _selected, value)) return;
            if (_studio.Config.CurrentLesson != value?.Id)
            {
                _studio.Config.CurrentLesson = value?.Id;
                Save();
            }
            if (!IsRunning) _run = null;
            ShowParts();
        }
    }

    /// <summary>Reads the lessons again after they were edited. A lesson being taught keeps the plan it began with.</summary>
    public void Reload()
    {
        Lessons.Clear();
        foreach (var plan in _studio.Config.Lessons) Lessons.Add(plan);
        _selected = Lessons.FirstOrDefault(l => l.Id == _studio.Config.CurrentLesson) ?? Lessons.FirstOrDefault();
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasLessons));
        ShowParts();
    }

    private void ShowParts()
    {
        Parts.Clear();
        var plan = _run?.Plan ?? (IsRunning ? null : _selected);
        for (var i = 0; i < (plan?.Parts.Count ?? 0); i++)
        {
            var at = i;
            Parts.Add(new LessonPartRow(plan!.Parts[i], NameOfShow(plan.Parts[i].Show), new AsyncCommand(() => GoToAsync(at), _main.OnError)));
        }
        Changed();
    }

    /// <summary>What goes on air with a part, as the plan says it.</summary>
    public string NameOfShow(string? show) => show switch
    {
        null or "" => "",
        LessonPlan.Whiteboard => "Whiteboard",
        LessonPlan.Break => "Break",
        _ => _studio.Config.FindScene(show)?.DisplayName ?? "",
    };

    // ------------------------------------------------------------------ teaching

    public bool IsRunning => _run is { IsRunning: true };
    public bool HasRun => _run is not null;
    public bool HasPlan => _run?.Plan is not null;
    public LessonRun? Run => _run;

    public async Task StartAsync()
    {
        if (IsRunning) return;
        // A copy: editing the plan meanwhile does not change the lesson being taught.
        var plan = _selected is { Parts.Count: > 0 } p ? new LessonPlan { Id = p.Id, Name = p.Name, Parts = [.. p.Parts.Select(Copy)] } : null;
        _run = new LessonRun(plan, DateTime.Now);
        _toldOver = false;
        _timer.Start();
        ShowParts();
        _main.Log(plan is null ? "Session started, without a plan." : $"Session started: {plan.Name}, {plan.TotalMinutes()} minutes planned.", LogLevel.Success);
        if (_run.CurrentPart is { } first)
        {
            _journal.Add(JournalKind.Part, first.Title, DateTime.Now);
            await ShowAsync(first, before: null);
        }
        CommandManager.InvalidateRequerySuggested();
    }

    public async Task GoToAsync(int index)
    {
        if (_run is not { IsRunning: true, Plan: { } plan } run || index < 0 || index >= plan.Parts.Count || index == run.Current) return;
        var before = run.CurrentPart;
        run.GoTo(index, DateTime.Now);
        _toldOver = false;
        var part = plan.Parts[index];
        _journal.Add(JournalKind.Part, part.Title, DateTime.Now);
        _main.Log($"Session: {part.Title}, {part.Minutes} minutes.");
        Changed();
        await ShowAsync(part, before);
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ShowAsync(LessonPart part, LessonPart? before)
    {
        if (string.IsNullOrEmpty(part.Show))
        {
            // Nothing is planned for this part, but the break is over.
            if (before?.Show == LessonPlan.Break && _main.Tools.IsBreak) _main.Tools.IsBreak = false;
            return;
        }
        await _main.ShowPlannedAsync(part.Show, part.Minutes);
    }

    public void End()
    {
        if (_run is not { IsRunning: true } run) return;
        run.End(DateTime.Now);
        _timer.Stop();
        if (_main.Tools.IsBreak && run.CurrentPart?.Show == LessonPlan.Break) _main.Tools.IsBreak = false;
        _main.Log($"Session ended after {Minutes(run.Elapsed(DateTime.Now))}. A summary page for viewers can be saved in the Session tab.", LogLevel.Success);
        Changed();
        CommandManager.InvalidateRequerySuggested();
    }

    private void Tick()
    {
        if (_run is { CurrentPart: { } part } run && !_toldOver && run.PartLeft(DateTime.Now) <= TimeSpan.Zero)
        {
            _toldOver = true;
            _main.Log($"The time planned for “{part.Title}” is over." + (run.NextPart is { } next ? $" Next: {next.Title}." : ""), LogLevel.Warning);
        }
        Changed();
    }

    // ------------------------------------------------------------------ texts

    public string ClockText => _run is { } run ? Clock(run.Elapsed(DateTime.Now)) : "";
    public string PartTitle => _run?.CurrentPart?.Title ?? "";
    public string PartNotes => _run?.CurrentPart?.Notes ?? "";
    public string NextTitle => _run?.NextPart is { } next ? $"Next: {next.Title}" : "";

    public string PartLeftText
    {
        get
        {
            if (_run is not { CurrentPart: not null } run) return "";
            var left = run.PartLeft(DateTime.Now);
            return left >= TimeSpan.Zero ? Clock(left) : "+" + Clock(-left);
        }
    }

    public string PartLeftCaption => _run is { CurrentPart: { } part } run
        ? run.PartLeft(DateTime.Now) >= TimeSpan.Zero ? $"left of {part.Minutes} min" : $"over the {part.Minutes} min planned"
        : "";

    public bool PartIsOver => _run is { CurrentPart: not null } run && run.PartLeft(DateTime.Now) < TimeSpan.Zero;

    /// <summary>How much of the part's time is used, 0 to 1.</summary>
    public double PartProgress => _run is { CurrentPart: { } part } run
        ? Math.Clamp(1 - run.PartLeft(DateTime.Now) / TimeSpan.FromMinutes(Math.Max(1, part.Minutes)), 0, 1)
        : 0;

    /// <summary>One line for the compact bar and the header: the part and its time, or how long the lesson runs.</summary>
    public string ShortText => !IsRunning ? "" : HasPlan ? $"{PartTitle}, {PartLeftText} {(PartIsOver ? "over" : "left")}" : ClockText;

    public string ScheduleText
    {
        get
        {
            var now = DateTime.Now;
            if (_run is not { } run)
                return _selected is { Parts.Count: > 0 } plan
                    ? $"{plan.Parts.Count} parts, {plan.TotalMinutes()} minutes. Started now, it ends at {now.AddMinutes(plan.TotalMinutes()):HH:mm}."
                    : "";
            if (!run.IsRunning) return $"Taught from {run.StartedAt:HH:mm} to {run.EndedAt:HH:mm}, {Minutes(run.Elapsed(now))}.";
            if (run.ExpectedEnd(now) is not { } end) return $"Started at {run.StartedAt:HH:mm}.";
            var behind = (int)Math.Round(run.Behind(now).TotalMinutes);
            return behind switch
            {
                0 => $"On time. Ends at {end:HH:mm}.",
                > 0 => $"{behind} min behind. Ends at {end:HH:mm}.",
                _ => $"{-behind} min ahead. Ends at {end:HH:mm}.",
            };
        }
    }

    public bool IsBehind => IsRunning && _run!.Behind(DateTime.Now) >= TimeSpan.FromMinutes(3);

    public string MarkText { get => _markText; set => Set(ref _markText, value); }

    private void AddMark()
    {
        var text = MarkText.Trim();
        if (text.Length == 0) text = PartTitle.Length > 0 ? PartTitle : "Mark";
        _journal.Add(JournalKind.Mark, text, DateTime.Now);
        _main.Log($"Marked: {text}" + (_main.Recording.IsRecording ? ". It becomes a chapter of the recording." : ""));
        MarkText = "";
    }

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    private static string Minutes(TimeSpan t) => $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} min";

    private static LessonPart Copy(LessonPart p) => new() { Title = p.Title, Minutes = p.Minutes, Show = p.Show, Notes = p.Notes };

    private void Changed()
    {
        var now = DateTime.Now;
        for (var i = 0; i < Parts.Count; i++) Parts[i].Update(_run, i, now);
        foreach (var name in new[]
                 {
                     nameof(IsRunning), nameof(HasRun), nameof(HasPlan), nameof(HasParts), nameof(ClockText), nameof(PartTitle), nameof(PartNotes), nameof(NextTitle),
                     nameof(PartLeftText), nameof(PartLeftCaption), nameof(PartIsOver), nameof(PartProgress), nameof(ScheduleText), nameof(IsBehind), nameof(ShortText),
                 })
            OnPropertyChanged(name);
    }

    private void Save()
    {
        try { _studio.SaveConfig(); } catch (IOException) { /* remembered next time something is saved */ }
    }

    // ------------------------------------------------------------------ summary

    /// <summary>Saves a page about the lesson for the viewers and shows it in its folder.</summary>
    private async Task SaveSummaryAsync()
    {
        var path = await WriteSummaryAsync();
        _main.Log($"Summary saved: {path}. Look through it before you send it to the viewers.", LogLevel.Success);
        _main.ShowInFolder(path);
    }

    internal async Task<string> WriteSummaryAsync()
    {
        var run = _run ?? throw new InvalidOperationException("There is no session to write about yet.");
        var until = run.EndedAt ?? DateTime.Now;
        var entries = _journal.Entries.Where(e => e.At >= run.StartedAt && e.At <= until).ToList();
        var pictures = await Task.Run(() => entries.Where(e => e is { Kind: JournalKind.Snapshot, File: not null } && File.Exists(e.File))
            .Select(e => (e.At, Smaller(e.File!), "image/jpeg")).ToList());
        var title = run.Plan is { Name.Length: > 0 } plan ? plan.Name : "Session";
        var html = SummaryPage.Build(new SummaryContent(title, run.StartedAt, until, run, entries, pictures), _studio.Config.StudentTexts);
        var path = OutputFiles.New(_studio.Config.Recording.FolderOrDefault, $"{title} {run.StartedAt:yyyy-MM-dd}", ".html", _main.Log);
        await File.WriteAllTextAsync(path, html);
        return path;
    }

    /// <summary>A snapshot as a JPEG 1600 wide: a page with ten of them can still be sent by mail.</summary>
    private static byte[] Smaller(string file)
    {
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.DecodePixelWidth = 1600;
        picture.UriSource = new Uri(file);
        picture.EndInit();
        var encoder = new JpegBitmapEncoder { QualityLevel = 85, Frames = { BitmapFrame.Create(picture) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

/// <summary>One part of the lesson in the Lesson tab.</summary>
public sealed class LessonPartRow(LessonPart part, string show, ICommand goTo) : ObservableObject
{
    private string _state = "Later", _time = $"{part.Minutes} min";

    public string Title => part.Title;
    public string Notes => part.Notes;
    /// <summary>What goes on air with it.</summary>
    public string Show { get; } = show;
    public ICommand GoToCommand { get; } = goTo;
    /// <summary>Done, Now, or Later.</summary>
    public string State { get => _state; private set => Set(ref _state, value); }
    public string Time { get => _time; private set => Set(ref _time, value); }

    public void Update(LessonRun? run, int index, DateTime now)
    {
        if (run is null)
        {
            State = "Later";
            Time = $"{part.Minutes} min";
            return;
        }
        State = index == run.Current && run.IsRunning ? "Now" : run.WasVisited(index) ? "Done" : "Later";
        Time = run.WasVisited(index) ? $"{(int)run.SpentOn(index, now).TotalMinutes} of {part.Minutes} min" : $"{part.Minutes} min";
    }

    public override string ToString() => Title;
}
