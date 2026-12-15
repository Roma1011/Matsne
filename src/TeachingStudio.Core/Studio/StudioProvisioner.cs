using System.Globalization;
using TeachingStudio.Core.Obs;
using TeachingStudio.Core.Windowing;

namespace TeachingStudio.Core.Studio;

/// <summary>
/// Builds (or repairs) the ShowBright profile and scene collection in OBS through the WebSocket API.
/// Idempotent: existing scenes, sources and items are reused, missing ones are created. The user's other
/// profiles and scene collections are never modified, and the OBS config folder is backed up first.
/// </summary>
public sealed class StudioProvisioner(ObsApi api, StudioConfig config, WindowEnumerator windows)
{
    /// <summary>
    /// Writes the canvas settings into the ShowBright profile and makes OBS apply them.
    /// OBS's SetVideoSettings request is not used: in OBS 32 it resets video from the WebSocket thread and
    /// crashes OBS. Instead the profile's [Video] values are written and, when something changed, the profile is
    /// reloaded (switch to another profile and back), which OBS performs safely on its own UI thread.
    /// </summary>
    private async Task ApplyVideoSettingsAsync(Action<string> report)
    {
        var canvas = config.Canvas;
        var fps = canvas.Fps.ToString(CultureInfo.InvariantCulture);
        var wanted = new (string Name, string Value)[]
        {
            ("BaseCX", canvas.Width.ToString(CultureInfo.InvariantCulture)),
            ("BaseCY", canvas.Height.ToString(CultureInfo.InvariantCulture)),
            ("OutputCX", canvas.Width.ToString(CultureInfo.InvariantCulture)),
            ("OutputCY", canvas.Height.ToString(CultureInfo.InvariantCulture)),
            ("FPSType", "0"), // "Common FPS values"
            ("FPSCommon", fps),
            ("FPSInt", fps),
            ("FPSNum", fps),
            ("FPSDen", "1"),
            ("ScaleType", canvas.DownscaleFilter),
            ("ColorFormat", canvas.ColorFormat),
            ("ColorSpace", canvas.ColorSpace),
            ("ColorRange", canvas.ColorRange),
        };

        var changed = new List<string>();
        foreach (var (name, value) in wanted)
        {
            var current = await api.GetProfileParameterAsync("Video", name);
            if (string.Equals(current, value, StringComparison.OrdinalIgnoreCase)) continue;
            await api.SetProfileParameterAsync("Video", name, value);
            changed.Add(name);
        }

        var target = new VideoSettings(canvas.Width, canvas.Height, canvas.Width, canvas.Height, canvas.Fps, 1);
        var live = await api.GetVideoSettingsAsync();
        var liveMatches = live.BaseWidth == target.BaseWidth && live.BaseHeight == target.BaseHeight &&
                          live.OutputWidth == target.OutputWidth && live.OutputHeight == target.OutputHeight &&
                          live.FpsNumerator == target.FpsNumerator * live.FpsDenominator;

        // Only settings that changed in the profile file (or a live mismatch) need OBS to reload the profile.
        var needsReload = !liveMatches || changed.Any(n => n is not ("FPSType" or "FPSCommon" or "FPSInt" or "FPSNum" or "FPSDen"));
        if (needsReload)
        {
            var (_, profiles) = await api.GetProfileListAsync();
            var other = profiles.FirstOrDefault(p => p != config.ProfileName);
            if (other is null)
            {
                report("Video settings saved in the profile. Restart OBS once to apply them.");
                return;
            }
            report($"Applying video settings (reloading the \"{config.ProfileName}\" profile; \"{other}\" is only opened, not changed)");
            await api.SetCurrentProfileAsync(other);
            await api.SetCurrentProfileAsync(config.ProfileName);
            live = await api.GetVideoSettingsAsync();
        }

        var fpsLive = live.FpsDenominator == 0 ? 0 : (double)live.FpsNumerator / live.FpsDenominator;
        report($"Video: {live.BaseWidth}x{live.BaseHeight} canvas, {live.OutputWidth}x{live.OutputHeight} output, {fpsLive:0.##} FPS, " +
               $"{canvas.DownscaleFilter} downscale, {canvas.ColorFormat} Rec.{canvas.ColorSpace} {canvas.ColorRange.ToLowerInvariant()} range");
        if (live.BaseWidth != target.BaseWidth || live.BaseHeight != target.BaseHeight ||
            live.OutputWidth != target.OutputWidth || live.OutputHeight != target.OutputHeight)
            report($"Warning: OBS still reports {live.BaseWidth}x{live.BaseHeight}. Set 1920x1080 in OBS under Settings, Video, or restart OBS.");
    }

