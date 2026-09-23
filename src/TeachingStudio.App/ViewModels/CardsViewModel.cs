using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Text;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The On screen tab: an exercise timer, a message, a link with its QR code, and a student picked at random. Students
/// see them over the live picture; the teacher's own screen stays as it is. They need the built-in engine.
/// </summary>
public sealed class CardsViewModel : ObservableObject
{
    private static readonly int[] TimerLengths = [1, 3, 5, 10, 15];

    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly StageCompositor _picture;
    private readonly LessonJournal _journal;
    private readonly NamePicker _picker;
    private readonly DispatcherTimer _clock = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _roll = new(DispatcherPriority.Normal);
    private readonly Random _random = new();

    private DateTime _timerEnds;
    private TimeSpan _timerLeft, _timerLength;
    private bool _timerOn, _timerPaused, _toldOver;
    private string _timerTime = "", _timerMinutes;
    private string? _shownMessage, _shownLink, _shownName, _nextName;
    private int _rollsLeft;
    private string _message, _link, _hotkey = "";
    private bool _editsNames;

    public CardsViewModel(MainViewModel main, StageCompositor picture, LessonJournal journal, Random? random = null)
    {
        _main = main;
        _studio = main.Studio;
        _picture = picture;
        _journal = journal;
        _picker = new NamePicker(random);
        Settings.TimerMinutes = Math.Clamp(Settings.TimerMinutes, 1, 180);
        _timerMinutes = Settings.TimerMinutes.ToString();
        _message = Settings.Message;
        _link = Settings.Link;

        foreach (var minutes in TimerLengths)
            Lengths.Add(new ToolChoice(minutes.ToString(), minutes, new RelayCommand(() => ChooseLength(minutes))));
        MarkLengths();

        ToggleTimerCommand = new RelayCommand(ToggleTimer, () => CanShow);
        PauseTimerCommand = new RelayCommand(PauseTimer, () => _timerOn && !IsTimerOver);
        AddMinuteCommand = new RelayCommand(() => AddTime(TimeSpan.FromMinutes(1)), () => _timerOn);
        ToggleLargeCommand = new RelayCommand(() => IsLarge = !IsLarge);
        ShowMessageCommand = new RelayCommand(ShowMessage, () => CanShow && Message.Trim().Length > 0 && Message.Trim() != _shownMessage);
        HideMessageCommand = new RelayCommand(HideMessage, () => _shownMessage is not null);
        ShowLinkCommand = new RelayCommand(ShowLink, () => CanShow && Link.Trim().Length > 0 && AsAddress(Link) != _shownLink);
        HideLinkCommand = new RelayCommand(HideLink, () => _shownLink is not null);
        PasteLinkCommand = new RelayCommand(PasteLink);
        PickCommand = new RelayCommand(Pick, () => CanShow && Names.Count > 0 && _rollsLeft == 0);
        HideNameCommand = new RelayCommand(HideName, () => _shownName is not null);
        StartOverCommand = new RelayCommand(() =>
        {
            _picker.StartOver();
            OnPropertyChanged(nameof(NamesText));
        });
        EditNamesCommand = new RelayCommand(() => EditsNames = !EditsNames);

        _clock.Tick += (_, _) => ShowTimer();
        _roll.Tick += (_, _) => Roll();
    }

    private CardSettings Settings => _studio.Config.Cards;
    private StudentTexts Texts => _studio.Config.StudentTexts;
    public bool CanShow => _picture.IsRunning;

    /// <summary>Something is over the picture now.</summary>
    public bool AnyShown => _timerOn || _shownMessage is not null || _shownLink is not null || _shownName is not null;

    // ------------------------------------------------------------------ timer

    public ObservableCollection<ToolChoice> Lengths { get; } = [];
    public ICommand ToggleTimerCommand { get; }
    public ICommand PauseTimerCommand { get; }
    public ICommand AddMinuteCommand { get; }
    public ICommand ToggleLargeCommand { get; }

    public bool IsTimerOn => _timerOn;
    public bool IsTimerPaused => _timerPaused;
    public bool IsTimerOver => _timerOn && TimerLeft <= TimeSpan.Zero;
    public string TimerTime => _timerOn ? _timerTime : "";
    public string TimerButton => _timerOn ? "Stop timer" : "Start timer";
    public string PauseText => _timerPaused ? "Go on" : "Pause";
    public string Hotkey { get => _hotkey; set { if (Set(ref _hotkey, value)) OnPropertyChanged(nameof(TimerToolTip)); } }
    public string TimerToolTip => "Students see the time that is left. Your own screen stays as it is." + (Hotkey.Length == 0 ? "" : $" Hotkey: {Hotkey}.");

    /// <summary>As text, so that anything typed is accepted and what is no number is put right.</summary>
    public string TimerMinutes
    {
        get => _timerMinutes;
        set
        {
            if (int.TryParse(value, out var minutes))
            {
                Settings.TimerMinutes = Math.Clamp(minutes, 1, 180);
                Save();
            }
            _timerMinutes = Settings.TimerMinutes.ToString();
            OnPropertyChanged();
            MarkLengths();
        }
    }

