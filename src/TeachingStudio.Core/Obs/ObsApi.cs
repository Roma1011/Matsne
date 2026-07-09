using System.Text.Json;

namespace TeachingStudio.Core.Obs;

public sealed record SceneListInfo(string CurrentProgramScene, IReadOnlyList<string> Scenes);
public sealed record InputInfo(string Name, string Kind);
public sealed record SceneItemInfo(int Id, string SourceName, bool Enabled, int Index, double SourceWidth, double SourceHeight);
public sealed record PropertyItem(string Name, string Value, bool Enabled);
public sealed record VideoSettings(int BaseWidth, int BaseHeight, int OutputWidth, int OutputHeight, int FpsNumerator, int FpsDenominator);

/// <summary>Crop in source pixels, applied by OBS to a scene item before scaling.</summary>
public readonly record struct Crop(int Left, int Top, int Right, int Bottom)
{
    public static readonly Crop None = new(0, 0, 0, 0);
}

/// <summary>Target rectangle on the 1920x1080 canvas.</summary>
public sealed record Box(double X, double Y, double W, double H);

/// <summary>Typed wrappers around the obs-websocket v5 requests used by Teaching Studio.</summary>
public sealed class ObsApi(ObsWebSocketClient client)
{
    // obs_alignment flags: LEFT=1, RIGHT=2, TOP=4, BOTTOM=8, CENTER=0.
    public const int AlignTopLeft = 4 | 1;
    public const int AlignCenter = 0;

    public ObsWebSocketClient Client { get; } = client;

    public async Task<SceneListInfo> GetSceneListAsync()
    {
        var r = await Client.RequestAsync("GetSceneList");
        // OBS returns scenes bottom-to-top; reverse to match the order shown in the OBS UI.
        var scenes = r.GetProperty("scenes").EnumerateArray()
            .Select(s => s.GetProperty("sceneName").GetString()!)
            .Reverse().ToList();
        return new SceneListInfo(r.GetProperty("currentProgramSceneName").GetString() ?? "", scenes);
    }

    public Task SetCurrentProgramSceneAsync(string sceneName) =>
        Client.RequestAsync("SetCurrentProgramScene", new { sceneName });

    public Task CreateSceneAsync(string sceneName) => Client.RequestAsync("CreateScene", new { sceneName });

    public Task RemoveSceneAsync(string sceneName) => Client.RequestAsync("RemoveScene", new { sceneName });

    public async Task<IReadOnlyList<InputInfo>> GetInputListAsync()
    {
        var r = await Client.RequestAsync("GetInputList");
        return r.GetProperty("inputs").EnumerateArray()
            .Select(i => new InputInfo(i.GetProperty("inputName").GetString()!, i.GetProperty("inputKind").GetString() ?? ""))
            .ToList();
    }

    public async Task<int> CreateInputAsync(string sceneName, string inputName, string inputKind,
        object inputSettings, bool sceneItemEnabled = true)
    {
        var r = await Client.RequestAsync("CreateInput",
            new { sceneName, inputName, inputKind, inputSettings, sceneItemEnabled });
        return r.GetProperty("sceneItemId").GetInt32();
    }

    public async Task<int> CreateSceneItemAsync(string sceneName, string sourceName, bool sceneItemEnabled = true)
    {
        var r = await Client.RequestAsync("CreateSceneItem", new { sceneName, sourceName, sceneItemEnabled });
        return r.GetProperty("sceneItemId").GetInt32();
    }

    /// <summary>Filter kinds this OBS can create (plugins that failed to load, or lack their runtime, are absent).</summary>
    public async Task<IReadOnlyList<string>> GetSourceFilterKindListAsync()
    {
        var r = await Client.RequestAsync("GetSourceFilterKindList");
        return r.GetProperty("sourceFilterKinds").EnumerateArray().Select(k => k.GetString() ?? "").ToList();
    }

    public async Task<IReadOnlyList<(string Name, string Kind, bool Enabled)>> GetSourceFilterListAsync(string sourceName)
    {
        var r = await Client.RequestAsync("GetSourceFilterList", new { sourceName });
        return r.GetProperty("filters").EnumerateArray().Select(f => (
            f.GetProperty("filterName").GetString() ?? "",
            f.GetProperty("filterKind").GetString() ?? "",
            f.GetProperty("filterEnabled").GetBoolean())).ToList();
    }

    public Task CreateSourceFilterAsync(string sourceName, string filterName, string filterKind, object filterSettings) =>
        Client.RequestAsync("CreateSourceFilter", new { sourceName, filterName, filterKind, filterSettings });

    public Task SetSourceFilterEnabledAsync(string sourceName, string filterName, bool filterEnabled) =>
        Client.RequestAsync("SetSourceFilterEnabled", new { sourceName, filterName, filterEnabled });

    /// <summary>Whether a source is in the program output (active) and whether it is shown anywhere (program, preview, projector).</summary>
    public async Task<(bool VideoActive, bool VideoShowing)> GetSourceActiveAsync(string sourceName)
    {
        var r = await Client.RequestAsync("GetSourceActive", new { sourceName });
        return (r.GetProperty("videoActive").GetBoolean(), r.GetProperty("videoShowing").GetBoolean());
    }