    public async Task<string> ProvisionAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        void Report(string message) => log?.Report(message);

        if (await api.AnyOutputActiveAsync())
            throw new InvalidOperationException(
                "Stop streaming, recording and the virtual camera in OBS first: its video settings cannot change while they run.");

        var backup = ObsConfigFiles.Backup("before-showbright-setup");
        Report($"Backed up OBS settings to {backup}");

        // 1. Profile with the audience-facing video settings.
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

        await ApplyVideoSettingsAsync(Report);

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

        // 3. Scenes, with their sources and the placement of each.
        var existingScenes = (await api.GetSceneListAsync()).Scenes.ToHashSet(StringComparer.Ordinal);
        foreach (var scene in config.Scenes.Where(s => !existingScenes.Contains(s.ObsName)))
        {
            await api.CreateSceneAsync(scene.ObsName);
            Report($"Scene created: {scene.ObsName}");
        }
        var inputs = (await api.GetInputListAsync()).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var snapshot = windows.GetWindows();
        foreach (var scene in config.Scenes)
        {
            ct.ThrowIfCancellationRequested();
            await ApplySceneAsync(scene, inputs, snapshot, Report);
        }

        // Camera background blur, as last chosen in ShowBright.
        foreach (var camera in config.Sources.Where(s => s.Kind == SourceKind.Camera && s.BackgroundBlur))
        {
            if (!(await api.GetSourceFilterKindListAsync()).Contains(BackgroundBlurFilterKind))
            {
                Report($"{camera.ObsName}: background blur skipped: {BackgroundBlurUnavailable}");
                continue;
            }
            await ApplyBackgroundBlurAsync(api, camera);
            Report($"{camera.ObsName}: background blur on");
        }

