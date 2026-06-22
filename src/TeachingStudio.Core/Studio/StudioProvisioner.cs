using System.Globalization;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Core.Studio;

/// <summary>
/// Builds (or repairs) the Teaching Studio profile and scene collection in OBS through the WebSocket API.
/// Idempotent: existing scenes, sources and items are reused, missing ones are created. The user's other
/// profiles and scene collections are never modified, and the OBS config folder is backed up first.
/// </summary>
public sealed class StudioProvisioner(ObsApi api, StudioConfig config, WindowEnumerator windows)
{
    public async Task<string> ProvisionAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        void Report(string message) => log?.Report(message);

        if (await api.AnyOutputActiveAsync())
            throw new InvalidOperationException(
                "Stop streaming, recording and the virtual camera in OBS first — video settings cannot change while they run.");

        var backup = ObsConfigFiles.Backup("before-teaching-studio-setup");
        Report($"Backed up OBS settings to {backup}");

        // 1. Profile with the student-facing video settings.
        var (currentProfile, profiles) = await api.GetProfileListAsync();
        if (!profiles.Contains(config.ProfileName))
        {
            Report($"Creating OBS profile \"{config.ProfileName}\" (your \"{currentProfile}\" profile stays untouched)");
            await api.CreateProfileAsync(config.ProfileName);
        }
        else if (currentProfile != config.ProfileName)
        {
            Report($"Switching to OBS profile \"{config.ProfileName}\"");
            await api.SetCurrentProfileAsync(config.ProfileName);
        }

        var canvas = config.Canvas;
        await api.SetProfileParameterAsync("Video", "ScaleType", canvas.DownscaleFilter);
        await api.SetProfileParameterAsync("Video", "ColorFormat", canvas.ColorFormat);
        await api.SetProfileParameterAsync("Video", "ColorSpace", canvas.ColorSpace);
        await api.SetProfileParameterAsync("Video", "ColorRange", canvas.ColorRange);
        await api.SetVideoSettingsAsync(new VideoSettings(canvas.Width, canvas.Height, canvas.Width, canvas.Height, canvas.Fps, 1));
        Report($"Video: {canvas.Width}x{canvas.Height} canvas and output, {canvas.Fps} FPS, {canvas.DownscaleFilter} downscale, " +
               $"{canvas.ColorFormat} Rec.{canvas.ColorSpace} {canvas.ColorRange.ToLowerInvariant()} range");

        // 2. Dedicated scene collection.
        var (currentCollection, collections) = await api.GetSceneCollectionListAsync();
        if (!collections.Contains(config.SceneCollectionName))
        {
            Report($"Creating scene collection \"{config.SceneCollectionName}\" (your \"{currentCollection}\" collection stays untouched)");
            await api.CreateSceneCollectionAsync(config.SceneCollectionName);
            foreach (var item in config.Scenes.SelectMany(s => s.Items)) item.ObsItemId = null;
        }
        else if (currentCollection != config.SceneCollectionName)
        {
            Report($"Switching to scene collection \"{config.SceneCollectionName}\"");
            await api.SetCurrentSceneCollectionAsync(config.SceneCollectionName);
        }

        // 3. Scenes.
        var existingScenes = (await api.GetSceneListAsync()).Scenes.ToHashSet(StringComparer.Ordinal);
        foreach (var scene in config.Scenes.Where(s => !existingScenes.Contains(s.ObsName)))
        {
            await api.CreateSceneAsync(scene.ObsName);
            Report($"Scene created: {scene.ObsName}");
        }

        // 4. Sources and their placement in every scene.
        var inputs = (await api.GetInputListAsync()).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var snapshot = windows.GetWindows();
        foreach (var scene in config.Scenes)
        {
            ct.ThrowIfCancellationRequested();
            var obsItems = await api.GetSceneItemListAsync(scene.ObsName);

            for (var index = 0; index < scene.Items.Count; index++)
            {
                var item = scene.Items[index];
                var source = config.FindSource(item.SourceId)
                             ?? throw new InvalidOperationException($"Scene {scene.ObsName} uses unknown source '{item.SourceId}'.");
                var visible = scene.IsItemVisible(item) && source.Enabled;

                var existing = obsItems.FirstOrDefault(i => i.Id == item.ObsItemId && i.SourceName == source.ObsName);
                int itemId;
                if (existing is not null)
                {
                    itemId = existing.Id;
                }
                else if (!inputs.Contains(source.ObsName))
                {
                    itemId = await api.CreateInputAsync(scene.ObsName, source.ObsName, InputKind(source),
                        InitialSettings(source, snapshot), visible);
                    inputs.Add(source.ObsName);
                    Report($"Source created: {source.ObsName}");
                    if (source.Kind == SourceKind.Camera) await ConfigureCameraAsync(source, Report);
                }
                else
                {
                    itemId = await api.CreateSceneItemAsync(scene.ObsName, source.ObsName, visible);
                }

                item.ObsItemId = itemId;
                await api.SetSceneItemBoxAsync(scene.ObsName, itemId, item.Box);
                await api.SetSceneItemEnabledAsync(scene.ObsName, itemId, visible);
                await api.SetSceneItemLockedAsync(scene.ObsName, itemId, true);
            }

            // Stack order: first item in the definition is at the bottom.
            for (var index = 0; index < scene.Items.Count; index++)
            {
                if (scene.Items[index].ObsItemId is { } id)
                    await api.SetSceneItemIndexAsync(scene.ObsName, id, index);
            }
            Report($"Layout applied: {scene.ObsName}");
        }

