using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.ViewModels;

/// <summary>One thing in the picture that can be moved.</summary>
/// <param name="Item">Its item in the scene; null for the place of the alerts.</param>
public sealed record ArrangePart(SceneItemDefinition? Item, SourceDefinition? Source, string Name, string Icon)
{
    public bool IsText => Source?.Kind == SourceKind.Text;
    /// <summary>The user put it there, so the user can take it off again.</summary>
    public bool IsExtra => Item?.Extra == true;
    public bool IsCamera => Item?.CameraCorner == true;
    public override string ToString() => Name;
}

/// <summary>A colour for a text.</summary>
public sealed class TextColorChoice(string name, string color, ICommand command) : ObservableObject
{
    private bool _isChosen;
    public string Name { get; } = name;
    public string Color { get; } = color;
    public Brush Brush { get; } = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    public ICommand Command { get; } = command;
    public bool IsChosen { get => _isChosen; set => Set(ref _isChosen, value); }
}

/// <summary>An open window that can be put over the scene.</summary>
public sealed record OverWindow(string Title, string Program, ICommand Command);

/// <summary>
/// The window where a scene is arranged: its windows, the camera, and whatever the user puts over them (a logo, a text,
/// one more window) are moved and sized with the mouse. Everything is saved as it is done; Undo goes back.
/// </summary>
public sealed class ArrangeViewModel : ObservableObject
{
    /// <summary>A small logo or a line of text gets no lower than this.</summary>
    internal const double Smallest = 24;
    /// <summary>New things keep this distance from the edge of the picture.</summary>
    private const double Margin = 48;
    private const int MostSteps = 100;

    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly string _key;
    private readonly bool _withAlerts;
    private readonly Stack<Arrangement> _before = [];
    private ArrangePart? _selected;
    private string? _problem;
    private bool _writing, _filling, _busy;

    /// <param name="main">The control panel.</param>
    /// <param name="scene">The scene to arrange.</param>
    /// <param name="alerts">Show where alerts are, and begin with them.</param>
    public ArrangeViewModel(MainViewModel main, SceneDefinition scene, bool alerts = false)
    {
        _main = main;
        _studio = main.Studio;
        _key = scene.Key;
        _withAlerts = alerts || _studio.Config.Alerts.Box is not null;
        Stage = main.StageOf(scene.Key);
        FindWindows = _studio.Windows.GetShareableWindows;
        AddPictureCommand = new RelayCommand(AddPicture);
        AddTextCommand = new RelayCommand(AddText);
        RemoveCommand = new RelayCommand(Remove, () => Selected?.IsExtra == true);
        ForwardCommand = new RelayCommand(() => Reorder(1), () => Selected?.IsExtra == true);
        BackwardCommand = new RelayCommand(() => Reorder(-1), () => Selected?.IsExtra == true);
        FillCommand = new RelayCommand(() => Put(new Box(0, 0, Width, Height)), () => Selected is { Item: not null });
        ResetCommand = new RelayCommand(Reset, () => Scene?.Items.Any(i => i.PlacedByHand && !i.Extra && !i.CameraCorner) == true);
        UndoCommand = new RelayCommand(Undo, () => _before.Count > 0);
        foreach (var (name, color) in new[] { ("White", "#FFFFFF"), ("Black", "#14131D"), ("Amber", "#FFB020"), ("Violet", "#B99AFF"), ("Green", "#2BD576"), ("Red", "#F4615E") })
            Colors.Add(new TextColorChoice(name, color, new RelayCommand(() => TextColor = color)));
        Fill();
        Selected = alerts ? Parts.FirstOrDefault(p => p.Item is null) : null;
        if (_withAlerts) Stage.ShowSampleAlert(_main.Live.Alerts.Sample);
        _studio.LayoutChanged += OnLayoutChanged;
        _studio.ProgramSceneChanged += OnSceneChanged;
    }

