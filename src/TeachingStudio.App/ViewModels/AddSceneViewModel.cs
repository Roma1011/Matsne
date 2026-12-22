using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.ViewModels;

/// <summary>One thing that can be put on the panel, on the first page of the window.</summary>
/// <param name="IsAdded">It is there once at the most, and it is there.</param>
public sealed record TileKind(string Title, string Detail, string Icon, bool IsAdded, ICommand Command)
{
    public bool CanAdd => !IsAdded;
    public override string ToString() => IsAdded ? $"{Title}, on the panel already" : $"{Title}: {Detail}";
}

/// <summary>An open window, a program that may be closed, or a source of the studio, to be chosen for a scene or for one half of it.</summary>
public sealed class PartChoice : ObservableObject
{
    private string? _mark;

    public PartChoice(ShareCandidateViewModel window)
    {
        Window = window;
        window.PropertyChanged += (_, e) => OnPropertyChanged(e.PropertyName switch
        {
            nameof(ShareCandidateViewModel.Title) => nameof(Title),
            nameof(ShareCandidateViewModel.Program) => nameof(Detail),
            _ => e.PropertyName,
        });
    }

    public PartChoice(string sourceId, string title, string detail, string icon)
    {
        (SourceId, _title, _detail, Glyph) = (sourceId, title, detail, icon);
    }

    /// <param name="program">The program the user gave by its file.</param>
    /// <param name="sourceId">Its source, when the scene that is changed shows it already.</param>
    public PartChoice(ProgramFile program, string? sourceId = null)
    {
        (Program, SourceId, _title, _detail) = (program, sourceId, program.Name, "Opens when you show it");
        LargeIcon = WindowPictures.IconOf(program.Path);
    }

    private readonly string _title = "", _detail = "";
    public ProgramFile? Program { get; }
    /// <summary>The icon of a program, where a window has its picture.</summary>
    public ImageSource? LargeIcon { get; }
    public string? SourceId { get; }
    public ShareCandidateViewModel? Window { get; }
    public string Title => Window?.Title ?? _title;
    /// <summary>The program of a window; for a source, what it is.</summary>
    public string Detail => Window?.Program ?? _detail;
    /// <summary>The icon in place of a picture.</summary>
    public string Glyph { get; } = "\uE737";
    public ImageSource? Picture => Window?.Picture;
    public ImageSource? Icon => Window?.Icon;
    public string? Placeholder => Window?.Placeholder;
    public bool HasGlyph => Window is null && LargeIcon is null;
    /// <summary>The window's whole title, or where the program is.</summary>
    public string ToolTip => Program?.Path ?? Title;
    public bool CanShow => Window is null or { CanShare: true };

    /// <summary>"Chosen", or which half it is on; null when it is not chosen.</summary>
    public string? Mark { get => _mark; set { if (Set(ref _mark, value)) OnPropertyChanged(nameof(IsChosen)); } }
    public bool IsChosen => Mark is not null;

    /// <summary>A name for the panel. Every Windows app runs in the same program, so its title says more.</summary>
    public string ShortName => Window is null ? Title : Window.Window.ClassName == WindowEnumerator.AppFrameClassName ? Title : Detail;
    public ScenePart Part => Program is not null ? new ScenePart(null, null, Program) : Window is null ? new ScenePart(SourceId) : new ScenePart(null, Window.Window);
    public override string ToString() => $"{Title}, {Detail}{(Mark is null ? "" : ", " + Mark.ToLowerInvariant())}";
}

/// <summary>
/// The window that fills the panel: first what kind of thing viewers should see, then, where it matters, which one. The
/// second page also changes a scene that is there already.
/// </summary>
public sealed class AddSceneViewModel : ObservableObject
{
    /// <summary>Pixels of the small pictures (twice their size on the screen, for scaled displays).</summary>
    private const int PictureWidth = 420, PictureHeight = 236;

    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly Func<IReadOnlyList<WindowInfo>> _open;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly CancellationTokenSource _closed = new();
    private readonly PartChoice?[] _halves = new PartChoice?[2];
    /// <summary>What the scene showed when it was opened for a change: sources that stay when nothing else is chosen.</summary>
    private readonly IReadOnlyList<string> _before = [];
    private SceneType? _type;
    private int _half;
    private string _name = "", _suggested = "", _hotkey = "", _programPath = "", _takenPath = "";
    private string? _problem, _file;
    private ImageSource? _picture;
    private bool _busy;

