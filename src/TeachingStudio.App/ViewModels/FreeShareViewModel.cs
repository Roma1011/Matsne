using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The Free share button under the scenes: choose any open window, and viewers see that window alone. While another scene
/// is live, the window stays at hand and comes back with one click.
/// </summary>
public sealed class FreeShareViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private SharedWindowState? _told;

    public FreeShareViewModel(MainViewModel main, SceneTileViewModel tile)
    {
        _main = main;
        _studio = main.Studio;
        Tile = tile;
        ChooseCommand = new RelayCommand(() => ChooseRequested?.Invoke(), () => _main.IsStudioReady);
        ShowAgainCommand = new AsyncCommand(() => _main.ShowSceneAsync(StudioDefaults.ShareScene), _main.OnError, () => _main.IsStudioReady && CanShowAgain);
        StopCommand = new AsyncCommand(_main.StopSharingAsync, _main.OnError, () => _main.IsStudioReady && CanStop);
    }

    /// <summary>The list of windows should open.</summary>
    public event Action? ChooseRequested;

    /// <summary>The scene's camera switch, hotkey and live state.</summary>
    public SceneTileViewModel Tile { get; internal set; }

    /// <summary>Opens the list of windows.</summary>
    public ICommand ChooseCommand { get; }
    /// <summary>Puts the window chosen last back on air.</summary>
    public ICommand ShowAgainCommand { get; }
    /// <summary>Forgets the window; viewers are back at the scene before.</summary>
    public ICommand StopCommand { get; }

    /// <summary>Viewers see the shared window's scene now.</summary>
    public bool IsLive => Tile.IsLive;
    public bool CanShowAgain => _studio.IsSharing && !IsLive;
    public bool CanStop => _studio.Shared is not null && (IsLive || _studio.IsSharing);

    private string WindowName => $"“{Shorten(_studio.Shared?.Title ?? "")}”";

    /// <summary>What happens now, in one line.</summary>
    public string StatusText => _studio.Shared is null
        ? IsLive ? "No window is shared: viewers see an empty background." : "Choose any open window, such as Calculator. Viewers see only that window."
        : _studio.SharedState switch
        {
            SharedWindowState.Closed when IsLive => $"{WindowName} was closed. Viewers see an empty background now.",
            SharedWindowState.Closed => "Choose any open window, such as Calculator. Viewers see only that window.",
            SharedWindowState.VideoCall => $"{WindowName} shows the video call now, so viewers do not see it.",
            SharedWindowState.Hidden => $"{WindowName} is not on the screen now, so viewers do not see it.",
            SharedWindowState.Minimized when IsLive => $"{WindowName} is minimized: viewers see its last picture. Restore it.",
            _ => IsLive ? $"Viewers see only {WindowName}." : $"{WindowName} is ready. Viewers do not see it now.",
        };

    /// <summary>Viewers do not see what the teacher may think they see.</summary>
    public bool IsWarning => IsLive && _studio.SharedState is not SharedWindowState.Visible;

    /// <summary>Re-reads everything after a look at the windows or a scene switch, and tells once when the window closed.</summary>
    internal void Refresh()
    {
        foreach (var name in new[] { nameof(Tile), nameof(IsLive), nameof(CanShowAgain), nameof(CanStop), nameof(StatusText), nameof(IsWarning) })
            OnPropertyChanged(name);
        var state = _studio.SharedState;
        if (state == _told) return;
        _told = state;
        if (state is SharedWindowState.Closed)
            _main.Log(IsLive
                ? $"Free share: {WindowName} was closed. Viewers see an empty background; choose another window or a scene."
                : $"Free share: {WindowName} was closed and is forgotten.", IsLive ? LogLevel.Warning : LogLevel.Info);
        else if (state is SharedWindowState.VideoCall)
            _main.Log($"Free share: {WindowName} shows the video call now, so viewers do not see it.", LogLevel.Warning);
        CommandManager.InvalidateRequerySuggested();
    }

    internal static string Shorten(string title) => title.Length <= 60 ? title : title[..59].TrimEnd() + "…";
}

/// <summary>The list of open windows that Free share opens: pick one, and viewers see it alone.</summary>
public sealed class SharePickerViewModel : ObservableObject
{
    /// <summary>Pixels of the small pictures (twice their size on the screen, for scaled displays).</summary>
    private const int PictureWidth = 480, PictureHeight = 270;

    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly CancellationTokenSource _closed = new();
    private readonly Func<IReadOnlyList<WindowInfo>> _open;
    private ShareCandidateViewModel? _selected;
    private string? _problem;
    private bool _sharing;

    /// <param name="main">The control panel.</param>
    /// <param name="open">The windows to choose from; all that can be shared when left out.</param>
    public SharePickerViewModel(MainViewModel main, Func<IReadOnlyList<WindowInfo>>? open = null)
    {
        _main = main;
        _studio = main.Studio;
        _open = open ?? _studio.Windows.GetShareableWindows;
        ShareCommand = new AsyncCommand(ShareAsync, ShowProblem, () => Selected is { CanShare: true } && !_sharing && _main.IsStudioReady);
        RefreshCommand = new RelayCommand(() => Refresh(newPictures: true));
        _timer.Tick += (_, _) => Refresh(newPictures: false);
        Refresh(newPictures: false);
        Selected = Windows.FirstOrDefault(w => w.IsShared);
        _timer.Start();
    }

    public ObservableCollection<ShareCandidateViewModel> Windows { get; } = [];
    public bool IsEmpty => Windows.Count == 0;

    public ShareCandidateViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            Problem = null;
            OnPropertyChanged(nameof(Hint));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>What to know about the chosen window before viewers see it.</summary>
    public string Hint => Selected?.Hint ?? "Choose a window.";

