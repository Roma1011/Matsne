using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// Opens when Split Screen is clicked: choose what the left and the right half show. Each half shows one of the
/// studio's sources (the slides, the code editor, …) or any one open window, such as a second VSCodium window.
/// </summary>
public sealed class SplitPickerViewModel : ObservableObject
{
    /// <summary>Pixels of the small pictures (twice their size on the screen, for scaled displays).</summary>
    private const int PictureWidth = 240, PictureHeight = 135;

    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly CancellationTokenSource _closed = new();
    private readonly Func<IReadOnlyList<WindowInfo>> _open;
    private object? _left;
    private object? _right;
    private string? _problem;
    private bool _showing;

    /// <param name="main">The control panel.</param>
    /// <param name="open">The windows to choose from; all that can be shown when left out.</param>
    public SplitPickerViewModel(MainViewModel main, Func<IReadOnlyList<WindowInfo>>? open = null)
    {
        _main = main;
        _studio = main.Studio;
        _open = open ?? _studio.Windows.GetShareableWindows;
        ShowCommand = new AsyncCommand(ShowAsync, ShowProblem, () => CanShow && !_showing && _main.IsStudioReady);
        SwapCommand = new RelayCommand(() => (Left, Right) = (Right, Left));
        RefreshCommand = new RelayCommand(() => Refresh(newPictures: true));
        _timer.Tick += (_, _) => Refresh(newPictures: false);

        foreach (var source in _studio.Config.Sources.Where(IsChoosable))
            Choices.Add(new SplitSourceChoice(source, _studio.LastStatuses.FirstOrDefault(s => s.SourceId == source.Id)));
        Refresh(newPictures: false);
        if (_studio.SplitSources() is var (left, right))
        {
            Left = Find(left);
            Right = Find(right);
        }
        _timer.Start();
    }

    /// <summary>The studio's sources first, then every open window.</summary>
    public ObservableCollection<object> Choices { get; } = [];

    /// <summary>What the left half shows: a <see cref="SplitSourceChoice"/> or a <see cref="ShareCandidateViewModel"/>.</summary>
    public object? Left { get => _left; set => Choose(ref _left, value); }
    public object? Right { get => _right; set => Choose(ref _right, value); }

    public string LeftName => NameOf(Left);
    public string RightName => NameOf(Right);

    /// <summary>Why the halves could not be shown, or null.</summary>
    public string? Problem { get => _problem; private set => Set(ref _problem, value); }

    /// <summary>What to know about the choice before students see it.</summary>
    public string Hint
    {
        get
        {
            if (Left is null || Right is null) return "Choose what each half shows.";
            if (ReferenceEquals(Left, Right)) return "Choose two different ones: the same can't be on both halves.";
            var windows = new[] { Left, Right }.OfType<ShareCandidateViewModel>().ToList();
            if (windows.FirstOrDefault(w => !w.CanShare) is { } hidden) return $"“{FreeShareViewModel.Shorten(hidden.Title)}”: {hidden.Hint}";
            var warning = windows.Select(w => w.Hint).FirstOrDefault(h => !h.StartsWith("Students see this window alone", StringComparison.Ordinal));
            return warning ?? "Students see these two side by side, and nothing else: not your desktop or notifications.";
        }
    }

    public bool CanShow => Left is not null && Right is not null && !ReferenceEquals(Left, Right) &&
                           new[] { Left, Right }.OfType<ShareCandidateViewModel>().All(w => w.CanShare);

    public ICommand ShowCommand { get; }
    public ICommand SwapCommand { get; }
    public ICommand RefreshCommand { get; }

    /// <summary>Split Screen is on air; the window can close.</summary>
    public event Action? Shown;

    /// <summary>The window was closed: no more looking for windows.</summary>
    public void Close()
    {
        _timer.Stop();
        _closed.Cancel();
    }

    /// <summary>Window sources that follow their own rule; not the drawing layer, and not the windows chosen with a click.</summary>
    private static bool IsChoosable(SourceDefinition s) =>
        s.Kind == SourceKind.Window && s.Adapter != SourceAdapter.ScreenOverlay && !StudioDefaults.IsPinned(s.Id);

    private object? Find(string sourceId)
    {
        if (!StudioDefaults.IsSplitWindow(sourceId))
            return Choices.OfType<SplitSourceChoice>().FirstOrDefault(c => c.Id == sourceId);
        var chosen = _studio.SplitWindowOf(sourceId);
        return chosen is null ? null : Choices.OfType<ShareCandidateViewModel>().FirstOrDefault(w => w.Window.Handle == chosen.Handle);
    }