    /// <param name="main">The control panel.</param>
    /// <param name="edit">The scene to change; none to add one.</param>
    /// <param name="open">The windows to choose from; all that can be shown when left out.</param>
    public AddSceneViewModel(MainViewModel main, SceneDefinition? edit = null, Func<IReadOnlyList<WindowInfo>>? open = null)
    {
        _main = main;
        _studio = main.Studio;
        _open = open ?? _studio.Windows.GetShareableWindows;
        Edited = edit;
        PickCommand = new RelayCommand(p => Pick((PartChoice)p!), p => p is PartChoice { CanShow: true });
        BackCommand = new RelayCommand(Back);
        SwapCommand = new RelayCommand(Swap, () => _halves.Any(h => h is not null));
        LeftCommand = new RelayCommand(() => ActiveHalf = 0);
        RightCommand = new RelayCommand(() => ActiveHalf = 1);
        ChoosePictureCommand = new RelayCommand(() => ChoosePicture());
        BrowseProgramCommand = new RelayCommand(BrowseProgram);
        UsePathCommand = new RelayCommand(UsePath);
        RefreshCommand = new RelayCommand(() => Refresh(newPictures: true));
        NoHotkeyCommand = new RelayCommand(() => Hotkey = "");
        ConfirmCommand = new AsyncCommand(ConfirmAsync, ShowProblem, () => CanConfirm && !_busy);
        BringBackCommand = new AsyncCommand(async () =>
        {
            await _main.BringBackEarlierAsync();
            Done?.Invoke();
        }, ShowProblem);
        _timer.Tick += (_, _) => Refresh(newPictures: false);

        if (edit is null)
        {
            FillKinds();
            return;
        }
        (_name, _hotkey, _before) = (edit.DisplayName, edit.Hotkey, _studio.PartsOf(edit));
        if (edit.Type == SceneType.Picture)
            _picture = PictureFiles.Of(_studio.Config.FindSource(_before.FirstOrDefault() ?? "")?.PictureFile);
        Enter(edit.Type ?? SceneType.Slides);
        Problem = main.WhyAsked;
        _studio.LayoutChanged += OnLayoutChanged;
    }

    /// <summary>The scene that is changed was taken off the panel meanwhile, by an AI assistant for example.</summary>
    public event Action? Gone;

    private void OnLayoutChanged()
    {
        if (_studio.Config.FindScene(Edited!.Key) is null) Gone?.Invoke();
    }

    /// <summary>The scene is on the panel; the window can close.</summary>
    public event Action? Done;

    /// <summary>The window was closed: no more looking for windows.</summary>
    public void Close()
    {
        _timer.Stop();
        _closed.Cancel();
        _studio.LayoutChanged -= OnLayoutChanged;
    }

    // ------------------------------------------------------------------ first page: what kind

    public ObservableCollection<TileKind> Kinds { get; } = [];
    public bool IsChoosingKind => _type is null;
    /// <summary>The scenes of the version before can come back.</summary>
    public bool OffersEarlier => IsChoosingKind && _studio.Config.Earlier is not null;
    public ICommand BringBackCommand { get; }

    private void FillKinds()
    {
        var c = _studio.Config;
        var keys = c.PanelKeys();
        Kinds.Clear();
        More("A program", "Your editor, a game, a document. It doesn't have to be open.", "\uE737", SceneType.Window);
        Once("PowerPoint slides", "Only the slide show. Your notes stay with you.", "\uE786", SceneType.Slides);
        More("Two side by side", "Two windows at once, such as code and slides.", "\uE90D", SceneType.Split);
        Once("Clean browser", "Without your tabs, history and sign-ins.", "\uE774", SceneType.Browser);
        Once("Camera", "You, over the whole picture.", "\uE714", SceneType.Camera);
        Kinds.Add(new TileKind("Picture", "A title, a schedule or a logo from a file.", "\uE8B9", false, new RelayCommand(() => ChoosePicture())));
        if (!_studio.UsesObs)
        {
            Tile("Whiteboard", "An empty board to write and draw on.", "\uEE56", LessonPlan.Whiteboard);
            Tile("Break", "A countdown until you are back.", "\uEC32", LessonPlan.Break);
        }
        Tile("Free share", "Pick another window each time you click it.", "\uE72D", StudioDefaults.ShareScene);

        void More(string title, string detail, string icon, SceneType type) =>
            Kinds.Add(new TileKind(title, detail, icon, false, new RelayCommand(() => Enter(type))));
        void Once(string title, string detail, string icon, SceneType type) =>
            Kinds.Add(new TileKind(title, detail, icon, c.Scenes.Any(s => s.Type == type), new AsyncCommand(async () =>
            {
                await _main.AddSceneAsync(type, title, []);
                Done?.Invoke();
            }, ShowProblem)));
        void Tile(string title, string detail, string icon, string key) =>
            Kinds.Add(new TileKind(title, detail, icon, keys.Contains(key), new RelayCommand(() =>
            {
                _main.AddTile(key, title);
                Done?.Invoke();
            })));
    }

