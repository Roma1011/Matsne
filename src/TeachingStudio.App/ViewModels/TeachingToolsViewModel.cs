using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The Teaching tools card: zoom, the circle around the mouse, spotlight, pressed keys, whiteboard and break. They
/// change only what students see (<see cref="StageCompositor"/>), so they need the built-in engine.
/// </summary>
public sealed class TeachingToolsViewModel : ObservableObject, IDisposable
{
    private static readonly double[] ZoomLevels = [1.5, 2, 3];
    private static readonly int[] BreakLengths = [5, 10, 15];

    private readonly StudioController _studio;
    private readonly StageCompositor _picture;
    private readonly InkOverlayWindow _layer;
    private readonly InkToolbarViewModel _ink;
    private readonly Action<string, LogLevel> _log;
    private readonly KeyMonitor _keyMonitor = new();
    private readonly DispatcherTimer _breakTimer;
    private WhiteboardWindow? _board;
    /// <summary>Where on the drawing layer the board was when the ink of each of its pages was last placed.</summary>
    private readonly Dictionary<InkPage, System.Windows.Rect> _boardOnLayer = [];
    /// <summary>The page of the whiteboard that is open, from 0, and how many there are.</summary>
    private int _boardPage, _boardPages = 1;
    private DateTime _breakEnds;
    private bool _penBeforeBoard, _inkVisibleBeforeBoard = true;
    private string _breakCountdown = "";
    private string _zoomHotkey = "", _spotlightHotkey = "", _whiteboardHotkey = "", _breakHotkey = "";

