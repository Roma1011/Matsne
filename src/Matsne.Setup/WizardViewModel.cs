using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Matsne.Setup;

public enum WizardPage { Welcome, Options, Progress, Done, Problem, Remove, Removed }

public sealed class WizardStep(int number, string title) : ObservableObject
{
    private bool _isCurrent;
    private bool _isDone;
    public int Number { get; } = number;
    public string Title { get; } = title;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    public bool IsDone { get => _isDone; set => Set(ref _isDone, value); }
}

/// <summary>
/// The Setup wizard: Welcome → Location → Install → Finish, or with /uninstall: Remove → Removing → Finish.
/// The work itself is done by <see cref="SetupEngine"/>.
/// </summary>
public sealed class WizardViewModel : ObservableObject
{
    private readonly SetupArguments _args;
    private readonly Payload? _payload;
    private readonly InstalledApp? _installed;
    private readonly CameraChoice _camera;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private WizardPage _page;
    private string _folder;
    private string? _folderError;
    private bool _startMenu = true;
    private bool _desktop = true;
    private bool _launch = true;
    private string? _cameraProblem;
    private bool _isWorking;
    private double _progress;
    private string _problemText = "";
    private bool _isAppRunning;
    private string _doneText = "";
    private string? _backup;

    public WizardViewModel(SetupArguments args, Payload? payload)
    {
        _args = args;
        _payload = payload;
        _installed = SetupEngine.FindInstalled();
        IsUninstallMode = args.Uninstall;
        _camera = new CameraChoice(args.NoRegister ? null : VirtualCameraPicture.FindFolder());
        _folder = args.Uninstall
            ? args.UninstallFolder() ?? Product.DefaultFolder
            : args.Folder ?? _installed?.UpdateFolder ?? Product.DefaultFolder;
        _startMenu = !args.NoStartMenu;
        _desktop = !args.NoDesktop;
        _launch = !args.NoRun;

        string[] titles = IsUninstallMode ? ["Confirm", "Remove", "Finish"] : ["Welcome", "Location", "Install", "Finish"];
        for (var i = 0; i < titles.Length; i++) Steps.Add(new WizardStep(i + 1, titles[i]));

        BackCommand = new RelayCommand(() => Page = WizardPage.Welcome, () => Page == WizardPage.Options);
        PrimaryCommand = new RelayCommand(Primary, () => !IsWorking && (Page != WizardPage.Welcome || CanInstall));
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(), () => !IsWorking);
        BrowseCommand = new RelayCommand(Browse, () => !IsWorking);
        Page = IsUninstallMode ? WizardPage.Remove : WizardPage.Welcome;
    }

    public event Action? CloseRequested;

    public bool IsUninstallMode { get; }
    public ObservableCollection<WizardStep> Steps { get; } = [];
    public ObservableCollection<string> Log { get; } = [];
    public IReadOnlyList<string> WhatsNew => _installed is null ? [] : Product.NewsSince(_installed.Version);

    public ICommand BackCommand { get; }
    public ICommand PrimaryCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand BrowseCommand { get; }

    public string WindowTitle => IsUninstallMode ? "Remove Matsne" : $"Matsne {Product.Version} Setup";
    public string ModeTitle => IsUninstallMode ? "Remove" : "Setup";
    public string VersionText => $"Version {Product.Version}";

    public WizardPage Page
    {
        get => _page;
        private set
        {
            _page = value;
            OnPropertyChanged();
            foreach (var name in new[]
                     {
                         nameof(IsWelcomePage), nameof(IsOptionsPage), nameof(IsProgressPage), nameof(IsDonePage), nameof(IsProblemPage),
                         nameof(IsRemovePage), nameof(IsRemovedPage), nameof(Heading), nameof(Intro), nameof(PrimaryText),
                         nameof(ShowBack), nameof(ShowCancel), nameof(CancelText), nameof(WindowsWillAsk),
                     })
                OnPropertyChanged(name);
            var current = IsUninstallMode
                ? value switch { WizardPage.Remove => 0, WizardPage.Removed => 2, _ => 1 }
                : value switch { WizardPage.Welcome => 0, WizardPage.Options => 1, WizardPage.Done => 3, _ => 2 };
            var finished = value is WizardPage.Done or WizardPage.Removed;
            for (var i = 0; i < Steps.Count; i++)
            {
                Steps[i].IsCurrent = i == current && !finished;
                Steps[i].IsDone = i < current || finished;
            }
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // ------------------------------------------------------------------ pages and their texts

    public bool IsWelcomePage => Page == WizardPage.Welcome;
    public bool IsOptionsPage => Page == WizardPage.Options;
    public bool IsProgressPage => Page == WizardPage.Progress;
    public bool IsDonePage => Page == WizardPage.Done;
    public bool IsProblemPage => Page == WizardPage.Problem;
    public bool IsRemovePage => Page == WizardPage.Remove;
    public bool IsRemovedPage => Page == WizardPage.Removed;

    /// <summary>An older (or the same) Matsne is installed: Setup updates it.</summary>
    public bool IsUpdate => _installed is not null;
    public bool ShowWhatsNew => WhatsNew.Count > 0;

    public string Heading => Page switch
    {
        WizardPage.Welcome => _installed is { Old: { } old } ? $"{old.Name} is now Matsne" : IsUpdate ? "Update Matsne" : "Install Matsne",
        WizardPage.Options => "Choose where to install",
        WizardPage.Progress => IsUninstallMode ? "Removing Matsne…" : "Installing Matsne…",
        WizardPage.Done => HasBackup ? "Matsne is updated" : "Matsne is installed",
        WizardPage.Problem => IsAppRunning ? "Close Matsne first" : IsUninstallMode ? "Matsne could not be removed" : "Setup could not finish",
        WizardPage.Remove => "Remove Matsne",
        _ => "Matsne was removed",
    };

    public string Intro => Page switch
    {
        WizardPage.Welcome =>
            "Switch your scenes with one click or a hotkey, show your camera and draw on any window, " +
            "while viewers see one clean 1920×1080 picture: never your desktop, notifications or other tabs. No OBS needed.",
        WizardPage.Options => "Matsne is installed for your Windows account only. It needs no administrator rights.",
        WizardPage.Progress => "This takes a few seconds.",
        WizardPage.Done => _doneText,
        WizardPage.Problem => IsAppRunning
            ? "Its files can't be replaced while it is open. Nothing was changed."
            : "Nothing else was changed. Fix what is described below, then try again.",
        WizardPage.Remove => $"Matsne {SetupEngine.VersionOf(Folder)} will be removed from {Folder}.",
        _ => "Your settings are kept: install Matsne again and it carries on where you left off." +
             (HasCameraProblem ? $" OBS's camera still shows Matsne's bird: {CameraProblem} Installing OBS again brings its own picture back." : ""),
    };

    /// <summary>What Setup is about to do, shown on the Welcome page.</summary>
    public string WelcomeText
    {
        get
        {
            if (SetupEngine.WindowsProblem is { } windows) return windows;
            if (_payload is null || !_payload.HasApp)
                return "This copy of Setup contains no program files (it was built without them). Download Setup again.";
            if (_installed is null)
                return $"Setup installs Matsne {Product.Version}. It builds the viewers' picture itself, so nothing else is needed. " +
                       "When it first starts, its setup guide helps you choose your screen and camera.";
            var where = $"in {_installed.Folder}";
            if (_installed.Old is not null)
                return $"{_installed.Name} {_installed.Version} is installed {where}. Setup replaces it with Matsne {Product.Version}: the same program with a new name.";
            if (_installed.Version == Product.Version)
                return $"Matsne {Product.Version} is already installed {where}. Setup copies its files again (a repair).";
            return $"Matsne {_installed.Version} is installed {where}. Setup updates it to {Product.Version}.";
        }
    }

    public string KeepText => _installed is null
        ? $"Nothing else on this computer is changed{CameraException}."
        : $"Your settings, hotkeys and windows stay as they are, and OBS is not changed{CameraException}. " +
          "The current version is copied to a backup folder first.";

    private string CameraException => OffersCameraPicture ? ", except the picture of OBS's camera if you choose so on the next page" : "";

    // ------------------------------------------------------------------ options

    public bool CanInstall => _payload is { HasApp: true } && SetupEngine.WindowsProblem is null;

    public string Folder
    {
        get => _folder;
        set
        {
            if (Set(ref _folder, value)) FolderError = null;
        }
    }

    public string? FolderError
    {
        get => _folderError;
        private set
        {
            if (Set(ref _folderError, value)) OnPropertyChanged(nameof(HasFolderError));
        }
    }

    public bool HasFolderError => FolderError is not null;

    public string SpaceText
    {
        get
        {
            if (_payload is null) return "";
            return $"Space needed: about {Math.Ceiling(_payload.TotalBytes / 1_000_000.0):0} MB.";
        }
    }

    public bool StartMenu { get => _startMenu; set => Set(ref _startMenu, value); }
    public bool Desktop { get => _desktop; set => Set(ref _desktop, value); }
    public bool Launch { get => _launch; set => Set(ref _launch, value); }

    /// <summary>OBS's camera is on this computer.</summary>
    public bool OffersCameraPicture => !IsUninstallMode && _camera.Folder is not null;
    /// <summary>OBS's camera has Matsne's picture, which goes together with Matsne.</summary>
    public bool RestoresCameraPicture => IsUninstallMode && _camera.WantsMatsne;
    public bool CameraPictureWanted
    {
        get => _camera.WantsMatsne;
        set
        {
            _camera.WantsMatsne = value;
            foreach (var name in new[] { nameof(CameraPictureWanted), nameof(WindowsWillAsk), nameof(CameraDoneText), nameof(CameraProblemTitle) }) OnPropertyChanged(name);
        }
    }

    public bool IsWorking
    {
        get => _isWorking;
        private set
        {
            if (Set(ref _isWorking, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>0 to 100.</summary>
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    public string ProblemText { get => _problemText; private set => Set(ref _problemText, value); }
    public bool IsAppRunning { get => _isAppRunning; private set => Set(ref _isAppRunning, value); }

    public string? Backup
    {
        get => _backup;
        private set
        {
            if (Set(ref _backup, value)) OnPropertyChanged(nameof(HasBackup));
        }
    }

    public bool HasBackup => Backup is not null;

    /// <summary>Why OBS's camera still has its earlier picture.</summary>
    public string? CameraProblem
    {
        get => _cameraProblem;
        private set
        {
            Set(ref _cameraProblem, value);
            foreach (var name in new[] { nameof(HasCameraProblem), nameof(IsCameraPictureDone) }) OnPropertyChanged(name);
        }
    }

    public bool HasCameraProblem => CameraProblem is not null;
    public string CameraProblemTitle => $"OBS's camera still shows {(CameraPictureWanted ? "OBS's logo" : "Matsne's bird")}:";
    public bool IsCameraPictureDone => _camera.Change is not null && !HasCameraProblem;
    public string CameraDoneText => (CameraPictureWanted ? "OBS's camera shows Matsne's bird while OBS is closed." : "OBS's camera shows OBS's logo again.") +
                                    " If a meeting still shows the old picture, restart the browser.";

    public string ShortcutText =>
        (StartMenu, Desktop) switch
        {
            (true, true) => "Start it from the Start menu or the desktop: Matsne.",
            (true, false) => "Start it from the Start menu: Matsne.",
            (false, true) => "Start it from the desktop: Matsne.",
            _ => $"Start it from {Path.Combine(Folder, Product.ExeName)}.",
        };

    public string NextStepText => HasBackup
        ? (_installed is { Old: { } old } ? $"If {old.Name} was pinned to the taskbar, pin Matsne there again. AI programs such as Claude find Matsne after you restart them. " : "") +
          "Your settings are kept. Matsne now builds the viewers' picture itself: OBS is not needed (Settings can switch back to OBS). " +
          "Click Open audience view and share that window in Google Meet."
        : "When it first starts, its setup guide walks you through your screens and your camera.";

    public bool IsLiveDrawRunning => SetupEngine.IsLiveDrawRunning();

    // ------------------------------------------------------------------ buttons

    public string PrimaryText => Page switch
    {
        WizardPage.Welcome => "Next",
        WizardPage.Options => "Install",
        WizardPage.Progress => IsUninstallMode ? "Removing…" : "Installing…",
        WizardPage.Done or WizardPage.Removed => "Finish",
        WizardPage.Problem => "Try again",
        _ => "Remove",
    };

    /// <summary>After this button Windows asks for permission, for the picture of OBS's camera.</summary>
    public bool WindowsWillAsk => Page switch
    {
        WizardPage.Options => _camera.Change is not null,
        WizardPage.Remove => RestoresCameraPicture,
        _ => false,
    };

    public bool ShowBack => Page == WizardPage.Options;
    public bool ShowCancel => Page is WizardPage.Welcome or WizardPage.Options or WizardPage.Problem or WizardPage.Remove;
    public string CancelText => Page == WizardPage.Problem ? "Close" : "Cancel";

    private void Primary()
    {
        switch (Page)
        {
            case WizardPage.Welcome:
                Page = WizardPage.Options;
                break;
            case WizardPage.Options:
            case WizardPage.Problem when !IsUninstallMode:
                _ = InstallAsync();
                break;
            case WizardPage.Remove:
            case WizardPage.Problem:
                _ = UninstallAsync();
                break;
            case WizardPage.Done:
                if (Launch) TryLaunch();
                CloseRequested?.Invoke();
                break;
            case WizardPage.Removed:
                CloseRequested?.Invoke();
                break;
        }
    }

    // ------------------------------------------------------------------ installing and removing

    private async Task InstallAsync()
    {
        FolderError = SetupEngine.CheckFolder(Folder);
        if (FolderError is not null)
        {
            Page = WizardPage.Options;
            return;
        }
        var options = new InstallOptions
        {
            Folder = Folder.Trim(),
            StartMenuShortcut = StartMenu,
            DesktopShortcut = Desktop,
            Register = !_args.NoRegister,
            // A folder given on the command line is an installation beside the one that is there.
            Previous = _args.Folder is null ? _installed : null,
            VirtualCameraFolder = _camera.Folder,
            CameraPicture = _camera.Change,
        };
        var outcome = await RunAsync(() => SetupEngine.Install(options, _payload!, Report, p => _dispatcher.BeginInvoke(() => Progress = p * 100)));
        Backup = outcome.Backup;
        CameraProblem = outcome.CameraProblem;
        if (outcome.Result == SetupResult.Done)
        {
            _doneText = outcome.Message;
            OnPropertyChanged(nameof(ShortcutText));
            OnPropertyChanged(nameof(NextStepText));
            OnPropertyChanged(nameof(IsLiveDrawRunning));
            Page = WizardPage.Done;
        }
        else ShowProblem(outcome);
    }

    private async Task UninstallAsync()
    {
        var options = new InstallOptions { VirtualCameraFolder = _camera.Folder };
        var outcome = await RunAsync(() => SetupEngine.Uninstall(Folder, options, unregister: !_args.NoRegister, report: Report));
        CameraProblem = outcome.CameraProblem;
        if (outcome.Result == SetupResult.Done) Page = WizardPage.Removed;
        else ShowProblem(outcome);
    }

    private async Task<SetupOutcome> RunAsync(Func<SetupOutcome> work)
    {
        Log.Clear();
        Progress = 0;
        IsAppRunning = false;
        IsWorking = true;
        Page = WizardPage.Progress;
        try
        {
            return await Task.Run(work);
        }
        catch (Exception ex)
        {
            return new SetupOutcome(SetupResult.Failed, ex.Message);
        }
        finally
        {
            IsWorking = false;
        }
    }

    private void ShowProblem(SetupOutcome outcome)
    {
        IsAppRunning = outcome.Result == SetupResult.AppRunning;
        ProblemText = outcome.Message;
        Page = WizardPage.Problem;
    }

    private void Report(string line) => _dispatcher.BeginInvoke(() => Log.Add(line));

    // ------------------------------------------------------------------ small helpers

    private void Browse()
    {
        string? parent = null;
        try { parent = Path.GetDirectoryName(Folder.Trim().TrimEnd('\\')); }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException) { /* what is typed there is no path */ }
        var owner = Application.Current?.MainWindow is { } window ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
        if (FolderDialog.Show(owner, "Choose where to install Matsne", parent) is not { } chosen) return;
        // Like other installers: a folder picked to install "into" gets its own Matsne folder.
        if (!File.Exists(Path.Combine(chosen, Product.ExeName))
            && !Path.GetFileName(chosen.TrimEnd('\\')).Equals("Matsne", StringComparison.OrdinalIgnoreCase))
            chosen = Path.Combine(chosen, "Matsne");
        Folder = chosen;
    }

    private void TryLaunch()
    {
        try
        {
            SetupEngine.Launch(Path.GetFullPath(Folder.Trim()));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            // Installed; it can be started from the Start menu.
        }
    }
}