    // ------------------------------------------------------------------ second page: which one

    /// <summary>The scene that is changed; null while a new one is added.</summary>
    public SceneDefinition? Edited { get; }
    public bool IsEditing => Edited is not null;
    public bool IsChoosing => _type is not null;
    public bool CanGoBack => IsChoosing && !IsEditing;
    /// <summary>Windows are offered; the slides, the clean browser and the camera have nothing to choose.</summary>
    public bool OffersWindows => _type is SceneType.Window or SceneType.Split && !IsFixed;
    public bool IsSplit => _type == SceneType.Split && !IsFixed;
    public bool IsPicture => _type == SceneType.Picture && !IsFixed;
    /// <summary>Its name and hotkey are all there is to change here.</summary>
    public bool IsFixed => Edited is { Type: null or SceneType.Slides or SceneType.Browser or SceneType.Camera };
    /// <summary>The window's size in the picture, its edges and so on are changed in Sources.</summary>
    public bool IsFromBefore => Edited is { Type: null };

    public string WindowTitle => IsEditing ? $"Matsne: {Edited!.DisplayName}" : "Matsne: Add a scene";
    public string Heading => IsChoosingKind ? "What do you want to show?"
        : IsFixed ? Edited!.DisplayName
        : IsSplit ? "Which two do you want to show?"
        : IsPicture ? "Your picture"
        : "Which program do you want to show?";
    public string Explanation => IsChoosingKind ? "It gets a place on the panel. Viewers see it only when you click it there."
        : IsFixed ? "Change its name or its hotkey."
        : IsSplit ? "Choose one for each half. Viewers see these two and nothing else."
        : IsPicture ? "Matsne keeps a copy, so you can move or delete the file."
        : "Viewers see only this window: not your desktop, your other windows or notifications.";

    public ObservableCollection<PartChoice> Choices { get; } = [];
    public bool IsEmpty => OffersWindows && Choices.All(c => c is { Window: null, Program: null });
    public string ConfirmText => IsEditing ? "Save" : "Add to the panel";

    public string Name
    {
        get => _name;
        set
        {
            if (!Set(ref _name, value)) return;
            Problem = null;
            Requery();
        }
    }

    /// <summary>Only while a scene is changed: a new one gets the first hotkey that is free.</summary>
    public string Hotkey { get => _hotkey; set { if (Set(ref _hotkey, value)) Problem = null; } }

    /// <summary>
    /// The path of a program that need not be open. As soon as it leads to one, that is chosen; what is wrong with it is
    /// said when it is complete, or when the user goes on (<see cref="CheckPath"/>).
    /// </summary>
    public string ProgramPath
    {
        get => _programPath;
        set
        {
            if (!Set(ref _programPath, value)) return;
            Problem = null;
            if (ProgramFile.LooksComplete(value)) TakeProgram(value);
        }
    }

    /// <summary>The picture of a picture scene.</summary>
    public ImageSource? Picture { get => _picture; private set => Set(ref _picture, value); }

    public string LeftName => NameOf(0);
    public string RightName => NameOf(1);
    /// <summary>The half that the next click fills: 0 is the left one.</summary>
    public int ActiveHalf
    {
        get => _half;
        set
        {
            if (Set(ref _half, value)) foreach (var name in new[] { nameof(IsLeftActive), nameof(IsRightActive), nameof(Hint) }) OnPropertyChanged(name);
        }
    }
    public bool IsLeftActive => IsSplit && ActiveHalf == 0;
    public bool IsRightActive => IsSplit && ActiveHalf == 1;

