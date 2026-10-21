using TeachingStudio.Core.Obs;

namespace TeachingStudio.Core.Studio;

/// <summary>
/// Matches the scene items of studio.json to the items an OBS scene already has. studio.json remembers each item's
/// OBS id; when those ids are missing or stale (the file was restored from a backup, copied, or written by another
/// run), every sync would skip the items: the slides lose their crop and the drawing layer never reaches the
/// audience output. Linking gives them back their ids without creating or changing anything in OBS.
/// </summary>
public static class SceneItemLinker
{
    /// <summary>
    /// Gives every item of <paramref name="scene"/> without a valid OBS id the id of an unclaimed OBS item of the same
    /// source. Items of one source are paired in stack order (studio.json lists them bottom first, OBS's index 0 is
    /// the bottom), so two drawing layers in Split Screen keep lying over the right windows. Returns how many items
    /// were linked.
    /// </summary>
    public static int Link(StudioConfig config, SceneDefinition scene, IReadOnlyList<SceneItemInfo> obsItems)
    {
        string? NameOf(SceneItemDefinition item) => config.FindSource(item.SourceId)?.ObsName;
        bool IsLinked(SceneItemDefinition item) =>
            item.ObsItemId is { } id && obsItems.Any(o => o.Id == id && o.SourceName == NameOf(item));

        var claimed = scene.Items.Where(IsLinked).Select(i => i.ObsItemId!.Value).ToHashSet();
        var unlinked = scene.Items.Where(i => !IsLinked(i)).ToList();
        var linked = 0;
        foreach (var group in unlinked.GroupBy(NameOf))
        {
            if (group.Key is null) continue;
            var free = obsItems.Where(o => o.SourceName == group.Key && !claimed.Contains(o.Id)).OrderBy(o => o.Index).ToList();
            foreach (var (item, obs) in group.Zip(free))
            {
                item.ObsItemId = obs.Id;
                claimed.Add(obs.Id);
                linked++;
            }
        }
        return linked;
    }
}
