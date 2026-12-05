using System.Collections.ObjectModel;
using TeachingStudio.App.Mvvm;
using TeachingStudio.Core.Studio;
using TeachingStudio.Core.Windowing;
using TeachingStudio.Engine;

namespace TeachingStudio.App.ViewModels;

/// <summary>Which of the computer's programs viewers hear: all of them, or only the ticked ones.</summary>
public sealed class LiveSoundViewModel(StudioController studio, Action changed) : ObservableObject
{
    private LiveSettings Settings => studio.Config.Live;

    /// <summary>The programs that play something now or could, those in the scenes, and those chosen before.</summary>
    public ObservableCollection<SoundProgramViewModel> Programs { get; } = [];

    /// <summary>Viewers hear only the ticked programs. Can be changed while live.</summary>
    public bool OnlyChosen
    {
        get => Settings.OnlyChosenPrograms;
        set
        {
            if (value == OnlyChosen) return;
            Settings.OnlyChosenPrograms = value;
            // The first time: what is in the scenes is what viewers should hear.
            if (value && Settings.SoundPrograms.Count == 0) Settings.SoundPrograms = [.. InScenes()];
            Look(SoundPrograms.List());
            Save();
        }
    }

    public string Hint => !OnlyChosen
        ? "Music, videos and games, but also calls and notifications. Turning Windows' volume down usually makes it quieter for viewers too."
        : "Viewers hear the ticked programs and nothing else: no calls, no notifications.";

    /// <summary>For the stream: the programs to listen to, or null for everything.</summary>
    internal IReadOnlyList<string>? Wanted => OnlyChosen ? [.. Settings.SoundPrograms] : null;

    /// <summary>Looks again which programs there are; the window does it while it is open.</summary>
    public async Task LookAsync() => Look(await Task.Run(SoundPrograms.List));

    internal void Look(IReadOnlyList<SoundingProgram> playing)
    {
        var files = playing.Select(p => p.File).Concat(InScenes()).Concat(Settings.SoundPrograms).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var gone in Programs.Where(p => !files.Contains(p.File, StringComparer.OrdinalIgnoreCase)).ToList()) Programs.Remove(gone);
        foreach (var file in files.Where(f => Programs.All(p => !p.File.Equals(f, StringComparison.OrdinalIgnoreCase))))
        {
            var program = new SoundProgramViewModel(this, file);
            var at = 0;
            while (at < Programs.Count && string.Compare(Programs[at].Name, program.Name, StringComparison.CurrentCultureIgnoreCase) < 0) at++;
            Programs.Insert(at, program);
        }
        foreach (var program in Programs) program.IsPlaying = playing.Any(p => p.IsPlaying && p.File.Equals(program.File, StringComparison.OrdinalIgnoreCase));
    }

    internal bool IsChosen(string file) => Settings.SoundPrograms.Contains(file, StringComparer.OrdinalIgnoreCase);

    internal void Choose(string file, bool chosen)
    {
        if (chosen == IsChosen(file)) return;
        if (chosen) Settings.SoundPrograms.Add(file);
        else Settings.SoundPrograms.RemoveAll(f => f.Equals(file, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    private void Save()
    {
        studio.SaveConfig();
        OnPropertyChanged(nameof(OnlyChosen));
        OnPropertyChanged(nameof(Hint));
        foreach (var program in Programs) program.Refresh();
        changed();
    }

    /// <summary>The programs whose windows are in the scenes and open. Windows apps share one frame, which plays nothing itself.</summary>
    private IEnumerable<string> InScenes() => studio.Config.Sources
        .Select(s => studio.Live.WindowOf(s.Id) is { } feed && studio.Windows.Describe(feed.Window) is { } w && w.ClassName != WindowEnumerator.AppFrameClassName ? w.ExeName : null)
        .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One program in the list.</summary>
public sealed class SoundProgramViewModel(LiveSoundViewModel sound, string file) : ObservableObject
{
    private bool _isPlaying;

    internal string File { get; } = file;
    public string Name { get; } = WindowMatchRule.ProgramName(file);
    public bool IsChosen { get => sound.IsChosen(File); set => sound.Choose(File, value); }
    /// <summary>It is heard at this moment.</summary>
    public bool IsPlaying { get => _isPlaying; internal set => Set(ref _isPlaying, value); }

    internal void Refresh() => OnPropertyChanged(nameof(IsChosen));
}
