using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Services;
using TeachingStudio.Core.Alerts;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// Alerts in the Go live window: the user pastes the token of their Streamlabs account once (or signs in to Twitch), and
/// from then on viewers of a live stream see who follows, subscribes, sends something or raids. Outside a live stream
/// nothing is shown, so a meeting is not disturbed.
/// </summary>
public sealed class AlertsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly StudioController _studio;
    private readonly Func<StageCompositor> _stage;
    private TwitchAccount? _account;
    private CancellationTokenSource? _asking, _listening, _checking;
    private string? _problem, _streamlabs;
    private bool _isConnecting;

    public AlertsViewModel(MainViewModel main, Func<StageCompositor> stage)
    {
        (_main, _studio, _stage) = (main, main.Studio, stage);
        _streamlabs = _studio.Secrets.LoadStreamlabs();
        Use(TwitchAddresses.Real);
        ConnectCommand = new RelayCommand(() => IsConnecting = true);
        GetTokenCommand = new RelayCommand(() => OpenPage(StreamlabsEvents.TokenPage));
        SignInCommand = new AsyncCommand(SignInAsync, _main.OnError, () => _asking is null);
        CancelCommand = new RelayCommand(() =>
        {
            _asking?.Cancel();
            IsConnecting = false;
        });
        SignOutCommand = new AsyncCommand(SignOutAsync, _main.OnError);
        TestCommand = new RelayCommand(() => _stage().ShowAlert(Sample));
        PlaceCommand = new RelayCommand(_main.ArrangeAlerts);
    }

    /// <summary>Takes this Twitch; tests have one of their own.</summary>
    internal void Use(TwitchAddresses addresses, string? clientId = null)
    {
        _account?.Dispose();
        var id = clientId ?? _studio.Config.Alerts.TwitchClientId ?? TwitchAccount.ShowBright;
        _account = id.Length == 0 ? null : new TwitchAccount(id, addresses, _studio.Secrets.LoadTwitch, _studio.Secrets.SaveTwitch);
        Refresh();
    }

    /// <summary>Shows the field for the token of Streamlabs.</summary>
    public ICommand ConnectCommand { get; }
    /// <summary>Opens the page with the token.</summary>
    public ICommand GetTokenCommand { get; }
    public ICommand SignInCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand SignOutCommand { get; }
    /// <summary>Shows viewers an alert, as it will look.</summary>
    public ICommand TestCommand { get; }
    /// <summary>Opens the picture to say where alerts are.</summary>
    public ICommand PlaceCommand { get; }

    /// <summary>Something tells what happens on the channel.</summary>
    public bool IsConnected => HasStreamlabs || IsSignedIn;
    public bool HasStreamlabs => _streamlabs is not null;
    public bool IsSignedIn => _account?.IsSignedIn == true;
    public bool IsAsking => _asking is not null;
    /// <summary>Nothing is connected and nothing is being connected.</summary>
    public bool AsksToConnect => !IsConnected && !IsAsking && !IsConnecting;
    /// <summary>This ShowBright can also ask Twitch itself.</summary>
    public bool AsksToSignIn => AsksToConnect && _account is not null;
    public bool CanCancel => !IsConnected && (IsAsking || IsConnecting);

    /// <summary>The field for the token is open.</summary>
    public bool IsConnecting
    {
        get => _isConnecting && !IsConnected;
        private set
        {
            _isConnecting = value;
            _checking?.Cancel();
            Problem = null;
            Refresh();
        }
    }

    public string Hint => IsAsking ? "Twitch is open in your browser. Compare the code, then choose Activate there."
        : HasStreamlabs ? "From your Streamlabs account. They appear while you are live."
        : IsSignedIn ? $"From the channel {_account!.Name}. They appear while you are live."
        : _checking is not null ? "Asking Streamlabs…"
        : IsConnecting ? "A free Streamlabs account tells ShowBright what happens on Twitch and YouTube. Get the token: under API Tokens, copy Your Socket API Token, and paste it here."
        : "Viewers see who follows, subscribes, sends something or raids, on Twitch and on YouTube.";

    /// <summary>What is in the field for the token. It is tried as soon as it is there.</summary>
    public string TypedToken { set => _ = TryTokenAsync(value); }

    internal async Task TryTokenAsync(string typed)
    {
        _checking?.Cancel();
        Problem = null;
        var token = StreamlabsEvents.Clean(typed);
        if (token.Length == 0) return;
        using var checking = _checking = new CancellationTokenSource();
        try
        {
            await Task.Delay(TypingPause, checking.Token); // until the last letter is there
            Refresh();
            await Task.Run(() => Streamlabs(token, null).CheckAsync(checking.Token), checking.Token);
            checking.Token.ThrowIfCancellationRequested();
            _studio.Secrets.SaveStreamlabs(_streamlabs = token);
            _isConnecting = false;
            _main.Log("Streamlabs is connected. Alerts appear while you are live.", LogLevel.Success);
        }
        catch (OperationCanceledException) when (checking.IsCancellationRequested) { }
        catch (StreamlabsRefusedException e) { Problem = e.Message; }
        catch (Exception) { Problem = "Streamlabs can't be reached. Look at your internet connection and paste the token again."; }
        finally
        {
            if (_checking == checking) _checking = null;
            Refresh();
            Follow(_live);
        }
    }

    internal TimeSpan TypingPause { get; set; } = TimeSpan.FromMilliseconds(400);
    /// <summary>Where Streamlabs is; tests have one of their own.</summary>
    internal string StreamlabsAddress { get; set; } = StreamlabsEvents.RealAddress;

    private StreamlabsEvents Streamlabs(string token, CancellationTokenSource? listening) =>
        new(token, e => OnUi(() => Show(e, listening)), trouble => OnUi(() => Problem = trouble)) { Address = StreamlabsAddress, FirstWait = FirstWait };

    /// <summary>The code to compare with the one on Twitch's page.</summary>
    public string? Code { get; private set; }

    public string? Problem { get => _problem; private set => Set(ref _problem, value); }

    /// <summary>Alerts are shown; the sign-in stays when they are not.</summary>
    public bool IsOn
    {
        get => _studio.Config.Alerts.On;
        set
        {
            _studio.Config.Alerts.On = value;
            _studio.SaveConfig();
            OnPropertyChanged();
            Follow(_live);
        }
    }

    internal AlertCard Sample => CardOf(new ChannelEvent(ChannelEventKind.Follow, "Alex"));

    internal async Task SignInAsync()
    {
        if (_account is not { } account || _asking is not null) return;
        using var asking = _asking = new CancellationTokenSource();
        Problem = null;
        Refresh();
        try
        {
            var code = await account.AskAsync(asking.Token);
            Code = code.Code;
            Refresh();
            OpenPage(code.Page);
            if (await account.WaitAsync(code, asking.Token)) _main.Log($"Signed in to Twitch as {account.Name}. Alerts appear while you are live.", LogLevel.Success);
            else Problem = "The code got too old. Sign in again.";
        }
        catch (OperationCanceledException) when (asking.IsCancellationRequested) { }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { Problem = "Twitch can't be reached. Look at your internet connection and try again."; }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException) { Problem = e.Message; }
        finally
        {
            (_asking, Code) = (null, null);
            Refresh();
            Follow(_live);
        }
    }

    /// <summary>Opens Twitch's page in the browser; tests answer it themselves.</summary>
    internal Action<string> OpenPage { get; set; } = SetupGuideViewModel.OpenUrl;

    /// <summary>Forgets the token, or gives the permission back to Twitch.</summary>
    private async Task SignOutAsync()
    {
        Problem = null;
        if (HasStreamlabs) ForgetStreamlabs();
        else if (_account is { } account) await account.SignOutAsync();
        Refresh();
        Follow(_live);
    }

    private void ForgetStreamlabs()
    {
        _streamlabs = null;
        _studio.Secrets.SaveStreamlabs(null);
        // What listened with this token is over, also when Twitch goes on.
        _listening?.Cancel();
        _listening = null;
    }

    // ------------------------------------------------------------------ while live

    private bool _live;

    /// <summary>A stream began or ended.</summary>
    internal void Follow(bool live)
    {
        _live = live;
        var wanted = live && IsConnected && IsOn;
        if (wanted == (_listening is not null)) return;
        if (!wanted)
        {
            _listening!.Cancel();
            _listening = null;
            return;
        }
        var listening = _listening = new CancellationTokenSource();
        _ = ListenAsync(listening);
    }

    private async Task ListenAsync(CancellationTokenSource listening)
    {
        // Streamlabs tells of both services, so Twitch is not asked as well: viewers would see everything twice.
        Func<CancellationToken, Task> listen = _streamlabs is { } token ? Streamlabs(token, listening).ListenAsync
            : new TwitchEvents(_account!, e => OnUi(() => Show(e, listening)), trouble => OnUi(() => Problem = trouble)) { FirstWait = FirstWait }.ListenAsync;
        try { await Task.Run(() => listen(listening.Token)); }
        catch (StreamlabsRefusedException e)
        {
            ForgetStreamlabs();
            _isConnecting = true;
            Problem = e.Message;
            _main.Log("Alerts stopped. " + e.Message, LogLevel.Warning);
            Follow(_live); // with Twitch, when it is signed in as well
        }
        catch (TwitchSignedOutException e)
        {
            Problem = e.Message;
            _main.Log("Alerts stopped. " + e.Message, LogLevel.Warning);
        }
        catch (Exception e)
        {
            Problem = "Alerts stopped: " + e.Message;
            _main.Log(Problem, LogLevel.Warning);
        }
        if (_listening == listening) _listening = null;
        listening.Dispose();
        Refresh();
    }

    internal TimeSpan FirstWait { get; set; } = TimeSpan.FromSeconds(2);

    private void Show(ChannelEvent e, CancellationTokenSource? listening)
    {
        if (_listening != listening) return; // the stream has ended meanwhile
        _stage().ShowAlert(CardOf(e));
    }

    /// <summary>What viewers read, in their language.</summary>
    internal AlertCard CardOf(ChannelEvent e)
    {
        var texts = _studio.Config.StudentTexts.Alerts;
        return new AlertCard(e.Kind switch
        {
            ChannelEventKind.Follow => "\uEB52", // a heart
            ChannelEventKind.Subscribe or ChannelEventKind.StillSubscribed or ChannelEventKind.Member or ChannelEventKind.StillMember => "\uE735", // a star
            ChannelEventKind.Gift or ChannelEventKind.GiftMember or ChannelEventKind.Send => "\uF133", // a present
            ChannelEventKind.Cheer => "\uE945", // a flash
            _ => "\uE716", // people
        }, e.Name ?? texts.Somebody, texts.Of(e), e.Message);
    }

    private static void OnUi(Action action) => Application.Current?.Dispatcher.BeginInvoke(action);

    private void Refresh()
    {
        foreach (var name in new[] { nameof(IsConnected), nameof(IsSignedIn), nameof(IsAsking), nameof(IsConnecting), nameof(AsksToConnect), nameof(AsksToSignIn), nameof(CanCancel), nameof(Hint), nameof(Code) }) OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }
}
