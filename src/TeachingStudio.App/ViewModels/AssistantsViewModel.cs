using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Assistants;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>An AI program on this computer, and whether it can work with ShowBright.</summary>
public sealed class AssistantRow : ObservableObject
{
    private string _status = "";
    private bool _isConnected, _hasProblem;

    internal AssistantRow(AssistantApp app, ICommand toggle) => (App, Command) = (app, toggle);

    internal AssistantApp App { get; }
    public string Name => App.Name;
    /// <summary>Connects it, or disconnects it.</summary>
    public ICommand Command { get; }
    public bool IsConnected { get => _isConnected; private set { if (Set(ref _isConnected, value)) { OnPropertyChanged(nameof(ButtonText)); OnPropertyChanged(nameof(ButtonName)); } } }
    public bool HasProblem { get => _hasProblem; private set => Set(ref _hasProblem, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string ButtonText => IsConnected ? "Disconnect" : "Connect";
    public string ButtonName => $"{ButtonText} {Name}";
    /// <summary>Connected just now: it has to be told what is left to do.</summary>
    internal bool IsNew { get; set; }

    internal void Show(AssistantLink link)
    {
        HasProblem = false;
        IsConnected = link == AssistantLink.Connected;
        Status = link switch
        {
            AssistantLink.Connected => IsNew ? $"Connected. {App.AfterConnecting}" : "Connected.",
            AssistantLink.OtherCopy => "Connected with another copy of ShowBright. Connect it again to use this one.",
            _ => "Not connected.",
        };
    }

    internal void Working() => Status = "One moment…";

    internal void Fail(string why)
    {
        HasProblem = true;
        Status = why;
    }
}

/// <summary>
/// The page AI assistants in Settings: which AI programs can work with ShowBright, and how much they may do. Unlike the
/// other pages, everything on it is done at once.
/// </summary>
public sealed class AssistantsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly Func<AssistantPlaces> _places;
    private readonly string _exe;
    private string? _copied;
    private bool _busy, _looked;

    /// <param name="main">The control panel.</param>
    /// <param name="places">Where the AI programs are; of this user when left out.</param>
    /// <param name="exe">What they start.</param>
    public AssistantsViewModel(MainViewModel main, Func<AssistantPlaces>? places = null, string? exe = null)
    {
        _main = main;
        _studio = main.Studio;
        _places = places ?? AssistantPlaces.OfThisUser;
        _exe = exe ?? Path.Combine(AppContext.BaseDirectory, "ShowBright.Cli.exe");
        CopyCommand = new RelayCommand(Copy);
        if (!File.Exists(_exe)) Problem = "ShowBright.Cli.exe is missing in the folder of ShowBright. Run Setup again, then AI programs can be connected.";
    }

    internal MainViewModel Main => _main;
    public ObservableCollection<AssistantRow> Rows { get; } = [];
    /// <summary>None of the AI programs that ShowBright knows is here.</summary>
    public bool HasNone => _looked && Rows.Count == 0;
    public string? Problem { get; }

    /// <summary>For an AI program that is not in the list.</summary>
    public string Snippet => AssistantApp.Snippet(_exe);
    public ICommand CopyCommand { get; }
    public string? Copied { get => _copied; private set => Set(ref _copied, value); }

    public bool Allowed
    {
        get => _studio.Config.Assistants.Allowed;
        set
        {
            if (Allowed == value) return;
            _studio.Config.Assistants.Allowed = value;
            if (value && _main.AssistantQuestion is { IsAboutViewers: false } asked) asked.Answer(true); // that settles it
            Saved(value ? "AI assistants may work in ShowBright." : "AI assistants may not work in ShowBright any more.");
        }
    }

    public bool MayShow
    {
        get => _studio.Config.Assistants.MayShow;
        set
        {
            if (MayShow == value) return;
            _studio.Config.Assistants.MayShow = value;
            if (value && _main.AssistantQuestion is { IsAboutViewers: true } asked) asked.Answer(true);
            Saved(value ? "AI assistants may change what viewers see." : "AI assistants may not change what viewers see any more.");
        }
    }

    /// <summary>The user answered the small window while this page is open.</summary>
    internal void PermissionsChanged()
    {
        OnPropertyChanged(nameof(Allowed));
        OnPropertyChanged(nameof(MayShow));
    }

    private void Saved(string what)
    {
        try { _studio.SaveConfig(); } catch (IOException) { /* saved with the next change */ }
        _main.Log(what, LogLevel.Success);
        PermissionsChanged();
    }

    /// <summary>Looks which AI programs are there and connected. Their settings can be large, so it is done beside the panel.</summary>
    public async Task RefreshAsync()
    {
        if (_busy || Problem is not null) return;
        _busy = true;
        try
        {
            var there = await Task.Run(() => AssistantApp.All(_places()).Where(a => a.IsHere).Select(a => (App: a, Link: Try(() => a.LinkTo(_exe)))).ToList());
            for (var i = Rows.Count - 1; i >= 0; i--)
                if (there.All(t => t.App.Name != Rows[i].Name)) Rows.RemoveAt(i);
            for (var i = 0; i < there.Count; i++)
            {
                var (app, link) = there[i];
                var row = Rows.FirstOrDefault(r => r.Name == app.Name);
                if (row is null)
                {
                    AssistantRow added = null!;
                    Rows.Insert(i, row = added = new AssistantRow(app, new AsyncCommand(() => ToggleAsync(added), e => added.Fail(e.Message), () => !_busy)));
                }
                if (link.Problem is null) row.Show(link.Value);
                else if (!row.HasProblem) row.Fail(link.Problem);
            }
        }
        finally
        {
            _busy = false;
            _looked = true;
            OnPropertyChanged(nameof(HasNone));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task ToggleAsync(AssistantRow row)
    {
        if (_busy) return;
        _busy = true;
        var connect = !row.IsConnected;
        row.Working();
        try
        {
            var link = await Task.Run(() =>
            {
                if (connect) row.App.Connect(_exe); else row.App.Disconnect();
                return row.App.LinkTo(_exe);
            });
            row.IsNew = connect;
            row.Show(link);
            if (connect && link != AssistantLink.Connected) throw new InvalidOperationException($"{row.Name} did not keep it. Close {row.Name} and try again.");
            _main.Log(connect ? $"{row.Name} is connected. {row.App.AfterConnecting}" : $"{row.Name} is disconnected.", LogLevel.Success);
            // Connecting it is the permission; the other one stays as it is.
            if (connect) Allowed = true;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            row.Fail(e.Message);
            _main.Log(e.Message, LogLevel.Warning);
        }
        finally
        {
            _busy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private static (AssistantLink Value, string? Problem) Try(Func<AssistantLink> look)
    {
        try { return (look(), null); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { return (AssistantLink.None, e.Message); }
    }

    private void Copy()
    {
        try
        {
            CopyText(Snippet);
            Copied = "Copied. Paste it into the settings of your AI program, where it lists its MCP servers.";
            Allowed = true;
        }
        catch (ExternalException)
        {
            Copied = "The clipboard is in use by another program. Try again.";
        }
    }

    /// <summary>Tests leave the clipboard alone.</summary>
    internal Action<string> CopyText { get; set; } = Clipboard.SetText;
}