    /// <summary>The picture of the scene, live.</summary>
    public StageCompositor Stage { get; }
    public string SceneKey => _key;
    private SceneDefinition? Scene => _studio.Config.FindScene(_key);
    public double Width => _studio.Config.Canvas.Width;
    public double Height => _studio.Config.Canvas.Height;

    public string WindowTitle => $"ShowBright: Arrange {Scene?.DisplayName}";
    public string Heading => Scene?.DisplayName ?? "";
    public bool IsLive => _studio.LiveScene is { } live && live.Key == _key;
    public string Note => IsLive ? "Viewers see this scene now, and everything you change in it." : "Viewers don't see this scene now. It will look like this when you show it.";

    /// <summary>What is in the picture, the front one first.</summary>
    public ObservableCollection<ArrangePart> Parts { get; } = [];
    /// <summary>Something was moved, added or taken off: the frames are drawn again.</summary>
    public event Action? Changed;
    /// <summary>The scene was removed from the panel.</summary>
    public event Action? Gone;

    public ICommand AddPictureCommand { get; }
    public ICommand AddTextCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ForwardCommand { get; }
    public ICommand BackwardCommand { get; }
    public ICommand FillCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand UndoCommand { get; }

    /// <summary>Why something could not be done, or null.</summary>
    public string? Problem { get => _problem; private set => Set(ref _problem, value); }

    public ArrangePart? Selected
    {
        get => _selected;
        set
        {
            if (_filling || !Set(ref _selected, value)) return;
            _writing = false;
            OnSelected();
            Changed?.Invoke();
        }
    }

    private void OnSelected()
    {
        foreach (var name in new[] { nameof(IsText), nameof(IsExtra), nameof(HasSelection), nameof(CanFill), nameof(Text), nameof(OnCard), nameof(InEveryScene), nameof(SelectedHint) }) OnPropertyChanged(name);
        foreach (var color in Colors) color.IsChosen = IsText && string.Equals(color.Color, Selected!.Source!.Color, StringComparison.OrdinalIgnoreCase);
        CommandManager.InvalidateRequerySuggested();
    }

    public bool HasSelection => Selected is not null;
    public bool IsText => Selected?.IsText == true;
    public bool IsExtra => Selected?.IsExtra == true;
    public bool CanFill => Selected is { Item: not null, IsText: false };
    public string SelectedHint => Selected switch
    {
        null => "Click something in the picture to move it. Pull a corner to change its size.",
        { Item: null } => "New followers and the like appear here, in every scene.",
        { IsCamera: true } => "The camera has this place in every scene.",
        _ => "",
    };

    // ------------------------------------------------------------------ places

    /// <summary>Where something is really seen: the frame goes around the window's picture, not around the bars beside it.</summary>
    public Box BoxOf(ArrangePart part) => part.Item is not { } item ? _studio.Config.Alerts.BoxOn(_studio.Config.Canvas)
        : Stage.SeenAt(item) ?? Scene?.PlacementOf(item) ?? item.Box;

    /// <summary>Remembers how it is now; the next Undo comes back here.</summary>
    internal void Remember()
    {
        if (Scene is not { } scene) return;
        if (_before.Count >= MostSteps)
        {
            var kept = _before.Take(MostSteps / 2).Reverse().ToList();
            _before.Clear();
            foreach (var one in kept) _before.Push(one);
        }
        _before.Push(_studio.Remember(scene));
        _writing = false;
    }

    /// <summary>Moves something while the mouse holds it.</summary>
    internal void Hold(ArrangePart part, Box box) => Place(part, box, save: false);

    /// <summary>The mouse lets go.</summary>
    internal async Task PutDownAsync(ArrangePart part, Box box)
    {
        try
        {
            Place(part, box, save: true);
            // One camera corner for the whole studio.
            if (part.IsCamera) await _studio.SetCameraCornersAsync(box, byHand: true, Scene);
            if (part.IsCamera) _main.Corner.Refresh();
        }
        catch (Exception ex) { Problem = ex.Message; }
        CommandManager.InvalidateRequerySuggested();
    }

