using System.Collections.ObjectModel;
using System.Windows.Input;
using TeachingStudio.App.Mvvm;

namespace TeachingStudio.App.ViewModels;

/// <summary>Something that can be found and done by typing its name.</summary>
/// <param name="Group">What kind it is, shown beside it: "Show students", "Tool", "Open".</param>
/// <param name="Words">Other words it is found by.</param>
public sealed record PaletteItem(string Title, string Group, string Icon, ICommand Command, object? Parameter = null, string Hotkey = "", string Words = "")
{
    public bool HasHotkey => Hotkey.Length > 0;
    public override string ToString() => $"{Title}, {Group}";
}

/// <summary>
/// The search (Ctrl+K): everything the panel can do, found by typing a few letters. What was used last comes first while
/// nothing is typed.
/// </summary>
public sealed class PaletteViewModel(Func<IReadOnlyList<PaletteItem>> items) : ObservableObject
{
    private const int MaxShown = 9;
    private readonly List<string> _recent = [];
    private IReadOnlyList<PaletteItem> _all = [];
    private bool _isOpen;
    private string _query = "";
    private PaletteItem? _selected;

    public ObservableCollection<PaletteItem> Found { get; } = [];

    public bool IsOpen { get => _isOpen; private set => Set(ref _isOpen, value); }
    public bool FoundNothing => IsOpen && Found.Count == 0;
    public PaletteItem? Selected { get => _selected; set => Set(ref _selected, value); }

    public string Query
    {
        get => _query;
        set { if (Set(ref _query, value)) Search(); }
    }

    public void Open()
    {
        _all = items();
        _query = "";
        OnPropertyChanged(nameof(Query));
        IsOpen = true;
        Search();
    }

    public void Close() => IsOpen = false;

    public void Move(int by)
    {
        if (Found.Count == 0) return;
        var at = Selected is null ? -1 : Found.IndexOf(Selected);
        Selected = Found[(at + by + Found.Count) % Found.Count];
    }

    /// <summary>Does the chosen thing. The search closes first: what is done may open a window.</summary>
    public void Run(PaletteItem? item = null)
    {
        if ((item ?? Selected) is not { } chosen) return;
        Close();
        _recent.Remove(chosen.Title);
        _recent.Insert(0, chosen.Title);
        if (chosen.Command.CanExecute(chosen.Parameter)) chosen.Command.Execute(chosen.Parameter);
    }

    private void Search()
    {
        var words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = words.Length == 0
            ? _all.OrderBy(i => _recent.IndexOf(i.Title) is >= 0 and var at ? at : int.MaxValue)
            : _all.Select(i => (Item: i, Rank: Rank(i, words))).Where(x => x.Rank < int.MaxValue).OrderBy(x => x.Rank).Select(x => x.Item);
        Found.Clear();
        foreach (var item in found.Take(MaxShown)) Found.Add(item);
        Selected = Found.FirstOrDefault();
        OnPropertyChanged(nameof(FoundNothing));
    }

    /// <summary>Every word must be in it. Titles that begin with it come first, then other words of the title, then the rest.</summary>
    internal static int Rank(PaletteItem item, string[] words)
    {
        var total = 0;
        foreach (var word in words)
        {
            if (item.Title.StartsWith(word, StringComparison.CurrentCultureIgnoreCase)) continue;
            if (item.Title.Contains(" " + word, StringComparison.CurrentCultureIgnoreCase)) total += 1;
            else if (item.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase)) total += 3;
            else if ($"{item.Group} {item.Words}".Contains(word, StringComparison.CurrentCultureIgnoreCase)) total += 5;
            else return int.MaxValue;
        }
        return total;
    }
}