    private void Choose(ref object? field, object? value)
    {
        if (!Set(ref field, value)) return;
        Problem = null;
        foreach (var name in new[] { nameof(LeftName), nameof(RightName), nameof(Hint), nameof(CanShow) }) OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }

    private static string NameOf(object? choice) => choice switch
    {
        SplitSourceChoice s => s.Name,
        ShareCandidateViewModel w => FreeShareViewModel.Shorten(w.Title),
        _ => "nothing chosen yet",
    };

    /// <summary>
    /// Adds windows that were opened and removes closed ones. The others keep their place, so nothing moves under the mouse.
    /// </summary>
    private void Refresh(bool newPictures)
    {
        var open = _open();
        for (var i = Choices.Count - 1; i >= 0; i--)
        {
            if (Choices[i] is not ShareCandidateViewModel row) continue;
            if (open.FirstOrDefault(w => w.Handle == row.Window.Handle && w.ProcessId == row.Window.ProcessId) is { } now) row.Update(now, isShared: false);
            else
            {
                Choices.RemoveAt(i);
                if (ReferenceEquals(Left, row)) Left = null;
                if (ReferenceEquals(Right, row)) Right = null;
            }
        }
        foreach (var window in open.Where(w => Choices.OfType<ShareCandidateViewModel>().All(row => row.Window.Handle != w.Handle)))
        {
            var row = new ShareCandidateViewModel(window, isShared: false);
            Choices.Add(row);
            _ = row.LoadAsync(_studio.Windows.GetExePath(window.ProcessId), PictureWidth, PictureHeight, _closed.Token);
        }
        foreach (var source in Choices.OfType<SplitSourceChoice>())
            source.Update(_studio.LastStatuses.FirstOrDefault(s => s.SourceId == source.Id));
        if (newPictures)
            foreach (var row in Choices.OfType<ShareCandidateViewModel>()) _ = row.TakePictureAsync(PictureWidth, PictureHeight, _closed.Token);
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(CanShow));
    }

    private static StudioController.SplitChoice ChoiceOf(object choice) => choice switch
    {
        SplitSourceChoice s => new StudioController.SplitChoice(s.Id, null),
        ShareCandidateViewModel w => new StudioController.SplitChoice(null, w.Window),
        _ => throw new InvalidOperationException("Choose what each half shows."),
    };

    private async Task ShowAsync()
    {
        if (Left is not { } left || Right is not { } right) return;
        Problem = null;
        _showing = true;
        try
        {
            await _main.ShowSplitAsync(ChoiceOf(left), ChoiceOf(right));
        }
        finally
        {
            _showing = false;
        }
        Shown?.Invoke();
    }

    private void ShowProblem(Exception problem)
    {
        _main.Log(problem.Message, LogLevel.Warning);
        // First the list: a window that is gone leaves it, and that clears the choice along with the message.
        Refresh(newPictures: false);
        Problem = problem.Message;
    }
}

/// <summary>One of the studio's own sources in the choice of Split Screen, such as the slides.</summary>
public sealed class SplitSourceChoice : ObservableObject
{
    private string _detail = "";
    private bool _isMissing;

    public SplitSourceChoice(SourceDefinition source, SourceStatus? status)
    {
        Id = source.Id;
        Name = source.DisplayName;
        Icon = source.Adapter == SourceAdapter.PowerPointSlideShow ? "\uE786"
            : source.Id switch
            {
                StudioDefaults.Code => "\uE943",
                StudioDefaults.Database => "\uE8F1",
                StudioDefaults.Browser => "\uE774",
                _ => "\uE740",
            };
        Update(status);
    }

    public string Id { get; }
    public string Name { get; }
    /// <summary>A Segoe Fluent Icons glyph.</summary>
    public string Icon { get; }
    /// <summary>The heading this row is listed under.</summary>
    public string Group => "Studio sources (they follow their program)";
    /// <summary>Which window it shows now, or why none.</summary>
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    /// <summary>It shows no window now.</summary>
    public bool IsMissing { get => _isMissing; private set => Set(ref _isMissing, value); }

    internal void Update(SourceStatus? status)
    {
        Detail = status?.Detail ?? "";
        IsMissing = status is not null && status.State is not (SourceState.Live or SourceState.Warning);
    }
}