    private void Place(ArrangePart part, Box box, bool save)
    {
        if (part.Item is { } item) _studio.PlaceItem(item, box, save);
        else _studio.PlaceAlerts(box, save);
    }

    private void Put(Box box)
    {
        if (Selected is not { } part) return;
        Remember();
        _ = PutDownAsync(part, box);
    }

    /// <summary>Moves the chosen one with the arrow keys.</summary>
    internal void Nudge(double x, double y, bool first)
    {
        if (Selected is not { } part) return;
        if (first) Remember();
        var now = BoxOf(part);
        _ = PutDownAsync(part, Inside(now with { X = now.X + x, Y = now.Y + y }));
    }

    internal Box Inside(Box box) => CameraCornerViewModel.Inside(box, Width, Height);

    /// <summary>Larger or smaller, in the same proportions; the side opposite the pulled one stays.</summary>
    internal Box Stretched(Box from, int gripX, int gripY, double x, double y, bool camera) =>
        CameraCornerViewModel.Stretch(from, gripX, gripY, x, y, from.W / from.H, Width, Height, camera ? CameraCornerViewModel.MinHeight : Smallest);

    /// <summary>
    /// Holds what is moved at the edges and the middle of the picture and of the other things in it, when it is near.
    /// Says where, so that a line can be drawn there.
    /// </summary>
    internal static (Box Box, double? LineX, double? LineY) Snap(Box box, IReadOnlyList<Box> others, double near, double width, double height)
    {
        var picture = new Box(0, 0, width, height);
        var (x, lineX) = Along(box.X, box.W, [(picture.X, picture.W), .. others.Select(o => (o.X, o.W))], near);
        var (y, lineY) = Along(box.Y, box.H, [(picture.Y, picture.H), .. others.Select(o => (o.Y, o.H))], near);
        return (box with { X = x, Y = y }, lineX, lineY);

        static (double At, double? Line) Along(double at, double size, IEnumerable<(double At, double Size)> others, double near)
        {
            (double At, double? Line) best = (at, null);
            foreach (var other in others)
            {
                Try(at, other.At);
                Try(at, other.At + other.Size);
                Try(at + size, other.At);
                Try(at + size, other.At + other.Size);
                Try(at + size / 2, other.At + other.Size / 2);
            }
            return best;

            void Try(double mine, double theirs)
            {
                var away = Math.Abs(theirs - mine);
                if (away > near) return;
                near = away - 0.001; // only a nearer one is better
                best = (at + theirs - mine, theirs);
            }
        }
    }

    internal IReadOnlyList<Box> Others(ArrangePart part) => [.. Parts.Where(p => p != part).Select(BoxOf)];

    // ------------------------------------------------------------------ adding and taking off

    /// <summary>Asks for the file of a picture (tests answer it themselves).</summary>
    internal Func<string?> AskForPicture { get; set; } = AddSceneViewModel.ChooseAPicture;

    private void AddPicture()
    {
        if (Scene is not { } scene || AskForPicture() is not { } file) return;
        Try(() =>
        {
            var picture = PictureFiles.Open(file);
            Remember();
            // A logo's usual place and size: the top right corner, in the free space beside the slides' title.
            var scale = Math.Min(1, Math.Min(Width * 0.2 / picture.PixelWidth, Height * 0.2 / picture.PixelHeight));
            var (w, h) = (Math.Max(Smallest, Math.Round(picture.PixelWidth * scale)), Math.Max(Smallest, Math.Round(picture.PixelHeight * scale)));
            Added(_studio.AddPictureOver(scene, file, Free(new Box(Width - Margin - w, Margin, w, h))));
        });
    }

    /// <summary>The text field is to have the keyboard.</summary>
    public event Action? TextAdded;

    private void AddText()
    {
        if (Scene is not { } scene) return;
        Remember();
        var size = StageText.SizeOf(NewText, onCard: false);
        Added(_studio.AddTextOver(scene, NewText, Free(new Box(Margin, Height - Margin - Math.Ceiling(size.Height), Math.Ceiling(size.Width), Math.Ceiling(size.Height)))));
        TextAdded?.Invoke();
    }