        // 5. Remove the empty placeholder scene OBS adds to new collections.
        var sceneList = await api.GetSceneListAsync();
        foreach (var name in sceneList.Scenes.Where(n => config.Scenes.All(s => s.ObsName != n)))
        {
            if ((await api.GetSceneItemListAsync(name)).Count == 0)
            {
                await api.RemoveSceneAsync(name);
                Report($"Removed empty placeholder scene \"{name}\"");
            }
        }

        try { await api.SetStudioModeEnabledAsync(false); } catch (ObsRequestException) { }
        await api.SetCurrentProgramSceneAsync(config.Scenes[0].ObsName);
        Report("Teaching Studio is ready.");
        return backup;
    }

    public static string InputKind(SourceDefinition source) => source.Kind switch
    {
        SourceKind.Window => "window_capture",
        SourceKind.Camera => "dshow_input",
        SourceKind.Color => "color_source_v3",
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    public static Dictionary<string, object> WindowCaptureSettings(SourceDefinition source, string windowString, WindowFallback fallback) => new()
    {
        ["window"] = windowString,
        ["priority"] = (int)fallback,
        // 2 = Windows Graphics Capture: required for Chromium/Electron apps (VS Code, browsers), sharp for all others.
        ["method"] = 2,
        ["client_area"] = true,
        ["cursor"] = source.CaptureCursor,
        ["compatibility"] = false,
        ["force_sdr"] = true,
    };

    private Dictionary<string, object> InitialSettings(SourceDefinition source, IReadOnlyList<WindowInfo> snapshot)
    {
        switch (source.Kind)
        {
            case SourceKind.Window:
                var match = source.Match.FindBest(snapshot, IntPtr.Zero, windows);
                return WindowCaptureSettings(source, match is null ? "" : ObsWindowString.For(match), source.Fallback);
            case SourceKind.Camera:
                return new Dictionary<string, object> { ["deactivate_when_not_showing"] = true };
            case SourceKind.Color:
                return new Dictionary<string, object>
                {
                    ["color"] = ToObsColor(source.Color),
                    ["width"] = config.Canvas.Width,
                    ["height"] = config.Canvas.Height,
                };
            default:
                return [];
        }
    }

    private async Task ConfigureCameraAsync(SourceDefinition source, Action<string> report)
    {
        var devices = await api.GetPropertyItemsAsync(source.ObsName, "video_device_id");
        var device = devices.FirstOrDefault(d => d.Enabled && !string.IsNullOrEmpty(source.CameraDeviceHint) &&
                                                 d.Name.Contains(source.CameraDeviceHint, StringComparison.OrdinalIgnoreCase))
                     ?? devices.FirstOrDefault(d => d.Enabled && !string.IsNullOrEmpty(d.Value));
        if (device is null)
        {
            report("No camera found — the camera scene will show the background until one is connected.");
            return;
        }

        await api.SetInputSettingsAsync(source.ObsName, new Dictionary<string, object>
        {
            ["video_device_id"] = device.Value,
            ["deactivate_when_not_showing"] = true,
            ["res_type"] = 1,
        });

        // Prefer a 16:9 mode so the camera fills its 16:9 box.
        var modes = await api.GetPropertyItemsAsync(source.ObsName, "resolution");
        var preferred = new[] { "1280x720", "1920x1080", "960x540", "1600x900" };
        var mode = preferred.FirstOrDefault(p => modes.Any(m => m.Value == p));
        if (mode is not null)
            await api.SetInputSettingsAsync(source.ObsName, new Dictionary<string, object> { ["resolution"] = mode });
        else
            await api.SetInputSettingsAsync(source.ObsName, new Dictionary<string, object> { ["res_type"] = 0 });

        report($"Camera: {device.Name}{(mode is null ? " (device default resolution)" : $" at {mode}")}");
    }

    /// <summary>"#RRGGBB" to OBS's 0xAABBGGRR integer.</summary>
    public static long ToObsColor(string hex)
    {
        var rgb = uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        uint r = (rgb >> 16) & 0xFF, g = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
        return 0xFF000000L | (b << 16) | (g << 8) | r;
    }
}
