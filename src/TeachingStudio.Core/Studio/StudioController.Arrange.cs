using TeachingStudio.Core.Obs;

namespace TeachingStudio.Core.Studio;

/// <summary>How a scene was arranged at one moment, to go back to.</summary>
public sealed record Arrangement(string SceneKey, IReadOnlyList<SceneItemDefinition> Items, IReadOnlyList<SceneItemDefinition> Everywhere,
    IReadOnlyList<SourceDefinition> Sources, IReadOnlyDictionary<string, (string? Text, string Color, bool OnCard)> Texts, Box? Alerts);

/// <summary>Arranging a scene: where its windows are, and what else lies over them. Built-in engine only.</summary>
public sealed partial class StudioController
{
    /// <summary>What can be moved in a scene, back to front: its windows, the camera while it is on, and what lies over them.</summary>
    public IReadOnlyList<SceneItemDefinition> Arrangeable(SceneDefinition scene) =>
        [.. Config.ItemsOf(scene).Where(i => scene.IsItemVisible(i) && (IsMain(i) || i.CameraCorner || i.Extra)).OrderBy(i => i.Extra ? 2 : i.CameraCorner ? 1 : 0)];

    public bool IsEverywhere(SceneItemDefinition item) => Config.Everywhere?.Contains(item) == true;

    /// <summary>Puts a picture over a scene, for example a logo. ShowBright keeps a copy of the file.</summary>
    public SceneItemDefinition AddPictureOver(SceneDefinition scene, string file, Box box) =>
        AddOver(scene, PictureSource(Path.GetFileNameWithoutExtension(file), file), box);

    public SceneItemDefinition AddTextOver(SceneDefinition scene, string text, Box box)
    {
        var source = new SourceDefinition { ObsName = FreeSourceName("Text"), Kind = SourceKind.Text, Text = text, Color = "#FFFFFF", Description = "A text you wrote." };
        Config.Sources.Add(source);
        return AddOver(scene, source.Id, box);
    }

    /// <summary>Puts one more window over a scene, for example the chat.</summary>
    public async Task<SceneItemDefinition> AddWindowOverAsync(SceneDefinition scene, ScenePart part, Box box)
    {
        var source = SourceOf((await AwakeAsync([part]))[0]);
        if (Config.ItemsOf(scene).Any(i => i.SourceId == source)) throw new InvalidOperationException("This scene shows that window already.");
        var item = AddOver(scene, source, box);
        await SyncAsync(force: true);
        return item;
    }

    private SceneItemDefinition AddOver(SceneDefinition scene, string sourceId, Box box)
    {
        var item = new SceneItemDefinition { SourceId = sourceId, Box = box, Extra = true };
        scene.Items.Add(item);
        SaveArrangement();
        return item;
    }

    /// <summary>
    /// Moves something in the picture; viewers of a live scene see it go. It is only saved with <paramref name="save"/>,
    /// when the mouse lets go.
    /// </summary>
    public void PlaceItem(SceneItemDefinition item, Box box, bool save)
    {
        (item.Box, item.PlacedByHand) = (box, true);
        if (save) SaveArrangement();
        else LayoutChanged?.Invoke();
    }

    /// <summary>Where alerts are shown, in every scene.</summary>
    public void PlaceAlerts(Box box, bool save)
    {
        Config.Alerts.Box = box;
        if (save) SaveArrangement();
        else LayoutChanged?.Invoke();
    }

    public void ChangeText(SceneItemDefinition item, string text, string color, bool onCard, Box box)
    {
        if (Config.FindSource(item.SourceId) is not { Kind: SourceKind.Text } source) return;
        (source.Text, source.Color, source.OnCard, item.Box) = (text, color, onCard, box);
        SaveArrangement();
    }