    internal const string NewText = "Your text";

    /// <summary>The windows that can be put over the scene now.</summary>
    public IReadOnlyList<OverWindow> OpenWindows() =>
        [.. FindWindows().Where(w => !WindowGeometry.HidesFromCapture(w.Handle)).Select(w => new OverWindow(FreeShareViewModel.Shorten(w.Title), ProgramOf(w), new AsyncCommand(() => AddWindowAsync(w), e => Problem = e.Message)))];

    internal Func<IReadOnlyList<WindowInfo>> FindWindows { get; set; }

    private static string ProgramOf(WindowInfo w) => w.ClassName == WindowEnumerator.AppFrameClassName ? "" : WindowMatchRule.ProgramName(w.ExeName);

    internal async Task AddWindowAsync(WindowInfo window)
    {
        if (Scene is not { } scene || _busy) return;
        _busy = true;
        try
        {
            Remember();
            // A third of the picture, beside the left edge, for example for the chat.
            var (w, h) = window is { ClientWidth: > 0, ClientHeight: > 0 } ? ((double)window.ClientWidth, (double)window.ClientHeight) : (16, 9);
            var scale = Math.Min(Width / 3 / w, Height * 0.6 / h);
            (w, h) = (Math.Round(w * scale), Math.Round(h * scale));
            Added(await _studio.AddWindowOverAsync(scene, new ScenePart(null, window), Free(new Box(Margin, Margin, w, h))));
        }
        catch (Exception ex)
        {
            _before.TryPop(out _);
            Problem = ex.Message;
        }
        finally { _busy = false; }
    }

    /// <summary>Two new things don't lie exactly on each other.</summary>
    private Box Free(Box box)
    {
        while (Parts.Any(p => p.IsExtra && Math.Abs(p.Item!.Box.X - box.X) < 4 && Math.Abs(p.Item.Box.Y - box.Y) < 4))
            box = box with { X = box.X + (box.X > Width / 2 ? -40 : 40), Y = box.Y + (box.Y > Height / 2 ? -40 : 40) };
        return Inside(box);
    }

    private void Added(SceneItemDefinition item)
    {
        Problem = null;
        Fill();
        Selected = Parts.FirstOrDefault(p => ReferenceEquals(p.Item, item));
    }

    private void Remove()
    {
        if (Scene is not { } scene || Selected is not { IsExtra: true, Item: { } item }) return;
        Remember();
        _studio.RemoveOver(scene, item);
        Selected = null;
    }

    private void Reorder(int by)
    {
        if (Scene is not { } scene || Selected is not { IsExtra: true, Item: { } item }) return;
        Remember();
        _studio.Reorder(scene, item, by);
    }

    private void Reset()
    {
        if (Scene is not { } scene) return;
        Remember();
        _studio.ResetPlaces(scene);
    }

    private void Undo()
    {
        if (!_before.TryPop(out var before)) return;
        _writing = false;
        _studio.GoBackTo(before);
        _main.Corner.Refresh();
        Problem = null;
        OnSelected();
    }

    /// <summary>It lies over every scene, not only this one.</summary>
    public bool InEveryScene
    {
        get => Selected?.Item is { } item && _studio.IsEverywhere(item);
        set
        {
            if (Scene is not { } scene || Selected?.Item is not { } item || value == InEveryScene) return;
            Remember();
            _studio.SetEverywhere(scene, item, value);
            OnPropertyChanged();
        }
    }

    // ------------------------------------------------------------------ text

    public ObservableCollection<TextColorChoice> Colors { get; } = [];

    public string Text
    {
        get => Selected?.Source is { Kind: SourceKind.Text } source ? source.Text ?? "" : "";
        set => ChangeText(value, Selected?.Source?.Color, OnCard, typing: true);
    }