    public bool IsLarge
    {
        get => Settings.TimerLarge;
        set
        {
            if (Settings.TimerLarge == value) return;
            Settings.TimerLarge = value;
            Save();
            OnPropertyChanged();
            if (_timerOn) ShowTimer();
        }
    }

    private TimeSpan TimerLeft => _timerPaused ? _timerLeft : _timerEnds - DateTime.Now;

    private void ChooseLength(int minutes)
    {
        TimerMinutes = minutes.ToString();
        if (_timerOn) StartTimer();
    }

    private void MarkLengths()
    {
        foreach (var length in Lengths) length.IsActive = (int)length.Value == Settings.TimerMinutes;
    }

    public void ToggleTimer()
    {
        if (_timerOn) StopTimer();
        else StartTimer();
    }

    private void StartTimer()
    {
        if (!CanShow) return;
        _timerLength = TimeSpan.FromMinutes(Settings.TimerMinutes);
        _timerEnds = DateTime.Now + _timerLength;
        _timerOn = true;
        _timerPaused = _toldOver = false;
        _clock.Start();
        ShowTimer();
        Changed();
        _main.Log($"Timer: {Settings.TimerMinutes} min. Students see it over the picture.", LogLevel.Success);
    }

    public void StopTimer()
    {
        if (!_timerOn) return;
        _timerOn = _timerPaused = false;
        _clock.Stop();
        _picture.ShowTimer(null);
        Changed();
    }

    private void PauseTimer()
    {
        if (_timerPaused) _timerEnds = DateTime.Now + _timerLeft;
        else _timerLeft = TimerLeft;
        _timerPaused = !_timerPaused;
        ShowTimer();
        Changed();
    }

    private void AddTime(TimeSpan more)
    {
        var left = TimerLeft;
        left = (left < TimeSpan.Zero ? TimeSpan.Zero : left) + more;
        if (_timerPaused) _timerLeft = left;
        else _timerEnds = DateTime.Now + left;
        if (left > _timerLength) _timerLength = left;
        _toldOver = false;
        ShowTimer();
        Changed();
    }

    private void ShowTimer()
    {
        var left = TimerLeft;
        var over = left <= TimeSpan.Zero;
        // Rounded up, so five minutes start at 05:00 and 00:00 means it is over.
        var seconds = over ? 0 : (int)Math.Ceiling(left.TotalSeconds);
        _timerTime = $"{seconds / 60:00}:{seconds % 60:00}";
        _picture.ShowTimer(new TimerCard(_timerTime, over ? Texts.TimerOver : Texts.TimerTitle,
            Math.Round(seconds / Math.Max(1, _timerLength.TotalSeconds), 3), IsLarge, seconds <= 10));
        OnPropertyChanged(nameof(TimerTime));
        if (!over || _toldOver) return;
        _toldOver = true;
        Changed();
        _main.Log("The timer is over. Students see that the time is up until you stop it.", LogLevel.Warning);
    }

    // ------------------------------------------------------------------ message

    public string Message { get => _message; set { if (Set(ref _message, value)) { Settings.Message = value; MessageChanged(); } } }
    public bool IsMessageShown => _shownMessage is not null;
    public string MessageButton => _shownMessage is null ? "Show" : "Update";
    public ICommand ShowMessageCommand { get; }
    public ICommand HideMessageCommand { get; }

    private void MessageChanged()
    {
        OnPropertyChanged(nameof(IsMessageShown));
        OnPropertyChanged(nameof(MessageButton));
        OnPropertyChanged(nameof(AnyShown));
        CommandManager.InvalidateRequerySuggested();
    }

    private void ShowMessage()
    {
        _shownMessage = Message.Trim();
        _picture.ShowMessage(_shownMessage);
        _journal.Add(JournalKind.Message, _shownMessage, DateTime.Now);
        Save();
        MessageChanged();
        _main.Log("Students see your message.", LogLevel.Success);
    }

    private void HideMessage()
    {
        _shownMessage = null;
        _picture.ShowMessage(null);
        MessageChanged();
    }

    // ------------------------------------------------------------------ link

    public string Link { get => _link; set { if (Set(ref _link, value)) { Settings.Link = value; LinkChanged(); } } }
    public bool IsLinkShown => _shownLink is not null;
    public string LinkButton => _shownLink is null ? "Show" : "Update";
    public ICommand ShowLinkCommand { get; }
    public ICommand HideLinkCommand { get; }
    public ICommand PasteLinkCommand { get; }

    /// <summary>The code students would scan; null while there is no link, or it is too long.</summary>
    public Geometry? LinkCode => QrCode.TryMake(AsAddress(Link)) is { } code ? QrPicture.Geometry(code, 84.0 / code.Size) : null;
    public string? LinkProblem => AsAddress(Link).Length > 0 && LinkCode is null ? "This is too long for a QR code. Students would see only the text." : null;