    /// <summary>Why it could not be done, or null.</summary>
    public string? Problem { get => _problem; private set { if (Set(ref _problem, value)) OnPropertyChanged(nameof(Hint)); } }

    /// <summary>What to do next, or what to know about the choice.</summary>
    public string Hint
    {
        get
        {
            if (Problem is not null || IsChoosingKind) return "";
            if (IsFixed) return IsFromBefore ? "What it shows is set in Sources, Manage." : "";
            if (IsPicture) return Picture is null ? "The picture is gone. Choose another one." : "";
            for (var i = 0; i < (IsSplit ? 2 : 1); i++)
                if (_halves[i] is null && MissingBefore(i) is { } gone)
                    return $"{gone} is not open now. Open it, or choose another window.";
            var chosen = _halves.Take(IsSplit ? 2 : 1).ToList();
            if (chosen.Contains(null))
                return !IsSplit ? "Choose a window, or give a path." : ActiveHalf == 0 ? "Click what the left half should show." : "Click what the right half should show.";
            if (IsSplit && ReferenceEquals(chosen[0], chosen[1])) return "Choose two different ones.";
            if (chosen.OfType<PartChoice>().Any(c => c.Program is { } p && ShareCandidateViewModel.IsBrowser(p.ExeName) && p.Arguments?.Contains("--app", StringComparison.Ordinal) != true)) return ShareCandidateViewModel.BrowserHint;
            if (!IsSplit && chosen[0]!.Program is not null) return "If it is closed, Matsne opens it first.";
            var hints = chosen.OfType<PartChoice>().Where(c => c.Window is not null).Select(c => c.Window!.Hint).ToList();
            return hints.FirstOrDefault(h => !h.StartsWith("Viewers see this window alone", StringComparison.Ordinal)) ??
                   (IsSplit ? "" : hints.FirstOrDefault() ?? "");
        }
    }

    public ICommand PickCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand SwapCommand { get; }
    public ICommand LeftCommand { get; }
    public ICommand RightCommand { get; }
    public ICommand ChoosePictureCommand { get; }
    public ICommand BrowseProgramCommand { get; }
    public ICommand UsePathCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand NoHotkeyCommand { get; }
    public ICommand ConfirmCommand { get; }

    /// <summary>Asks for the file of a picture (tests answer it themselves).</summary>
    internal Func<string?> AskForPicture { get; set; } = ChooseAPicture;