    public bool OnCard
    {
        get => Selected?.Source?.OnCard == true;
        set => ChangeText(Text, Selected?.Source?.Color, value, typing: false);
    }

    private string TextColor { set => ChangeText(Text, value, OnCard, typing: false); }

    private void ChangeText(string text, string? color, bool onCard, bool typing)
    {
        if (Selected is not { IsText: true, Item: { } item, Source: { } source } part || color is null) return;
        if (text == source.Text && color == source.Color && onCard == source.OnCard) return;
        // Everything typed in one go is one step back.
        if (!typing || !_writing) Remember();
        _writing = typing;
        var (before, after) = (StageText.SizeOf(source.Text ?? "", source.OnCard), StageText.SizeOf(text, onCard));
        _studio.ChangeText(item, text, color, onCard, Regrown(BoxOf(part), before, after));
        OnSelected();
    }

    /// <summary>The place of a text that got longer or shorter: letters keep their size, and so does the side it stands at.</summary>
    internal Box Regrown(Box box, Size before, Size after)
    {
        var scale = Math.Min(box.H / before.Height, Math.Min(Width / after.Width, Height / after.Height));
        var (w, h) = (Math.Max(1, Math.Round(after.Width * scale)), Math.Max(1, Math.Round(after.Height * scale)));
        var middle = box.X + box.W / 2 - Width / 2;
        var x = Math.Abs(middle) < 3 ? (Width - w) / 2 : middle > 0 && box.X + box.W > Width * 0.9 ? box.X + box.W - w : box.X;
        var y = box.Y + box.H / 2 > Height / 2 ? box.Y + box.H - h : box.Y;
        return Inside(new Box(x, y, w, h));
    }

    // ------------------------------------------------------------------ the list

    private void OnSceneChanged(string scene) => Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(Note));
    });

    private void OnLayoutChanged()
    {
        if (Scene is null) Gone?.Invoke();
        else Fill();
    }

    private void Fill()
    {
        if (Scene is not { } scene) return;
        var parts = _studio.Arrangeable(scene).Reverse().Select(PartOf).ToList();
        if (_withAlerts) parts.Insert(0, new ArrangePart(null, null, "Alerts", "\uEA8F"));
        if (!parts.SequenceEqual(Parts))
        {
            // After an undo the items are other ones: the same thing stays chosen.
            var chosen = _selected;
            _filling = true;
            Parts.Clear();
            foreach (var part in parts) Parts.Add(part);
            _filling = false;
            _selected = chosen is null ? null : Parts.FirstOrDefault(p => ReferenceEquals(p.Item, chosen.Item)) ?? Parts.FirstOrDefault(p => p.Source is not null && p.Source.Id == chosen.Source?.Id);
            OnPropertyChanged(nameof(Selected));
            OnSelected();
        }
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(WindowTitle));
        Changed?.Invoke();
        CommandManager.InvalidateRequerySuggested();
    }

    private ArrangePart PartOf(SceneItemDefinition item)
    {
        var source = _studio.Config.FindSource(item.SourceId);
        return source?.Kind switch
        {
            SourceKind.Camera => new ArrangePart(item, source, "Camera", "\uE714"),
            SourceKind.Text => new ArrangePart(item, source, string.IsNullOrWhiteSpace(source.Text) ? "Text" : FreeShareViewModel.Shorten(source.Text.ReplaceLineEndings(" ")), "\uE8D2"),
            SourceKind.Picture => new ArrangePart(item, source, source.DisplayName, "\uE8B9"),
            _ => new ArrangePart(item, source, source?.DisplayName ?? item.SourceId, "\uE737"),
        };
    }

    /// <summary>The window is closed: what was taken off again is forgotten for good.</summary>
    public void Close()
    {
        _studio.LayoutChanged -= OnLayoutChanged;
        _studio.ProgramSceneChanged -= OnSceneChanged;
        Stage.Close();
        _studio.FinishArranging();
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException) { Problem = ex.Message; }
    }
}
