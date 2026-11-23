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
        _askedBy.Value = who == AssistantCommands.NoName ? "an AI assistant" : who; // only for this method and what it starts
        return await what();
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