    public async Task<IReadOnlyList<SceneItemInfo>> GetSceneItemListAsync(string sceneName)
    {
        var r = await Client.RequestAsync("GetSceneItemList", new { sceneName });
        return r.GetProperty("sceneItems").EnumerateArray().Select(i =>
        {
            var t = i.GetProperty("sceneItemTransform");
            return new SceneItemInfo(
                i.GetProperty("sceneItemId").GetInt32(),
                i.GetProperty("sourceName").GetString() ?? "",
                i.GetProperty("sceneItemEnabled").GetBoolean(),
                i.GetProperty("sceneItemIndex").GetInt32(),
                t.TryGetProperty("sourceWidth", out var w) ? w.GetDouble() : 0,
                t.TryGetProperty("sourceHeight", out var h) ? h.GetDouble() : 0);
        }).ToList();
    }

    /// <summary>
    /// Places an item inside <paramref name="box"/>, scaled to fit while keeping its aspect ratio. With
    /// <paramref name="mirror"/> the image is flipped left-right in place (a negative X scale, exactly what OBS's
    /// Transform → Flip Horizontal does); the bounding box keeps it in the same spot.
    /// </summary>
    public Task SetSceneItemBoxAsync(string sceneName, int sceneItemId, Box box, bool mirror = false) =>
        Client.RequestAsync("SetSceneItemTransform", new
        {
            sceneName,
            sceneItemId,
            sceneItemTransform = new Dictionary<string, object>
            {
                ["positionX"] = box.X,
                ["positionY"] = box.Y,
                ["alignment"] = AlignTopLeft,
                ["rotation"] = 0.0,
                ["scaleX"] = mirror ? -1.0 : 1.0,
                ["scaleY"] = 1.0,
                ["boundsType"] = "OBS_BOUNDS_SCALE_INNER",
                ["boundsAlignment"] = AlignCenter,
                ["boundsWidth"] = Math.Max(1, box.W),
                ["boundsHeight"] = Math.Max(1, box.H),
            },
        });

    /// <summary>Places an item at an exact position and uniform scale, without a bounding box (used for overlays).</summary>
    public Task SetSceneItemPlacementAsync(string sceneName, int sceneItemId, double x, double y, double scale, Crop crop) =>
        Client.RequestAsync("SetSceneItemTransform", new
        {
            sceneName,
            sceneItemId,
            sceneItemTransform = new Dictionary<string, object>
            {
                ["positionX"] = x,
                ["positionY"] = y,
                ["alignment"] = AlignTopLeft,
                ["rotation"] = 0.0,
                ["scaleX"] = scale,
                ["scaleY"] = scale,
                ["boundsType"] = "OBS_BOUNDS_NONE",
                ["cropLeft"] = crop.Left,
                ["cropTop"] = crop.Top,
                ["cropRight"] = crop.Right,
                ["cropBottom"] = crop.Bottom,
            },
        });

    public Task SetSceneItemCropAsync(string sceneName, int sceneItemId, Crop crop) =>
        Client.RequestAsync("SetSceneItemTransform", new
        {
            sceneName,
            sceneItemId,
            sceneItemTransform = new Dictionary<string, object>
            {
                ["cropLeft"] = crop.Left,
                ["cropTop"] = crop.Top,
                ["cropRight"] = crop.Right,
                ["cropBottom"] = crop.Bottom,
            },
        });

    public Task SetSceneItemEnabledAsync(string sceneName, int sceneItemId, bool sceneItemEnabled) =>
        Client.RequestAsync("SetSceneItemEnabled", new { sceneName, sceneItemId, sceneItemEnabled });

    public Task SetSceneItemLockedAsync(string sceneName, int sceneItemId, bool sceneItemLocked) =>
        Client.RequestAsync("SetSceneItemLocked", new { sceneName, sceneItemId, sceneItemLocked });

    public Task SetSceneItemIndexAsync(string sceneName, int sceneItemId, int sceneItemIndex) =>
        Client.RequestAsync("SetSceneItemIndex", new { sceneName, sceneItemId, sceneItemIndex });

    public Task RemoveSceneItemAsync(string sceneName, int sceneItemId) =>
        Client.RequestAsync("RemoveSceneItem", new { sceneName, sceneItemId });

    public Task RemoveInputAsync(string inputName) => Client.RequestAsync("RemoveInput", new { inputName });

    public Task SetInputNameAsync(string inputName, string newInputName) =>
        Client.RequestAsync("SetInputName", new { inputName, newInputName });

    public async Task<JsonElement> GetInputSettingsAsync(string inputName)
    {
        var r = await Client.RequestAsync("GetInputSettings", new { inputName });
        return r.GetProperty("inputSettings");
    }

    public Task SetInputSettingsAsync(string inputName, object inputSettings, bool overlay = true) =>
        Client.RequestAsync("SetInputSettings", new { inputName, inputSettings, overlay });