    /// <summary>Why the window could not be shared, or null.</summary>
    public string? Problem { get => _problem; private set => Set(ref _problem, value); }

    public ICommand ShareCommand { get; }
    public ICommand RefreshCommand { get; }

    /// <summary>The window is on air; the list can close.</summary>
    public event Action? Shared;

    /// <summary>The list was closed: no more looking for windows.</summary>
    public void Close()
    {
        _timer.Stop();
        _closed.Cancel();
    }

    /// <summary>
    /// Adds windows that were opened and removes closed ones. The others keep their place, so nothing moves under the mouse.
    /// </summary>
    private void Refresh(bool newPictures)
    {
        var open = _open();
        for (var i = Windows.Count - 1; i >= 0; i--)
        {
            var row = Windows[i];
            if (open.FirstOrDefault(w => w.Handle == row.Window.Handle && w.ProcessId == row.Window.ProcessId) is { } now) row.Update(now, IsShared(now));
            else Windows.RemoveAt(i);
        }
        foreach (var window in open.Where(w => Windows.All(row => row.Window.Handle != w.Handle)))
        {
            var row = new ShareCandidateViewModel(window, IsShared(window));
            Windows.Add(row);
            _ = row.LoadAsync(_studio.Windows.GetExePath(window.ProcessId), PictureWidth, PictureHeight, _closed.Token);
        }
        if (newPictures)
            foreach (var row in Windows) _ = row.TakePictureAsync(PictureWidth, PictureHeight, _closed.Token);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Hint));
    }

    private bool IsShared(WindowInfo window) => _studio.IsSharing && _studio.Shared!.Handle == window.Handle;

    private async Task ShareAsync()
    {
        if (Selected is not { } chosen) return;
        Problem = null;
        _sharing = true;
        try
        {
            await _main.ShareWindowAsync(chosen.Window);
        }
        finally
        {
            _sharing = false;
        }
        Shared?.Invoke();
    }

    private void ShowProblem(Exception problem)
    {
        _main.Log(problem.Message, LogLevel.Warning);
        // First the list: a window that is gone leaves it, and that clears the choice along with the message.
        Refresh(newPictures: false);
        Problem = problem.Message;
    }
}

/// <summary>One open window in the list of Free share.</summary>
public sealed class ShareCandidateViewModel(WindowInfo window, bool isShared) : ObservableObject
{
    private static readonly string[] Browsers =
        ["msedge.exe", "chrome.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe"];

    /// <summary>A program with tabs: more than the page of now can get into the picture.</summary>
    internal static bool IsBrowser(string exeName) => Browsers.Contains(exeName, StringComparer.OrdinalIgnoreCase);
    internal const string BrowserHint = "Viewers see every tab you open in this window, and its address bar.";

    private WindowInfo _window = window;
    private bool _isShared = isShared;
    private ImageSource? _picture;
    private ImageSource? _icon;
    private string _program = System.IO.Path.GetFileNameWithoutExtension(window.ExeName);
    private bool _hidesFromCapture = WindowGeometry.HidesFromCapture(window.Handle);
    private bool _takingPicture;

    public WindowInfo Window => _window;
    /// <summary>The heading this row is listed under in the choice of Split Screen.</summary>
    public string Group => "Open windows";
    public string Title => _window.Title;
    /// <summary>The program's name, for example "Google Chrome".</summary>
    public string Program { get => _program; private set => Set(ref _program, value); }
    public ImageSource? Picture { get => _picture; private set { if (Set(ref _picture, value)) OnPropertyChanged(nameof(Placeholder)); } }
    public ImageSource? Icon { get => _icon; private set => Set(ref _icon, value); }
    /// <summary>This is the window Free share has now.</summary>
    public bool IsShared { get => _isShared; private set => Set(ref _isShared, value); }
    public bool CanShare => !_hidesFromCapture;

    /// <summary>Shown where the picture would be.</summary>
    public string? Placeholder => Picture is not null ? null : _hidesFromCapture ? "Can't be shared" : _window.IsMinimized ? "Minimized" : "…";

    public string Hint => _hidesFromCapture ? "This program hides its window from every screen capture: viewers would see only black."
        : _window.IsMinimized ? "This window is minimized. It is restored when you share it."
        : IsBrowser(_window.ExeName) ? BrowserHint
        : "Viewers see this window alone, also while other windows cover it.";

    public void Update(WindowInfo now, bool isShared)
    {
        var before = _window;
        _window = now;
        IsShared = isShared;
        var hides = WindowGeometry.HidesFromCapture(now.Handle);
        if (before.Title != now.Title) OnPropertyChanged(nameof(Title));
        if (before.IsMinimized == now.IsMinimized && hides == _hidesFromCapture) return;
        _hidesFromCapture = hides;
        OnPropertyChanged(nameof(CanShare));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(Hint));
        if (Picture is null) _ = TakePictureAsync(480, 270, CancellationToken.None);
    }

    internal async Task LoadAsync(string exePath, int width, int height, CancellationToken cancel)
    {
        var window = _window;
        var picture = TakePictureAsync(width, height, cancel);
        Program = await Task.Run(() => WindowPictures.ProgramName(window, exePath));
        Icon = await WindowPictures.IconOfAsync(window.Handle, exePath);
        await picture;
    }

    internal async Task TakePictureAsync(int width, int height, CancellationToken cancel)
    {
        if (_takingPicture || _hidesFromCapture || _window.IsMinimized) return;
        _takingPicture = true;
        try
        {
            if (await WindowPictures.TakeAsync(_window.Handle, width, height, cancel) is { } picture) Picture = picture;
        }
        catch (OperationCanceledException)
        {
            // The list was closed.
        }
        finally
        {
            _takingPicture = false;
        }
    }
}
