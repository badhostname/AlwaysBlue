// AlwaysBlue: "Check versions" for a catalog entry being edited - every
// candidate the app function returns, the one Select and the version policy
// pick, and (optionally) a different candidate to take the filter from.
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

public sealed partial class VersionsViewModel : ObservableObject
{
    public VersionsViewModel(DiscoveryPreview preview, IReadOnlyDictionary<string, string?> select, string? currentVersion,
        IReadOnlyList<Catalog.SelectCondition>? where = null)
    {
        _select = select.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var c in preview.Candidates.OrderByDescending(c => c.Version, VersionTextComparer.Instance)) Candidates.Add(new CandidateRow(c) { IsChosen = c.IsChosen });
        // The row the module chose stays chosen (it knows Ignore, pins and release age); the filter marks what it keeps.
        if (!Candidates.Any(c => c.IsChosen)) CandidateRow.Mark(Candidates, select, where: where);
        else foreach (var r in Candidates) r.IsMatch = Catalog.SelectFilter.Matches(r.View.Raw, select, where);

        var chosen = preview.ChosenVersion;
        Summary = chosen is null
            ? $"Nothing would be taken: {preview.Reason}"
            : $"Would take {chosen} ({preview.Reason}).";
        Policy = preview.Verdict is null ? "" : $"Compared with the current version {(string.IsNullOrWhiteSpace(currentVersion) ? "(none yet)" : currentVersion)}: {preview.Verdict} - {preview.VerdictReason}";
        Status = "To take a different download, press Use on its row, then Apply filter.";
    }

    private readonly Dictionary<string, string?> _select;

    public ObservableCollection<CandidateRow> Candidates { get; } = new();
    public string Summary { get; }
    public string Policy { get; }
    [ObservableProperty] private string _status;

    /// <summary>The filter from the candidate the technician pointed at, or null.</summary>
    public IReadOnlyDictionary<string, string?>? PickedSelect { get; private set; }

    [RelayCommand]
    private void UseCandidate(CandidateRow? row)
    {
        if (row is null) return;
        PickedSelect = CatalogTooling.DistinguishingSelect(Candidates.Select(c => c.View).ToList(), row.View);
        CandidateRow.Mark(Candidates, PickedSelect, row);
        Status = PickedSelect.Count == 0
            ? _select.Count == 0
                ? "No filter needed: every download on offer is the same kind, and each run takes the newest."
                : $"No filter needed: every download on offer is the same kind. Apply filter to remove the current one ({string.Join(", ", _select.Select(kv => $"{kv.Key} = {kv.Value}"))}), so each run takes the newest."
            : $"Filter {string.Join(", ", PickedSelect.Select(kv => $"{kv.Key} = {kv.Value}"))} keeps {Candidates.Count(c => c.IsMatch)} of {Candidates.Count}. Apply filter to put it in the editor.";
    }
}
