using System.Collections.ObjectModel;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The window in which lessons are prepared: a list of lessons, and the parts of the chosen one. Everything is saved as
/// it is typed.
/// </summary>
public sealed class LessonEditorViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioConfig _config;
    private LessonDraft? _selected;
    private bool _isPasting, _asksDelete;
    private string _pasteText = "";

    public LessonEditorViewModel(MainViewModel main)
    {
        _main = main;
        _config = main.Studio.Config;
        Targets.Add(new ShowTarget(null, "Leave as it is"));
        foreach (var scene in _config.Scenes.Where(s => s.Key != StudioDefaults.ShareScene)) Targets.Add(new ShowTarget(scene.Key, scene.DisplayName));
        Targets.Add(new ShowTarget(LessonPlan.Whiteboard, "Whiteboard"));
        Targets.Add(new ShowTarget(LessonPlan.Break, "Break with a countdown"));

        foreach (var plan in _config.Lessons) Lessons.Add(new LessonDraft(plan, this));
        _selected = Lessons.FirstOrDefault(l => l.Plan.Id == _config.CurrentLesson) ?? Lessons.FirstOrDefault();

        NewCommand = new RelayCommand(New);
        CopyCommand = new RelayCommand(Copy, () => Selected is not null);
        DeleteCommand = new RelayCommand(() => AsksDelete = true, () => Selected is not null);
        ConfirmDeleteCommand = new RelayCommand(Delete, () => Selected is not null);
        KeepCommand = new RelayCommand(() => AsksDelete = false);
        AddPartCommand = new RelayCommand(() => Selected?.Add(new LessonPart()), () => Selected is not null);
        PasteCommand = new RelayCommand(() =>
        {
            PasteText = Selected?.Plan.ToText() ?? "";
            IsPasting = true;
        }, () => Selected is not null);
        ApplyPasteCommand = new RelayCommand(ApplyPaste, () => LessonPlan.ParseParts(PasteText).Count > 0);
        CancelPasteCommand = new RelayCommand(() => IsPasting = false);
    }

    public ObservableCollection<LessonDraft> Lessons { get; } = [];
    public bool IsEmpty => Lessons.Count == 0;
    /// <summary>What a part can put on air.</summary>
    public ObservableCollection<ShowTarget> Targets { get; } = [];

    public LessonDraft? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            IsPasting = AsksDelete = false;
            if (value is not null) _config.CurrentLesson = value.Plan.Id;
            OnPropertyChanged(nameof(HasSelected));
        }
    }

    public bool HasSelected => Selected is not null;

    public ICommand NewCommand { get; }
    public ICommand CopyCommand { get; }
    /// <summary>Asks first; <see cref="ConfirmDeleteCommand"/> deletes.</summary>
    public ICommand DeleteCommand { get; }
    public ICommand ConfirmDeleteCommand { get; }
    public ICommand KeepCommand { get; }
    public ICommand AddPartCommand { get; }
    /// <summary>Opens the parts as text, one per line.</summary>
    public ICommand PasteCommand { get; }
    public ICommand ApplyPasteCommand { get; }
    public ICommand CancelPasteCommand { get; }

    /// <summary>The question whether to delete is open. It is in the window itself: a message box would not be hidden from captures.</summary>
    public bool AsksDelete { get => _asksDelete; private set { if (Set(ref _asksDelete, value)) OnPropertyChanged(nameof(DeleteQuestion)); } }
    public string DeleteQuestion => $"Delete the session “{Selected?.Name}”? This cannot be undone.";

    public bool IsPasting { get => _isPasting; private set => Set(ref _isPasting, value); }
    public string PasteText { get => _pasteText; set => Set(ref _pasteText, value); }

    private void New()
    {
        var plan = new LessonPlan { Name = $"Session {Lessons.Count + 1}", Parts = [new LessonPart { Title = "Introduction", Minutes = 5 }] };
        Insert(plan, _config.Lessons.Count);
    }

    private void Copy()
    {
        if (Selected is not { } from) return;
        var plan = new LessonPlan
        {
            Name = from.Name + " (copy)",
            Parts = [.. from.Plan.Parts.Select(p => new LessonPart { Title = p.Title, Minutes = p.Minutes, Show = p.Show, Notes = p.Notes })],
        };
        Insert(plan, Lessons.IndexOf(from) + 1);
    }

    private void Insert(LessonPlan plan, int at)
    {
        _config.Lessons.Insert(at, plan);
        var draft = new LessonDraft(plan, this);
        Lessons.Insert(at, draft);
        Selected = draft;
        OnPropertyChanged(nameof(IsEmpty));
        Save();
    }

    private void Delete()
    {
        if (Selected is not { } gone) return;
        AsksDelete = false;
        var at = Lessons.IndexOf(gone);
        _config.Lessons.Remove(gone.Plan);
        Lessons.Remove(gone);
        Selected = Lessons.Count == 0 ? null : Lessons[Math.Min(at, Lessons.Count - 1)];
        OnPropertyChanged(nameof(IsEmpty));
        Save();
    }

    /// <summary>Takes the parts from the text. A part whose title was there before keeps its scene and notes.</summary>
    private void ApplyPaste()
    {
        if (Selected is not { } draft) return;
        var before = draft.Plan.Parts.ToList();
        var parts = LessonPlan.ParseParts(PasteText);
        foreach (var part in parts)
        {
            if (before.FirstOrDefault(p => p.Title.Equals(part.Title, StringComparison.CurrentCultureIgnoreCase)) is not { } same) continue;
            (part.Show, part.Notes) = (same.Show, same.Notes);
            before.Remove(same);
        }
        draft.Replace(parts);
        IsPasting = false;
    }

    internal void Save()
    {
        try { _main.Studio.SaveConfig(); }
        catch (System.IO.IOException e) { _main.Log("The session could not be saved: " + e.Message, LogLevel.Error); }
    }

    /// <summary>The window closes: the Lesson tab takes over the changes.</summary>
    public void Close()
    {
        Save();
        _main.Lesson.Reload();
    }
}