    public async Task<IReadOnlyList<PropertyItem>> GetPropertyItemsAsync(string inputName, string propertyName)
    {
        var r = await Client.RequestAsync("GetInputPropertiesListPropertyItems", new { inputName, propertyName });
        return r.GetProperty("propertyItems").EnumerateArray().Select(p => new PropertyItem(
            p.GetProperty("itemName").GetString() ?? "",
            p.GetProperty("itemValue").ValueKind == JsonValueKind.String
                ? p.GetProperty("itemValue").GetString() ?? ""
                : p.GetProperty("itemValue").ToString(),
            !p.TryGetProperty("itemEnabled", out var e) || e.GetBoolean())).ToList();
    }

    /// <summary>Returns encoded image bytes of a source or scene as rendered by OBS.</summary>
    public async Task<byte[]> GetSourceScreenshotAsync(string sourceName, int imageWidth, string imageFormat = "jpg",
        int imageCompressionQuality = 80)
    {
        var r = await Client.RequestAsync("GetSourceScreenshot",
            new { sourceName, imageFormat, imageWidth, imageCompressionQuality });
        var dataUri = r.GetProperty("imageData").GetString() ?? "";
        var comma = dataUri.IndexOf(',');
        return Convert.FromBase64String(comma >= 0 ? dataUri[(comma + 1)..] : dataUri);
    }

    /// <summary>Opens a windowed (not full-screen) projector of the program output.</summary>
    public Task OpenProgramProjectorAsync() =>
        Client.RequestAsync("OpenVideoMixProjector", new { videoMixType = "OBS_WEBSOCKET_VIDEO_MIX_TYPE_PROGRAM" });

    public async Task<VideoSettings> GetVideoSettingsAsync()
    {
        var r = await Client.RequestAsync("GetVideoSettings");
        return new VideoSettings(
            r.GetProperty("baseWidth").GetInt32(), r.GetProperty("baseHeight").GetInt32(),
            r.GetProperty("outputWidth").GetInt32(), r.GetProperty("outputHeight").GetInt32(),
            (int)r.GetProperty("fpsNumerator").GetDouble(), (int)r.GetProperty("fpsDenominator").GetDouble());
    }

    // SetVideoSettings is deliberately not offered: in OBS 32 (obs-websocket 5.6) it resets video on the WebSocket
    // thread and crashes OBS. Write the profile's [Video] values instead and let OBS apply them on a profile load.

    /// <summary>Effective value of a profile parameter: the profile's own value, or OBS's default when unset.</summary>
    public async Task<string?> GetProfileParameterAsync(string parameterCategory, string parameterName)
    {
        var r = await Client.RequestAsync("GetProfileParameter", new { parameterCategory, parameterName });
        static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return Str(r, "parameterValue") ?? Str(r, "defaultParameterValue");
    }

    public Task SetProfileParameterAsync(string parameterCategory, string parameterName, string parameterValue) =>
        Client.RequestAsync("SetProfileParameter", new { parameterCategory, parameterName, parameterValue });

    public async Task<(string Current, IReadOnlyList<string> All)> GetProfileListAsync()
    {
        var r = await Client.RequestAsync("GetProfileList");
        return (r.GetProperty("currentProfileName").GetString() ?? "",
            r.GetProperty("profiles").EnumerateArray().Select(p => p.GetString()!).ToList());
    }

    public Task CreateProfileAsync(string profileName) =>
        Client.RequestAsync("CreateProfile", new { profileName }, TimeSpan.FromSeconds(30));

    public Task SetCurrentProfileAsync(string profileName) =>
        Client.RequestAsync("SetCurrentProfile", new { profileName }, TimeSpan.FromSeconds(30));

    public async Task<(string Current, IReadOnlyList<string> All)> GetSceneCollectionListAsync()
    {
        var r = await Client.RequestAsync("GetSceneCollectionList");
        return (r.GetProperty("currentSceneCollectionName").GetString() ?? "",
            r.GetProperty("sceneCollections").EnumerateArray().Select(p => p.GetString()!).ToList());
    }

    public Task CreateSceneCollectionAsync(string sceneCollectionName) =>
        Client.RequestAsync("CreateSceneCollection", new { sceneCollectionName }, TimeSpan.FromSeconds(60));

    public Task SetCurrentSceneCollectionAsync(string sceneCollectionName) =>
        Client.RequestAsync("SetCurrentSceneCollection", new { sceneCollectionName }, TimeSpan.FromSeconds(60));

    public Task SetStudioModeEnabledAsync(bool studioModeEnabled) =>
        Client.RequestAsync("SetStudioModeEnabled", new { studioModeEnabled });

    /// <summary>True when streaming, recording or the virtual camera is running (video settings are then locked).</summary>
    public async Task<bool> AnyOutputActiveAsync()
    {
        foreach (var request in new[] { "GetStreamStatus", "GetRecordStatus", "GetVirtualCamStatus" })
        {
            try
            {
                var r = await Client.RequestAsync(request);
                if (r.TryGetProperty("outputActive", out var active) && active.GetBoolean())
                    return true;
            }
            catch (ObsRequestException)
            {
                // Output not available in this OBS build; ignore.
            }
        }
        return false;
    }
}