    public TeachingToolsViewModel(StudioController studio, StageCompositor picture, InkOverlayWindow layer, InkToolbarViewModel ink, Action<string, LogLevel> log)
    {
        _studio = studio;
        _picture = picture;
        _layer = layer;
        _ink = ink;
        _log = log;

        foreach (var level in ZoomLevels)
            Levels.Add(new ToolChoice(level.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "×", level, new RelayCommand(() => ChooseZoom(level))));
        foreach (var minutes in BreakLengths)
            Breaks.Add(new ToolChoice($"{minutes} min", minutes, new RelayCommand(() => ChooseBreak(minutes))));
        if (!ZoomLevels.Contains(Settings.ZoomLevel)) Settings.ZoomLevel = 2;
        if (!BreakLengths.Contains(Settings.BreakMinutes)) Settings.BreakMinutes = 10;

        ToggleZoomCommand = new RelayCommand(() => IsZoomed = !IsZoomed);
        TogglePointerCommand = new RelayCommand(() => ShowPointer = !ShowPointer);
        ToggleSpotlightCommand = new RelayCommand(() => Spotlight = !Spotlight);
        ToggleKeysCommand = new RelayCommand(() => ShowKeys = !ShowKeys);
        ToggleWhiteboardCommand = new RelayCommand(() => IsWhiteboard = !IsWhiteboard);
        ToggleBreakCommand = new RelayCommand(() => IsBreak = !IsBreak);

        _keyMonitor.Pressed += OnKeysPressed;
        _layer.IsDrawnOn = (window, x, y) => IsWhiteboard && _board is { } b && window == b.Handle && b.BoardOnScreen is { } area && area.Contains((x, y));
        _ink.TypingChanged += KeepBoardInFront;
        _breakTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };
        _breakTimer.Tick += (_, _) => CountDown();
        MarkChoices();
    }

    private TeachingToolsSettings Settings => _studio.Config.Tools;

    public ObservableCollection<ToolChoice> Levels { get; } = [];
    public ObservableCollection<ToolChoice> Breaks { get; } = [];

    public ICommand ToggleZoomCommand { get; }
    public ICommand TogglePointerCommand { get; }
    public ICommand ToggleSpotlightCommand { get; }
    public ICommand ToggleKeysCommand { get; }
    public ICommand ToggleWhiteboardCommand { get; }
    public ICommand ToggleBreakCommand { get; }

    /// <summary>Students see the whiteboard or the break screen instead of the live scene, or see the scene again.</summary>
    public event Action? CoverChanged;

    public StageCover Cover => _picture.Cover;
    /// <summary>What covers the live scene, as the preview's caption says it; null when nothing does.</summary>
    public string? CoverName => Cover switch { StageCover.Whiteboard => "Whiteboard", StageCover.Break => "Break", _ => null };

    /// <summary>A hotkey of Teaching Studio itself is not shown to the students as a pressed key.</summary>
    public Func<HotkeyGesture, bool> IsOwnHotkey { get; set; } = _ => false;

    // ------------------------------------------------------------------ zoom, mouse, keys

    public bool IsZoomed
    {
        get => _picture.Zoom > 1;
        set
        {
            if (IsZoomed == value || (value && !_picture.IsRunning)) return;
            _picture.Zoom = value ? Settings.ZoomLevel : 1;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public bool Spotlight
    {
        get => _picture.Spotlight;
        set
        {
            if (_picture.Spotlight == value || (value && !_picture.IsRunning)) return;
            _picture.Spotlight = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public bool ShowPointer
    {
        get => _picture.ShowPointer;
        set
        {
            if (_picture.ShowPointer == value) return;
            _picture.ShowPointer = value;
            Settings.ShowPointer = value;
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public bool ShowKeys
    {
        get => _keyMonitor.IsRunning;
        set
        {
            if (ShowKeys == value) return;
            if (!value) _keyMonitor.Stop();
            else if (_keyMonitor.Start() is { } problem) _log(problem, LogLevel.Warning);
            Settings.ShowKeys = ShowKeys;
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private void OnKeysPressed(IReadOnlyList<string> keys, HotkeyGesture gesture)
    {
        // Only what is pressed in a window students see: not in Meet, a chat, or Teaching Studio itself.
        if (IsOwnHotkey(gesture) || !_picture.IsShown(GetForegroundWindow())) return;
        _picture.ShowKeys(keys);
    }

    private void ChooseZoom(double level)
    {
        Settings.ZoomLevel = level;
        Save();
        MarkChoices();
        if (IsZoomed) _picture.Zoom = level;
        else IsZoomed = true;
        OnPropertyChanged(nameof(StatusText));
    }

    // ------------------------------------------------------------------ whiteboard

    public bool IsWhiteboard
    {
        get => Cover == StageCover.Whiteboard;
        set
        {
            if (value) ShowWhiteboard();
            else if (IsWhiteboard) SetCover(StageCover.None);
        }
    }

    private void ShowWhiteboard()
    {
        if (IsWhiteboard || !_picture.IsRunning) return;
        if (IsBreak)
        {
            // It would end the break, and with it switch the camera on.
            _log("The break is still on. End it first, then open the whiteboard.", LogLevel.Warning);
            OnPropertyChanged(nameof(IsWhiteboard));
            return;
        }
        _layer.EndText(); // a text on the slides is finished before the board lies over them
        if (_board is null)
        {
            _board = new WhiteboardWindow();
            _board.Dismissed += () => IsWhiteboard = false;
            _board.ClearRequested += _layer.Clear;
            _board.BoardMoved += FollowBoard;
            _board.PaperChosen += dark =>
            {
                Settings.DarkWhiteboard = dark;
                Save();
                SetPaper();
            };
            _board.PatternChosen += pattern =>
            {
                Settings.BoardPattern = pattern;
                Save();
                SetPaper();
            };
            _board.PageTurned += by => TurnBoard(_boardPage + by);
            _board.SetPages(_boardPage, _boardPages);
        }
        SetPaper();
        _board.Open(_studio.LiveWindowOnScreen());
        _penBeforeBoard = _ink.IsDrawing;
        _inkVisibleBeforeBoard = _ink.IsInkVisible;
        SetCover(StageCover.Whiteboard);
        FollowBoard();
        _ink.IsDrawing = true;
        _log("Whiteboard: students see the board instead of the scene. A scene's button or the whiteboard key brings the scene back.", LogLevel.Success);
    }

    /// <summary>
    /// When a text is finished, the keyboard goes back to the window that had it (PowerPoint), which comes to the
    /// front with it and would cover the board.
    /// </summary>
    private async void KeepBoardInFront()
    {
        if (!IsWhiteboard || _ink.IsTyping) return;
        _board?.BringToFront();
        await Task.Delay(150); // the other program may take a moment to come forward
        if (IsWhiteboard && !_ink.IsTyping) _board?.BringToFront();
    }

    /// <summary>The ink lies on the screen, not in the window: it is moved along with the board.</summary>
    private void FollowBoard()
    {
        if (!IsWhiteboard || _board?.BoardOnScreen is not { Width: > 0 } area || _layer.ScreenToInk(area) is not { } now) return;
        if (_boardOnLayer.TryGetValue(_layer.Page, out var before) && before != now)
        {
            // One pixel of size is rounding. The old size is kept, so that a slow resize adds up instead of getting lost.
            if (Math.Abs(now.Width - before.Width) < 1.5) now = new System.Windows.Rect(now.TopLeft, before.Size);
            _layer.MoveInk(before, now);
        }
        _boardOnLayer[_layer.Page] = now;
    }

    private const int MaxBoardPages = 30;
    /// <summary>
    /// Another page of the whiteboard; the one after the last is a new, empty one. Every page keeps its ink and its undo
    /// until Teaching Studio is closed.
    /// </summary>
    public void TurnBoard(int page)
    {
        if (!IsWhiteboard || page < 0 || page >= MaxBoardPages) return;
        // An empty last page is not followed by another empty one.
        if (page >= _boardPages && !_layer.HasInk)
        {
            _log("This page is still empty. Draw on it before you open another one.", LogLevel.Info);
            return;
        }
        _boardPage = page;
        _boardPages = Math.Max(_boardPages, page + 1);
        _layer.Page = BoardInk;
        FollowBoard(); // the board may have been moved while another page was open
        _board?.SetPages(_boardPage, _boardPages);
    }

    private InkPage BoardInk => InkPage.Whiteboard + _boardPage;
    private void SetPaper()
    {
        if (_board is null) return;
        _board.SetPaper(Settings.DarkWhiteboard, Settings.BoardPattern);
        _picture.SetWhiteboard(_board, BoardPaper.Brush(Settings.DarkWhiteboard, Settings.BoardPattern, 1));
    }

    // ------------------------------------------------------------------ break

    public bool IsBreak
    {
        get => Cover == StageCover.Break;
        set
        {
            if (value) StartBreak();
            else if (IsBreak)
            {
                SetCover(StageCover.None);
                _log("Break ended: students see the live scene again.", LogLevel.Success);
            }
        }
    }

    /// <param name="minutes">How long, when a lesson plan says so; otherwise as chosen beside the Break button.</param>
    public void StartBreak(int? minutes = null)
    {
        if (IsBreak || !_picture.IsRunning) return;
        _breakEnds = DateTime.Now.AddMinutes(Settings.BreakMinutes);
        if (IsBreak)
        {
            if (minutes is null) return;
            _breakEnds = DateTime.Now.AddMinutes(minutes.Value);
            CountDown();
            return;
        }
        _breakEnds = DateTime.Now.AddMinutes(minutes ?? Settings.BreakMinutes);
        CountDown();
        SetCover(StageCover.Break);
        _log($"Break until {_breakEnds:HH:mm}: students see only the countdown, and the camera is off. Mute your microphone in Meet yourself.", LogLevel.Success);
    }

    private void ChooseBreak(int minutes)
    {
        Settings.BreakMinutes = minutes;
        Save();
        MarkChoices();
        if (!IsBreak) return;
        _breakEnds = DateTime.Now.AddMinutes(minutes);
        CountDown();
    }

    private void CountDown()
    {
        var left = _breakEnds - DateTime.Now;
        var over = left <= TimeSpan.Zero;
        // Rounded up, so a new 10-minute break starts at 10:00 and 00:00 means it is over.
        var seconds = over ? 0 : (int)Math.Ceiling(left.TotalSeconds);
        var time = $"{seconds / 60:00}:{seconds % 60:00}";
        _picture.SetBreak(Settings.BreakTitle, time,
            over ? Settings.BreakOver : Settings.BreakNote.Replace("{time}", _breakEnds.ToString("HH:mm"), StringComparison.OrdinalIgnoreCase));
        if (_breakCountdown == time) return;
        _breakCountdown = time;
        OnPropertyChanged(nameof(BreakText));
        OnPropertyChanged(nameof(BreakTime));
        OnPropertyChanged(nameof(StatusText));
    }

    public string BreakText => IsBreak ? $"End break, {_breakCountdown}" : "Break";
    /// <summary>The time left of the break, "" without one.</summary>
    public string BreakTime => IsBreak ? _breakCountdown : "";

    // ------------------------------------------------------------------ what students see instead of the scene

    /// <summary>
    /// A scene was chosen: the whiteboard or the break ends. Another scene than before starts unzoomed and fully lit,
    /// because the zoomed place and the light belong to what was on before.
    /// </summary>
    public void ShowScene(bool changed)
    {
        SetCover(StageCover.None);
        if (changed) ResetView();
    }

    private void ResetView()
    {
        _picture.ResetView();
        OnPropertyChanged(nameof(IsZoomed));
        OnPropertyChanged(nameof(Spotlight));
        OnPropertyChanged(nameof(StatusText));
    }

    private void SetCover(StageCover cover)
    {
        var before = Cover;
        if (before == cover) return;
        if (before == StageCover.Whiteboard)
        {
            _board?.Hide();
            _layer.Page = InkPage.Screen;
            _ink.LeaveText();
            _ink.IsDrawing = _ink.IsDrawing && _penBeforeBoard; // switched off on the board: it stays off
            _ink.IsInkVisible = _inkVisibleBeforeBoard; // ink hidden before stays hidden
        }
        ResetView();
        if (cover == StageCover.Whiteboard) _layer.Page = BoardInk;
        if (cover == StageCover.Break) _ink.IsDrawing = false;
        _picture.Cover = cover;
        _studio.CameraPaused = cover == StageCover.Break;
        if (cover == StageCover.Break) _breakTimer.Start();
        else _breakTimer.Stop();
        foreach (var name in new[] { nameof(IsWhiteboard), nameof(IsBreak), nameof(BreakText), nameof(BreakTime), nameof(StatusText) }) OnPropertyChanged(name);
        CoverChanged?.Invoke();
    }

    // ------------------------------------------------------------------ engine

    /// <summary>The built-in engine runs: the circle around the mouse and the pressed keys come back as they were.</summary>
    public void Start()
    {
        _picture.ShowPointer = Settings.ShowPointer;
        if (Settings.ShowKeys && _keyMonitor.Start() is { } problem) _log(problem, LogLevel.Warning);
        Refresh();
    }

    /// <summary>Everything off (OBS takes over, or Teaching Studio ends); the choices stay remembered.</summary>
    public void Stop()
    {
        SetCover(StageCover.None);
        _keyMonitor.Stop();
        _picture.ResetTools();
        Refresh();
    }

    private void Refresh()
    {
        foreach (var name in new[] { nameof(IsZoomed), nameof(ShowPointer), nameof(Spotlight), nameof(ShowKeys), nameof(IsWhiteboard), nameof(IsBreak), nameof(BreakText), nameof(StatusText) })
            OnPropertyChanged(name);
    }

    public void Dispose()
    {
        _breakTimer.Stop();
        _keyMonitor.Dispose();
        _board?.CloseForGood();
        _board = null;
    }

    // ------------------------------------------------------------------ texts

    public string ZoomHotkey { get => _zoomHotkey; set { if (Set(ref _zoomHotkey, value)) HotkeyChanged(nameof(ZoomToolTip)); } }
    public string SpotlightHotkey { get => _spotlightHotkey; set { if (Set(ref _spotlightHotkey, value)) HotkeyChanged(nameof(SpotlightToolTip)); } }
    public string WhiteboardHotkey { get => _whiteboardHotkey; set { if (Set(ref _whiteboardHotkey, value)) HotkeyChanged(nameof(WhiteboardToolTip)); } }
    public string BreakHotkey { get => _breakHotkey; set { if (Set(ref _breakHotkey, value)) HotkeyChanged(nameof(BreakToolTip)); } }

    private void HotkeyChanged(string toolTip)
    {
        OnPropertyChanged(toolTip);
        OnPropertyChanged(nameof(StatusText));
    }

    private static string Key(string hotkey) => hotkey.Length == 0 ? "" : $" Hotkey: {hotkey}.";

    public string ZoomToolTip => "Enlarge the students' picture around your mouse. It follows the mouse; your own screen stays as it is." + Key(ZoomHotkey);
    public string PointerToolTip => "Students see a circle around your mouse and a ring for every click (orange: left, blue: right).";
    public string SpotlightToolTip => "Darken everything but the place around your mouse for the students." + Key(SpotlightHotkey);
    public string KeysToolTip => "Students see the key combinations you press in the windows they see (Ctrl+S, F5). Plain typing is never shown.";
    public string WhiteboardToolTip => "Show an empty board to draw on instead of the scene. What you drew on it is kept for the next time." + Key(WhiteboardHotkey);
    public string BreakToolTip => "Show a countdown instead of the scene and switch the camera off. Change its texts in Settings." + Key(BreakHotkey);

    public string StatusText
    {
        get
        {
            if (IsBreak) return "Break: students see only the countdown. Your camera is off; mute your microphone in Meet yourself.";
            var on = new List<string>();
            if (IsWhiteboard) on.Add("the whiteboard");
            if (IsZoomed) on.Add($"the picture enlarged {Levels.First(l => l.IsActive).Text}");
            if (Spotlight) on.Add("the spotlight");
            if (ShowPointer) on.Add("a circle around your mouse");
            if (ShowKeys) on.Add("your key combinations");
            if (on.Count > 0) return "Students see " + string.Join(", ", on) + ". Your own screen stays as it is.";
            var keys = new[] { ("zoom", ZoomHotkey), ("spotlight", SpotlightHotkey), ("whiteboard", WhiteboardHotkey), ("break", BreakHotkey) }
                .Where(k => k.Item2.Length > 0).Select(k => $"{k.Item2} {k.Item1}").ToList();
            return "Only the students' picture changes, not your screen." + (keys.Count == 0 ? "" : " " + string.Join(" · ", keys) + ".");
        }
    }

    private void MarkChoices()
    {
        foreach (var level in Levels) level.IsActive = level.Value == Settings.ZoomLevel;
        foreach (var length in Breaks) length.IsActive = length.Value == Settings.BreakMinutes;
    }

    private void Save()
    {
        try { _studio.SaveConfig(); } catch (IOException) { /* remembered next time something is saved */ }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
}

/// <summary>One of a few values next to a tool (zoom levels, break lengths).</summary>
public sealed class ToolChoice(string text, double value, ICommand selectCommand) : ObservableObject
{
    private bool _isActive;
    public string Text { get; } = text;
    public double Value { get; } = value;
    public ICommand SelectCommand { get; } = selectCommand;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
}
