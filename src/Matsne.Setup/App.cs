using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;

namespace Matsne.Setup;

/// <summary>
/// Command line:
/// <list type="bullet">
/// <item><c>/uninstall</c> removes Matsne (Installed apps runs the copy in the install folder this way).</item>
/// <item><c>/silent</c> installs or removes without a window; exit code 0 done, 2 Matsne is open, 1 failed.</item>
/// <item><c>/dir=&lt;folder&gt;</c> installs into (or removes from) that folder.</item>
/// <item><c>/camerapicture=matsne</c> or <c>=original</c> only changes what OBS's camera shows while OBS is closed; needs administrator rights.</item>
/// <item><c>/nostartmenu</c>, <c>/nodesktop</c>, <c>/norun</c>, <c>/noregister</c> leave out a shortcut, starting the app, or the Installed apps entry.</item>
/// </list>
/// </summary>
public sealed class SetupArguments
{
    public bool Uninstall { get; private init; }
    public bool Silent { get; private init; }
    public string? Folder { get; private init; }
    public bool NoStartMenu { get; private init; }
    public bool NoDesktop { get; private init; }
    public bool NoRun { get; private init; }
    public bool NoRegister { get; private init; }
    public CameraPicture? CameraPicture { get; private init; }

    public static SetupArguments Parse(IEnumerable<string> args)
    {
        var list = args.Select(a => a.Trim()).ToList();
        bool Has(string flag) => list.Any(a => a.Equals("/" + flag, StringComparison.OrdinalIgnoreCase) || a.Equals("--" + flag, StringComparison.OrdinalIgnoreCase));
        string? Value(string name) => list.FirstOrDefault(a => a.StartsWith($"/{name}=", StringComparison.OrdinalIgnoreCase))?[(name.Length + 2)..].Trim('"');
        var dir = Value("dir");
        return new SetupArguments
        {
            Uninstall = Has("uninstall"),
            Silent = Has("silent"),
            Folder = string.IsNullOrWhiteSpace(dir) ? null : dir,
            NoStartMenu = Has("nostartmenu"),
            NoDesktop = Has("nodesktop"),
            NoRun = Has("norun"),
            NoRegister = Has("noregister"),
            CameraPicture = Value("camerapicture")?.ToLowerInvariant() switch { "matsne" => Setup.CameraPicture.Matsne, "original" => Setup.CameraPicture.Original, _ => null },
        };
    }

    /// <summary>The folder to remove: given, else the folder this uninstaller sits in, else the installed one.</summary>
    public string? UninstallFolder()
    {
        if (Folder is not null) return Folder;
        var own = Path.GetDirectoryName(Environment.ProcessPath);
        if (own is not null && File.Exists(Path.Combine(own, Product.ExeName))) return own;
        return SetupEngine.FindInstalled()?.Folder;
    }
}

public sealed class App : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        var arguments = SetupArguments.Parse(args);
        if (arguments.CameraPicture is { } picture) return ChangePicture(picture);
        if (arguments.Silent) return RunSilent(arguments);

        var app = new App { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/MatsneSetup;component/SetupTheme.xaml") });
        var window = new WizardWindow(new WizardViewModel(arguments, Payload.OpenEmbedded()));
        app.MainWindow = window;
        window.Show();
        return app.Run();
    }

    private static int ChangePicture(CameraPicture picture) =>
        VirtualCameraPicture.FindFolder() is { } folder && VirtualCameraPicture.Change(picture, folder, mayAsk: false) is null ? 0 : 1;

    private static int RunSilent(SetupArguments args)
    {
        SetupOutcome outcome;
        if (args.Uninstall)
        {
            var folder = args.UninstallFolder();
            if (folder is null) return 1;
            var options = new InstallOptions { VirtualCameraFolder = args.NoRegister ? null : VirtualCameraPicture.FindFolder(), MayAsk = false };
            outcome = SetupEngine.Uninstall(folder, options, unregister: !args.NoRegister);
        }
        else
        {
            using var payload = Payload.OpenEmbedded();
            if (payload is null) return 1;
            var installed = SetupEngine.FindInstalled();
            var options = new InstallOptions
            {
                Folder = args.Folder ?? installed?.UpdateFolder ?? Product.DefaultFolder,
                // A folder given on the command line is an installation beside the one that is there.
                Previous = args.Folder is null ? installed : null,
                StartMenuShortcut = !args.NoStartMenu,
                DesktopShortcut = !args.NoDesktop,
                Register = !args.NoRegister,
            };
            outcome = SetupEngine.Install(options, payload);
            if (outcome.Result == SetupResult.Done && !args.NoRun) SetupEngine.Launch(Path.GetFullPath(options.Folder));
        }
        return outcome.Result switch { SetupResult.Done => 0, SetupResult.AppRunning => 2, _ => 1 };
    }
}

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) => execute();
}
