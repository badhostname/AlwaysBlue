// AlwaysBlue: "Which winget package is this app?" - a search of winget's index
// (in memory, instant) that starts with the name suggestions, for confirming
// the crosswalk in the Catalog's details.
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Metadata;

namespace AlwaysBlue.ViewModels;

public sealed partial class WinGetPickerViewModel : ObservableObject
{
    private readonly WinGetIndex _index;
    private readonly IReadOnlyList<WinGetPackage> _suggested;

    public WinGetPickerViewModel(WinGetIndex index, string appName, IEnumerable<WinGetPackage> suggested, string? current)
    {
        _index = index;
        _suggested = suggested.ToList();
        AppName = appName;
        foreach (var p in _suggested) Results.Add(p);
        Selected = current is null ? Results.FirstOrDefault() : index.Find(current) is { } c ? Ensure(c) : Results.FirstOrDefault();
        UpdateStatus();
    }

    public string AppName { get; }
    public ObservableCollection<WinGetPackage> Results { get; } = new();

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private WinGetPackage? _selected;
    [ObservableProperty] private string _status = "";

    partial void OnQueryChanged(string value)
    {
        Results.Clear();
        var hits = value.Trim().Length == 0 ? _suggested : _index.Search(value, 100);
        foreach (var p in hits) Results.Add(p);
        if (Selected is null || !Results.Contains(Selected)) Selected = Results.FirstOrDefault();
        UpdateStatus();
    }

    private WinGetPackage Ensure(WinGetPackage p)
    {
        if (!Results.Contains(p)) Results.Insert(0, p);
        return p;
    }

    private void UpdateStatus()
        => Status = Query.Trim().Length == 0
            ? (Results.Count == 0 ? "No package has a similar name. Type a name, a publisher or a Package ID to search winget's list."
                                  : "Packages with a similar name. Type to search winget's whole list.")
            : Results.Count == 0 ? $"No winget package matches \"{Query.Trim()}\"."
            : Results.Count >= 100 ? "The first 100 matches. Add a word to narrow them." : $"{Results.Count} match(es).";
}
