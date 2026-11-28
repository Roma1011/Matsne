using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>What an AI assistant does in the panel, beside the user's own clicks (see <see cref="AssistantCommands"/>).</summary>
public sealed partial class MainViewModel
{
    /// <summary>Who asked for what is being done now, when it was an assistant. It goes along through everything that is awaited.</summary>
    private readonly AsyncLocal<string?> _askedBy = new();
    private bool IsAssistant => _askedBy.Value is not null;

    /// <summary>Does something for an assistant: the activity log says for whom.</summary>
    internal async Task<T> ForAssistantAsync<T>(string who, Func<Task<T>> what)
    {
        _askedBy.Value = AssistantCommands.Inside(who); // only for this method and what it starts
        return await what();
    }

    /// <summary>A window should ask the user this.</summary>
    public event Action<AssistantQuestionViewModel>? AssistantAsks;
    /// <summary>What the user is being asked now, or null.</summary>
    internal AssistantQuestionViewModel? AssistantQuestion { get; private set; }
    /// <summary>What assistants may do was changed somewhere else than on the page in Settings.</summary>
    internal event Action? AssistantPermissionsChanged;

    /// <summary>Asks the user. One question at a time: whoever wants another one waits for this one to go.</summary>
    internal AssistantQuestionViewModel AskAboutAssistant(string who, string? wish)
    {
        var question = new AssistantQuestionViewModel(who, wish);
        AssistantQuestion = question;
        question.Closed += () => AssistantQuestion = null;
        AssistantAsks?.Invoke(question);
        return question;
    }

    /// <summary>Keeps what the user has allowed for good.</summary>
    internal void AllowAssistants(bool alsoShow)
    {
        var settings = _studio.Config.Assistants;
        settings.Allowed = true;
        if (alsoShow) settings.MayShow = true;
        try { _studio.SaveConfig(); } catch (System.IO.IOException) { /* saved with the next change */ }
        AssistantPermissionsChanged?.Invoke();
    }

    /// <summary>
    /// Viewers see the scene. Unlike a click it asks the user nothing. Returns null when they see it, otherwise why not; a
    /// program that is not open takes a while.
    /// </summary>
    internal async Task<string?> ShowForAssistantAsync(SceneDefinition scene)
    {
        if (!CanControlScenes) return UsesObs && !IsConnected ? "ShowBright is not connected to OBS." : "ShowBright is busy or not set up yet.";
        if (_studio.ProgramsToOpen(scene) is { Count: > 0 } closed) return await OpenAndShowAsync(scene, closed, ask: false);
        if (_studio.LacksItsWindow(scene)) return $"The window of {scene.DisplayName} was closed. Ask the user to open it again, or give the scene another one with change_scene.";
        await ShowNowAsync(scene.Key, scene);
        return null;
    }

    /// <summary>Puts all tiles in this order.</summary>
    internal void ArrangeTiles(IReadOnlyList<string> keys)
    {
        _studio.SetTileOrder(keys);
        PanelChanged();
    }

    /// <summary>The hotkey of a scene does nothing, and why; null when it works.</summary>
    internal string? HotkeyProblemOf(string key) => AllTiles.FirstOrDefault(t => t.Key == key)?.HotkeyProblem;
}