    /// <summary>Over this scene only, or over all of them.</summary>
    public void SetEverywhere(SceneDefinition scene, SceneItemDefinition item, bool everywhere)
    {
        if (!item.Extra || everywhere == IsEverywhere(item)) return;
        var all = Config.Everywhere ??= [];
        if (everywhere)
        {
            foreach (var one in Config.Scenes) one.Items.Remove(item);
            all.Add(item);
        }
        else
        {
            all.Remove(item);
            scene.Items.Add(item);
        }
        SaveArrangement();
    }

    /// <summary>Puts something one step before or behind the others that lie over the scene.</summary>
    public void Reorder(SceneDefinition scene, SceneItemDefinition item, int by)
    {
        var list = IsEverywhere(item) ? Config.Everywhere! : scene.Items;
        var at = list.IndexOf(item);
        var to = at + by;
        while (to >= 0 && to < list.Count && !list[to].Extra) to += by;
        if (at < 0 || !item.Extra || to < 0 || to >= list.Count) return;
        (list[at], list[to]) = (list[to], list[at]);
        SaveArrangement();
    }

    /// <summary>Takes something off that was put over the scene. What a scene is there for stays.</summary>
    public void RemoveOver(SceneDefinition scene, SceneItemDefinition item)
    {
        if (!item.Extra) return;
        if (!scene.Items.Remove(item)) Config.Everywhere?.Remove(item);
        SaveArrangement();
    }

    /// <summary>The windows of a scene go back to where they were when it was made.</summary>
    public void ResetPlaces(SceneDefinition scene)
    {
        var fresh = StudioDefaults.Layout(Config, PartsOf(scene)).Where(IsMain);
        foreach (var (item, made) in scene.Items.Where(IsMain).Zip(fresh)) (item.Box, item.PlacedByHand) = (made.Box, false);
        SaveArrangement();
    }

    public Arrangement Remember(SceneDefinition scene)
    {
        var used = Config.ItemsOf(scene).Where(i => i.Extra).Select(i => Config.FindSource(i.SourceId)).OfType<SourceDefinition>().ToList();
        return new Arrangement(scene.Key, [.. scene.Items.Select(i => i.Copy())], [.. (Config.Everywhere ?? []).Select(i => i.Copy())], used,
            used.Where(s => s.Kind == SourceKind.Text).ToDictionary(s => s.Id, s => (s.Text, s.Color, s.OnCard)), Config.Alerts.Box);
    }

    /// <summary>Everything in the scene as it was. (The camera has one place for all scenes, so that one is put back in all.)</summary>
    public void GoBackTo(Arrangement before)
    {
        if (Config.FindScene(before.SceneKey) is not { } scene) return;
        foreach (var source in before.Sources.Where(s => Config.FindSource(s.Id) is null)) Config.Sources.Add(source);
        foreach (var (id, text) in before.Texts)
            if (Config.FindSource(id) is { } source) (source.Text, source.Color, source.OnCard) = text;
        Config.Alerts.Box = before.Alerts;
        scene.Items = [.. before.Items.Select(i => i.Copy())];
        Config.Everywhere = before.Everywhere.Count == 0 ? null : [.. before.Everywhere.Select(i => i.Copy())];
        if (scene.Items.FirstOrDefault(i => i.CameraCorner) is { } camera)
            foreach (var other in Config.Scenes.Where(s => s != scene).SelectMany(s => s.Items).Where(i => i.CameraCorner)) other.Box = camera.Box;
        SaveArrangement();
    }

    /// <summary>Arranging is over: what was put over a scene and taken off again is forgotten.</summary>
    public void FinishArranging()
    {
        var loose = Config.Sources.Where(s => (s.OneWindow || s.Kind is SourceKind.Picture or SourceKind.Text) && !Config.IsUsed(s.Id)).Select(s => new SceneItemDefinition { SourceId = s.Id }).ToList();
        if (loose.Count == 0) return;
        TakeOrphans(loose);
        SaveConfig();
    }

    private void SaveArrangement()
    {
        if (Config.Everywhere is { Count: 0 }) Config.Everywhere = null;
        SaveConfig();
        UpdateOnAir();
    }
}
