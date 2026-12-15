using System.Windows.Input;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Lessons;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// One place on the panel: a scene, Free share, the whiteboard or the break, with what every tile can do. The user puts
/// them there, in the order they like.
/// </summary>
public sealed class PanelTileViewModel(MainViewModel main, string key, object content) : ObservableObject
{
    /// <summary>The scene's key, or <see cref="LessonPlan.Whiteboard"/>, <see cref="LessonPlan.Break"/>.</summary>
    public string Key { get; } = key;

    /// <summary>What the tile shows: a <see cref="SceneTileViewModel"/>, <see cref="FreeShareViewModel"/>, <see cref="WhiteboardTile"/> or <see cref="BreakTile"/>.</summary>
    public object Content { get; } = content;

    public string Name => Content switch
    {
        SceneTileViewModel scene => scene.DisplayName,
        FreeShareViewModel => "Free share",
        WhiteboardTile => "Whiteboard",
        _ => "Break",
    };

    /// <summary>For the compact bar.</summary>
    public string Icon => Content switch
    {
        SceneTileViewModel scene => scene.Icon,
        FreeShareViewModel share => share.Tile.Icon,
        WhiteboardTile => "\uEE56",
        _ => "\uEC32",
    };

    /// <summary>Another tile has the same icon: the compact bar writes the name beside it.</summary>
    public bool NeedsName { get; internal set; }

    /// <summary>What a click does: shows the scene, opens the list of windows, or opens and closes the whiteboard or the break.</summary>
    public ICommand ShowCommand => Content switch
    {
        SceneTileViewModel scene => scene.SwitchCommand,
        FreeShareViewModel share => share.ChooseCommand,
        WhiteboardTile board => board.Tools.ToggleWhiteboardCommand,
        _ => main.Tools.ToggleBreakCommand,
    };

    public bool IsLive => Content switch
    {
        SceneTileViewModel scene => scene.IsLive,
        FreeShareViewModel share => share.IsLive,
        WhiteboardTile board => board.Tools.IsWhiteboard,
        _ => main.Tools.IsBreak,
    };

    /// <summary>Viewers see something else now.</summary>
    internal void Refresh() => OnPropertyChanged(nameof(IsLive));

    public string MenuName => $"Change {Name}";
    public ICommand EditCommand { get; } = new RelayCommand(() => main.EditTile(key), () => content is SceneTileViewModel);
    public bool CanEdit => Content is SceneTileViewModel;
    public ICommand ArrangeCommand { get; } = new RelayCommand(() => main.ArrangeTile(key));
    public bool CanArrange => CanEdit && !main.UsesObs;
    public ICommand EarlierCommand { get; } = new RelayCommand(() => main.MoveTile(key, -1), () => main.CanMoveTile(key, -1));
    public ICommand LaterCommand { get; } = new RelayCommand(() => main.MoveTile(key, 1), () => main.CanMoveTile(key, 1));
    public ICommand RemoveCommand { get; } = new AsyncCommand(() => main.RemoveTileAsync(key), main.OnError);
    public override string ToString() => Name;
}

public sealed record WhiteboardTile(TeachingToolsViewModel Tools);

public sealed record BreakTile(TeachingToolsViewModel Tools);

/// <summary>The last place on the panel: adds another one.</summary>
public sealed record AddTile(ICommand Command)
{
    public override string ToString() => "Add a scene";
}