/// <summary>What a part of a lesson puts on air; a null key changes nothing.</summary>
public sealed record ShowTarget(string? Key, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A lesson in the editor.</summary>
public sealed class LessonDraft : ObservableObject
{
    private readonly LessonEditorViewModel _editor;

    public LessonDraft(LessonPlan plan, LessonEditorViewModel editor)
    {
        Plan = plan;
        _editor = editor;
        foreach (var part in plan.Parts) Parts.Add(new PartDraft(part, this));
    }

    public LessonPlan Plan { get; }
    public ObservableCollection<PartDraft> Parts { get; } = [];
    public IReadOnlyList<ShowTarget> Targets => _editor.Targets;

    public string Name
    {
        get => Plan.Name;
        set
        {
            if (Plan.Name == value) return;
            Plan.Name = value;
            OnPropertyChanged();
            _editor.Save();
        }
    }

    public string TotalText => Plan.Parts.Count == 0 ? "No parts yet" : $"{Plan.Parts.Count} {(Plan.Parts.Count == 1 ? "part" : "parts")}, {Plan.TotalMinutes()} min";

    public void Add(LessonPart part)
    {
        Plan.Parts.Add(part);
        Parts.Add(new PartDraft(part, this));
        Changed();
    }

    public void Remove(PartDraft part)
    {
        Plan.Parts.Remove(part.Part);
        Parts.Remove(part);
        Changed();
    }

    public void Move(PartDraft part, int by)
    {
        var from = Parts.IndexOf(part);
        var to = from + by;
        if (from < 0 || to < 0 || to >= Parts.Count) return;
        Parts.Move(from, to);
        Plan.Parts.RemoveAt(from);
        Plan.Parts.Insert(to, part.Part);
        Changed();
    }

    public void Replace(IReadOnlyList<LessonPart> parts)
    {
        Plan.Parts = [.. parts];
        Parts.Clear();
        foreach (var part in parts) Parts.Add(new PartDraft(part, this));
        Changed();
    }

    internal void Changed()
    {
        OnPropertyChanged(nameof(TotalText));
        _editor.Save();
        CommandManager.InvalidateRequerySuggested();
    }

    public override string ToString() => Name;
}

/// <summary>One part of a lesson in the editor.</summary>
public sealed class PartDraft(LessonPart part, LessonDraft lesson) : ObservableObject
{
    public LessonPart Part { get; } = part;
    public IReadOnlyList<ShowTarget> Targets => lesson.Targets;

    public string Title { get => Part.Title; set { if (Part.Title != value) { Part.Title = value; Tell(nameof(Title)); } } }
    public string Notes { get => Part.Notes; set { if (Part.Notes != value) { Part.Notes = value; Tell(nameof(Notes)); } } }

    /// <summary>As text, so that anything typed is accepted and what is no number is put right.</summary>
    public string Minutes
    {
        get => Part.Minutes.ToString();
        set
        {
            if (int.TryParse(value, out var minutes)) Part.Minutes = Math.Clamp(minutes, 1, LessonPlan.MaxMinutes);
            Tell(nameof(Minutes));
        }
    }

    public ShowTarget Show
    {
        get => Targets.FirstOrDefault(t => t.Key == Part.Show) ?? Targets[0];
        set { if (value is not null && Part.Show != value.Key) { Part.Show = value.Key; Tell(nameof(Show)); } }
    }

    public ICommand UpCommand => new RelayCommand(() => lesson.Move(this, -1));
    public ICommand DownCommand => new RelayCommand(() => lesson.Move(this, 1));
    public ICommand RemoveCommand => new RelayCommand(() => lesson.Remove(this));

    private void Tell(string name)
    {
        OnPropertyChanged(name);
        lesson.Changed();
    }

    public override string ToString() => Title;
}