    /// <summary>What a phone opens: "meet.google.com/abc" gets the https:// people leave out.</summary>
    internal static string AsAddress(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Contains("://") || text.Any(char.IsWhiteSpace) || text.Contains('@')) return text;
        var host = text.Split('/', '?', '#')[0];
        return host.Contains('.') && !host.StartsWith('.') && !host.EndsWith('.') ? "https://" + text : text;
    }

    private void LinkChanged()
    {
        foreach (var name in new[] { nameof(IsLinkShown), nameof(LinkButton), nameof(LinkCode), nameof(LinkProblem), nameof(AnyShown) }) OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }

    private void PasteLink()
    {
        try
        {
            if (Clipboard.ContainsText()) Link = Clipboard.GetText().Trim();
        }
        catch (COMException)
        {
            _main.Log("The clipboard is in use by another program. Try again.", LogLevel.Warning);
        }
    }

    private void ShowLink()
    {
        _shownLink = AsAddress(Link);
        _picture.ShowLink(_shownLink, Texts.LinkTitle);
        _journal.Add(JournalKind.Link, _shownLink, DateTime.Now);
        Save();
        LinkChanged();
        _main.Log("Students see the link and its QR code.", LogLevel.Success);
    }

    private void HideLink()
    {
        _shownLink = null;
        _picture.ShowLink(null, "");
        LinkChanged();
    }

    // ------------------------------------------------------------------ names

    public IReadOnlyList<string> Names => Settings.Names;
    public ICommand PickCommand { get; }
    public ICommand HideNameCommand { get; }
    public ICommand StartOverCommand { get; }
    public ICommand EditNamesCommand { get; }
    public bool EditsNames { get => _editsNames; private set => Set(ref _editsNames, value); }
    public bool IsNameShown => _shownName is not null;
    public string PickedName => _rollsLeft > 0 ? "" : _shownName ?? "";

    /// <summary>The list as it is typed: one name per line.</summary>
    public string NamesInput
    {
        get => string.Join(Environment.NewLine, Settings.Names);
        set
        {
            Settings.Names = NamePicker.ParseNames(value);
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(NamesText));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public string NamesText => Names.Count == 0
        ? "Enter the names of the group once; they stay on this computer."
        : _picker.Left(Names) is var left && left == Names.Count ? $"{Names.Count} names. Everyone gets a turn before anyone gets a second one."
        : left == 0 ? "Everyone had a turn. The next pick starts a new round."
        : $"{left} of {Names.Count} still to come in this round.";

    private void Pick()
    {
        _nextName = _picker.Pick(Names);
        if (_nextName is null) return;
        // A short run through the names, slower and slower; with one or two there is nothing to run through.
        _rollsLeft = Names.Count > 2 ? 16 : 1;
        Roll();
    }

    private void Roll()
    {
        _roll.Stop();
        _rollsLeft--;
        if (_rollsLeft > 0)
        {
            var others = Names.Where(n => n != _shownName).ToList();
            _shownName = others[_random.Next(others.Count)];
            _picture.ShowName(_shownName, Texts.PickTitle);
            _roll.Interval = TimeSpan.FromMilliseconds(45 + Math.Pow(16 - _rollsLeft, 2) * 1.1);
            _roll.Start();
            NameChanged();
            return;
        }
        _rollsLeft = 0;
        _shownName = _nextName;
        _picture.ShowName(_shownName, Texts.PickTitle);
        NameChanged();
        _main.Log("A student is picked. Everyone sees the name.", LogLevel.Success); // the log is a file: no names in it
    }

    private void HideName()
    {
        _roll.Stop();
        _rollsLeft = 0;
        _shownName = null;
        _picture.ShowName(null, "");
        NameChanged();
    }

    private void NameChanged()
    {
        foreach (var name in new[] { nameof(IsNameShown), nameof(PickedName), nameof(NamesText), nameof(AnyShown) }) OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }

    // ------------------------------------------------------------------ all of them

    /// <summary>The engine stopped, or everything is cleared at once.</summary>
    public void HideAll()
    {
        StopTimer();
        if (_shownMessage is not null) HideMessage();
        if (_shownLink is not null) HideLink();
        if (_shownName is not null) HideName();
    }

    /// <summary>The camera moved to another corner, or the students' language changed.</summary>
    public void ShowAgain()
    {
        if (_shownLink is not null) _picture.ShowLink(_shownLink, Texts.LinkTitle);
        if (_shownName is not null && _rollsLeft == 0) _picture.ShowName(_shownName, Texts.PickTitle);
        if (_timerOn) ShowTimer();
    }

    private void Changed()
    {
        foreach (var name in new[]
                 {
                     nameof(CanShow), nameof(IsTimerOn), nameof(IsTimerPaused), nameof(IsTimerOver), nameof(TimerTime), nameof(TimerButton), nameof(PauseText), nameof(AnyShown),
                 })
            OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }

    private void Save()
    {
        try { _studio.SaveConfig(); } catch (IOException) { /* remembered next time something is saved */ }
    }
}