        // 4. Remove the empty placeholder scene OBS adds to new collections.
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
        if ((config.PanelScenes().FirstOrDefault() ?? config.Scenes.FirstOrDefault()) is { } first) await api.SetCurrentProgramSceneAsync(first.ObsName);
        Report("ShowBright is ready.");
        return backup;
    }

    /// <summary>Makes one scene in OBS, or brings it up to date after the user changed what it shows.</summary>
    public async Task ApplySceneAsync(SceneDefinition scene, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!(await api.GetSceneListAsync()).Scenes.Contains(scene.ObsName)) await api.CreateSceneAsync(scene.ObsName);
        var inputs = (await api.GetInputListAsync()).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        await ApplySceneAsync(scene, inputs, windows.GetWindows(), _ => { });
    }

    /// <summary>Creates what a scene lacks in OBS and puts every item in its place. <paramref name="inputs"/> gets the new ones.</summary>
    private async Task ApplySceneAsync(SceneDefinition scene, HashSet<string> inputs, IReadOnlyList<WindowInfo> snapshot, Action<string> report)
    {
        var obsItems = await api.GetSceneItemListAsync(scene.ObsName);
        // Items OBS already has are reused even when studio.json lost their ids, instead of being added twice.
        var relinked = SceneItemLinker.Link(config, scene, obsItems);
        if (relinked > 0) report($"{scene.ObsName}: reusing {relinked} items OBS already has");

        // What the user put over a scene is drawn by the built-in engine only.
        foreach (var item in scene.Items.Where(i => !i.Extra))
        {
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
                report($"Source created: {source.ObsName}");
                if (source.Kind == SourceKind.Camera) await ConfigureCameraAsync(source, report);
            }
            else
            {
                itemId = await api.CreateSceneItemAsync(scene.ObsName, source.ObsName, visible);
            }

            item.ObsItemId = itemId;
            if (item.OverlayOf is null)
                await api.SetSceneItemBoxAsync(scene.ObsName, itemId, scene.PlacementOf(item), source.Mirror);
            else // Parked off-canvas; the controller places it over its window on the next sync.
                await api.SetSceneItemPlacementAsync(scene.ObsName, itemId, -20000, -20000, 1, default);
            await api.SetSceneItemEnabledAsync(scene.ObsName, itemId, visible);
            await api.SetSceneItemLockedAsync(scene.ObsName, itemId, true);
        }

        // Stack order: first item in the definition is at the bottom.
        for (var index = 0; index < scene.Items.Count; index++)
        {
            if (scene.Items[index].ObsItemId is { } id)
                await api.SetSceneItemIndexAsync(scene.ObsName, id, index);
        }
        report($"Layout applied: {scene.ObsName}");
    }

    public static string InputKind(SourceDefinition source) => source.Kind switch
    {
        SourceKind.Window => "window_capture",
        SourceKind.Camera => "dshow_input",
        SourceKind.Color => "color_source_v3",
        SourceKind.Picture => "image_source",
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
            case SourceKind.Picture:
                return new Dictionary<string, object> { ["file"] = source.PictureFile ?? "" };
            default:
                return [];
        }
    }

    private async Task ConfigureCameraAsync(SourceDefinition source, Action<string> report) =>
        report(await ConfigureCameraAsync(api, source));

    /// <summary>OBS's built-in NVIDIA Background Blur filter (OBS 30.1+). It runs on the RTX card, not the CPU.</summary>
    public const string BackgroundBlurFilterKind = "nv_background_blur_filter";
    public const string BackgroundBlurFilterName = "Background Blur";

    public const string BackgroundBlurUnavailable =
        "OBS has no NVIDIA Background Blur filter yet. It needs an NVIDIA RTX card and NVIDIA's free Video Effects " +
        "runtime: on nvidia.com/broadcast-sdk-resources, under Video Effects (\"Used in: OBS Studio\"), install the " +
        "installer for your card (RTX 30 series: \"For NVIDIA GeForce RTX 30 Series…\"), restart OBS, then turn blur on.";

    /// <summary>
    /// Adds the background blur filter to a camera input if needed and switches it to the source's BackgroundBlur
    /// setting. Turning it off only disables the filter, so turning it on again is instant.
    /// </summary>
    public static async Task ApplyBackgroundBlurAsync(ObsApi api, SourceDefinition source)
    {
        var filters = await api.GetSourceFilterListAsync(source.ObsName);
        if (filters.All(f => f.Name != BackgroundBlurFilterName))
        {
            if (!source.BackgroundBlur) return;
            await api.CreateSourceFilterAsync(source.ObsName, BackgroundBlurFilterName, BackgroundBlurFilterKind, new { });
        }
        await api.SetSourceFilterEnabledAsync(source.ObsName, BackgroundBlurFilterName, source.BackgroundBlur);
    }

    /// <summary>
    /// OBS's own virtual camera outputs the program, so using it as the camera would show OBS inside itself.
    /// </summary>
    public static bool IsVirtualCamera(PropertyItem device) =>
        device.Name.Contains("OBS Virtual Camera", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Points a camera input at the connected camera whose name contains the source's device hint (or, if none
    /// matches, the first connected camera) and picks a 16:9 mode. Returns a one-line report.
    /// </summary>
    public static async Task<string> ConfigureCameraAsync(ObsApi api, SourceDefinition source)
    {
        var devices = (await api.GetPropertyItemsAsync(source.ObsName, "video_device_id"))
            .Where(d => d.Enabled && !string.IsNullOrEmpty(d.Value) && !IsVirtualCamera(d)).ToList();
        var device = devices.FirstOrDefault(d => !string.IsNullOrEmpty(source.CameraDeviceHint) &&
                                                 d.Name.Contains(source.CameraDeviceHint, StringComparison.OrdinalIgnoreCase))
                     ?? devices.FirstOrDefault();
        if (device is null)
            return "No camera found. Scenes show none until one is connected.";

        await api.SetInputSettingsAsync(source.ObsName, new Dictionary<string, object>
        {
            ["video_device_id"] = device.Value,
            ["deactivate_when_not_showing"] = true,
            ["res_type"] = 0, // device default until a mode is chosen below
        });

        // Prefer a 16:9 mode so the camera fills its 16:9 box. Custom mode and resolution are set together:
        // custom mode without a resolution is invalid and makes the camera fail to open.
        var modes = await api.GetPropertyItemsAsync(source.ObsName, "resolution");
        var preferred = new[] { "1280x720", "1920x1080", "960x540", "1600x900" };
        var mode = preferred.FirstOrDefault(p => modes.Any(m => m.Value == p));
        if (mode is not null)
            await api.SetInputSettingsAsync(source.ObsName, new Dictionary<string, object> { ["res_type"] = 1, ["resolution"] = mode });

        return $"Camera: {device.Name}{(mode is null ? " (device default resolution)" : $" at {mode}")}";
    }

    /// <summary>"#RRGGBB" to OBS's 0xAABBGGRR integer.</summary>
    public static long ToObsColor(string hex)
    {
        var rgb = uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        uint r = (rgb >> 16) & 0xFF, g = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
        return 0xFF000000L | (b << 16) | (g << 8) | r;
    }
}