    internal static string? ChooseAPicture()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a picture", Filter = PictureFiles.Filter, InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>
    /// Asks for the file of a program. It opens at the programs of the Start menu: there everybody finds them by name.
    /// </summary>
    internal Func<string?> AskForProgram { get; set; } = () =>
    {
        var mine = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a program", Filter = "Programs and shortcuts|*.exe;*.lnk", DereferenceLinks = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        };
        // Programs installed for this user only are in another folder.
        if (Directory.Exists(mine)) dialog.CustomPlaces = [new Microsoft.Win32.FileDialogCustomPlace(mine)];
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    private bool CanConfirm => Name.Trim().Length > 0 && (IsFixed || (IsPicture
        ? Picture is not null
        : Enumerable.Range(0, IsSplit ? 2 : 1).All(i => _halves[i] is { CanShow: true } || (_halves[i] is null && MissingBefore(i) is not null)) &&
          (!IsSplit || _halves[0] is null || !ReferenceEquals(_halves[0], _halves[1]))));

    /// <summary>The page for one kind of scene.</summary>
    internal void Enter(SceneType type)
    {
        _type = type;
        Problem = null;
        if (OffersWindows)
        {
            Choices.Clear();
            (_halves[0], _halves[1]) = (null, null);
            if (IsSplit)
            {
                Choices.Add(new PartChoice(StudioDefaults.Slides, "PowerPoint slides", "The running slide show", "\uE786"));
                if (_studio.MainCamera is { Enabled: true }) Choices.Add(new PartChoice(StudioDefaults.Camera, "Camera", "You", "\uE714"));
                Choices.Add(new PartChoice(StudioDefaults.Browser, "Clean browser", "Without your tabs", "\uE774"));
            }
            foreach (var id in _before)
                if (_studio.Config.FindSource(id)?.Program is { } program) Choices.Add(new PartChoice(program, id));
            _programPath = _takenPath = !IsSplit && Choices.FirstOrDefault()?.Program is { } its ? its.Path : "";
            Refresh(newPictures: false);
            for (var i = 0; i < Math.Min(_before.Count, IsSplit ? 2 : 1); i++) _halves[i] = ChoiceOf(_before[i]);
            ActiveHalf = IsSplit && _halves[0] is not null && _halves[1] is null ? 1 : 0;
            Mark();
            _timer.Start();
        }
        PageChanged();
    }

    private void Back()
    {
        _type = null;
        _timer.Stop();
        Problem = null;
        (_name, _suggested, _file, _programPath) = ("", "", null, "");
        FillKinds();
        PageChanged();
    }

    private void PageChanged()
    {
        OnPropertyChanged(string.Empty);
        Requery();
    }

    private static void Requery() => CommandManager.InvalidateRequerySuggested();

    // ------------------------------------------------------------------ choosing

    private void Pick(PartChoice choice)
    {
        // A path that was given up says nothing about the window that is chosen now.
        if (!IsSplit && choice.Program is null && _programPath.Length > 0)
        {
            _programPath = "";
            OnPropertyChanged(nameof(ProgramPath));
        }
        Problem = null;
        var other = 1 - ActiveHalf;
        var half = IsSplit ? ActiveHalf : 0;
        _halves[half] = choice;
        // The same thing can't be on both halves: it moves over.
        if (IsSplit && ReferenceEquals(_halves[other], choice)) _halves[other] = null;
        Mark();
        if (IsSplit && _halves[other] is null) ActiveHalf = other;
        Suggest();
        Requery();
    }

    private void Swap()
    {
        (_halves[0], _halves[1]) = (_halves[1], _halves[0]);
        Mark();
        Suggest();
    }

    private void Mark()
    {
        foreach (var choice in Choices)
            choice.Mark = ReferenceEquals(choice, _halves[0]) ? IsSplit ? "Left" : "Chosen" : IsSplit && ReferenceEquals(choice, _halves[1]) ? "Right" : null;
        foreach (var name in new[] { nameof(LeftName), nameof(RightName), nameof(Hint) }) OnPropertyChanged(name);
    }

    private string NameOf(int half) => _halves[half] is { } choice ? choice.Window is null ? choice.Title : FreeShareViewModel.Shorten(choice.Title) : MissingBefore(half) ?? "Nothing yet";

    /// <summary>What a half showed before the change and still would, although its window is not open now.</summary>
    private string? MissingBefore(int half) => half < _before.Count ? _studio.Config.FindSource(_before[half])?.DisplayName : null;

    /// <summary>The name follows the choice until the user writes one.</summary>
    private void Suggest()
    {
        if (IsEditing || Name != _suggested) return;
        var names = _halves.OfType<PartChoice>().Select(c => FreeShareViewModel.Shorten(c.ShortName)).ToList();
        if (names.Count == 0) return;
        Name = _suggested = string.Join(" and ", names);
    }

    private PartChoice? ChoiceOf(string sourceId) =>
        Choices.FirstOrDefault(c => c.SourceId == sourceId) ??
        (_studio.WindowNow(sourceId) is { } window ? Choices.FirstOrDefault(c => c.Window?.Window.Handle == window.Handle) : null);

    /// <summary>
    /// Adds windows that were opened and removes closed ones. The others keep their place, so nothing moves under the mouse.
    /// </summary>
    private void Refresh(bool newPictures)
    {
        var open = _open();
        for (var i = Choices.Count - 1; i >= 0; i--)
        {
            if (Choices[i].Window is not { } row) continue;
            if (open.FirstOrDefault(w => w.Handle == row.Window.Handle && w.ProcessId == row.Window.ProcessId) is { } now)
            {
                row.Update(now, isShared: false);
                continue;
            }
            var gone = Choices[i];
            Choices.RemoveAt(i);
            for (var half = 0; half < 2; half++)
                if (ReferenceEquals(_halves[half], gone)) _halves[half] = null;
        }
        foreach (var window in open.Where(w => Choices.All(c => c.Window?.Window.Handle != w.Handle)))
        {
            var row = new ShareCandidateViewModel(window, isShared: false);
            var choice = new PartChoice(row);
            choice.PropertyChanged += OnChoiceChanged;
            Choices.Add(choice);
            _ = row.LoadAsync(_studio.Windows.GetExePath(window.ProcessId), PictureWidth, PictureHeight, _closed.Token);
        }
        if (newPictures)
            foreach (var choice in Choices) _ = choice.Window?.TakePictureAsync(PictureWidth, PictureHeight, _closed.Token);
        Mark();
        OnPropertyChanged(nameof(IsEmpty));
        Requery();
    }

    // ------------------------------------------------------------------ a program by its file

    /// <summary>The program gets a card in front of the windows, and is chosen. A shortcut counts as what it leads to.</summary>
    private void TakeProgram(string typed)
    {
        try
        {
            var program = ProgramFile.Read(typed);
            _takenPath = typed;
            var card = Choices.FirstOrDefault(c => c.Program?.IsSameAs(program) == true);
            if (card is null) Choices.Insert(Choices.TakeWhile(c => c.Window is null).Count(), card = new PartChoice(program));
            if (!_halves.Contains(card)) Pick(card);
            OnPropertyChanged(nameof(IsEmpty));
            ProgramTaken?.Invoke();
        }
        catch (InvalidOperationException e)
        {
            Problem = e.Message;
        }
        Requery();
    }

    /// <summary>A program was chosen by its file: its card is at the beginning of the list.</summary>
    public event Action? ProgramTaken;

    /// <summary>The user leaves the box: a path that leads nowhere is not passed over in silence.</summary>
    internal void CheckPath()
    {
        if (ProgramPath.Trim().Length > 0 && ProgramPath != _takenPath) TakeProgram(ProgramPath);
    }

    /// <summary>Enter in the box: takes the path, or adds the scene when it is taken already.</summary>
    private void UsePath()
    {
        if (ProgramPath.Trim().Length > 0 && ProgramPath != _takenPath) TakeProgram(ProgramPath);
        else if (ConfirmCommand.CanExecute(null)) ConfirmCommand.Execute(null);
    }

    private void BrowseProgram()
    {
        if (AskForProgram() is not { } file || _closed.IsCancellationRequested) return;
        // A shortcut is shown as such: that is what the user chose.
        _programPath = "";
        ProgramPath = file;
        if (!ProgramFile.LooksComplete(file)) TakeProgram(file);
    }

    /// <summary>The name of a program is known a moment after its window is in the list.</summary>
    private void OnChoiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PartChoice.Detail) && _halves.Contains(sender)) Suggest();
    }

    /// <summary>Asks for a picture and shows it; when the user changes their mind, everything stays.</summary>
    private void ChoosePicture()
    {
        Problem = null;
        if (AskForPicture() is not { } file || _closed.IsCancellationRequested) return;
        try
        {
            var picture = PictureFiles.Open(file);
            (_file, Picture) = (file, picture);
        }
        catch (InvalidOperationException e)
        {
            Problem = e.Message;
            return;
        }
        if (!IsEditing && Name == _suggested) Name = _suggested = Path.GetFileNameWithoutExtension(file);
        if (_type is null) Enter(SceneType.Picture);
        OnPropertyChanged(nameof(Hint));
        Requery();
    }

    // ------------------------------------------------------------------ done

    private async Task ConfirmAsync()
    {
        if (!CanConfirm || _type is not { } type) return;
        Problem = null;
        _busy = true;
        try
        {
            var parts = IsPicture || IsFixed ? [] : Enumerable.Range(0, IsSplit ? 2 : 1).Select(PartOf).ToList();
            if (Edited is { } scene) await _main.ChangeSceneAsync(scene, Name, Hotkey, IsChanged(parts) ? parts : null, _file);
            else await _main.AddSceneAsync(type, Name, parts, _file);
        }
        finally
        {
            _busy = false;
        }
        Done?.Invoke();
    }

    /// <summary>What was there before stays the same source, with everything set for it in Sources.</summary>
    private ScenePart PartOf(int half) =>
        half < _before.Count && (_halves[half] is null || ReferenceEquals(_halves[half], ChoiceOf(_before[half])))
            ? new ScenePart(_before[half])
            : _halves[half]!.Part;

    private bool IsChanged(List<ScenePart> parts) => parts.Count > 0 && !parts.Select(p => p.SourceId).SequenceEqual(_before);

    private void ShowProblem(Exception problem)
    {
        _main.Log(problem.Message, LogLevel.Warning);
        // First the list: a window that is gone leaves it.
        if (OffersWindows) Refresh(newPictures: false);
        Problem = problem.Message;
        Requery();
    }
}
