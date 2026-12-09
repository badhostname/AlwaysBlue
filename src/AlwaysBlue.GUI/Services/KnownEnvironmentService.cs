// AlwaysBlue: the GUI's copy of what the configuration and the policies'
// bundles know about tenants, ConfigMgr sites and domains (Core's
// BundleEnvironment.Collect), refreshed off the UI thread whenever the
// catalog changes or a run finishes, the way HomeViewModel refreshes its
// counts. The sign-in (AuthSession), the run gate (RunsViewModel) and the
// Settings editors all read the same snapshot, so a tenant that only a
// Chrome bundle names is signed in to, listed and offered for the settings
// like one of alwaysblue.json's own.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;

namespace AlwaysBlue.Services;

public sealed class KnownEnvironmentService
{
    private readonly AlwaysBlueConfig _config;
    private readonly Func<KnownEnvironment> _collect;
    private readonly object _gate = new();
    private KnownEnvironment _current;
    private int _generation;

    /// <summary>Raised (on a worker thread) after a refresh replaced the snapshot.</summary>
    public event Action? Changed;

    /// <summary>
    /// Over the pipeline: alwaysblue.json plus every policy's bundles, read off the UI thread (the first
    /// snapshot is empty until that read lands); refreshes on CatalogChanged and after runs.
    /// </summary>
    public KnownEnvironmentService(CorePipelineService core)
        : this(core.Config, () => Collect(core), firstSnapshotNow: false)
    {
        core.CatalogChanged += _ => Refresh();
        core.RunFinished += _ => Refresh();
        Refresh();
    }

    /// <summary>Over any collector (the tests: a config and a temp bundle). The first snapshot is taken at once, on the caller's thread.</summary>
    public KnownEnvironmentService(AlwaysBlueConfig config, Func<KnownEnvironment> collect) : this(config, collect, firstSnapshotNow: true) { }

    private KnownEnvironmentService(AlwaysBlueConfig config, Func<KnownEnvironment> collect, bool firstSnapshotNow)
    {
        _config = config;
        _collect = collect;
        _current = firstSnapshotNow ? Safe(collect) : new KnownEnvironment();
    }

    /// <summary>The latest snapshot. Never null; empty when nothing could be read.</summary>
    public KnownEnvironment Current { get { lock (_gate) return _current; } }

    /// <summary>
    /// Every known tenant: the live configuration's first (so a tenant saved a moment ago counts at once),
    /// then the bundles' own that the configuration does not have. The list AuthSession works from.
    /// </summary>
    public IReadOnlyList<TenantConfig> AllTenants
    {
        get
        {
            var list = _config.Tenants.Where(t => !string.IsNullOrWhiteSpace(t.Key)).ToList();
            foreach (var k in Current.Tenants)
                if (!list.Any(t => string.Equals(t.Key, k.Tenant.Key, StringComparison.OrdinalIgnoreCase))) list.Add(k.Tenant);
            return list;
        }
    }

    /// <summary>Re-reads everything off the calling thread; the newest request wins. Returns when the snapshot is replaced.</summary>
    public Task RefreshAsync()
    {
        var generation = Interlocked.Increment(ref _generation);
        return Task.Run(() =>
        {
            var next = Safe(_collect);
            lock (_gate)
            {
                if (generation != Volatile.Read(ref _generation)) return;
                _current = next;
            }
            Changed?.Invoke();
        });
    }

    /// <summary>Fire-and-forget refresh (event handlers).</summary>
    public void Refresh() => SafeFireAndForget.Run(RefreshAsync, "known-environment");

    /// <summary>Re-reads on the calling thread and returns the new snapshot (after a save, before the editor re-lists).</summary>
    public KnownEnvironment RefreshNow()
    {
        Interlocked.Increment(ref _generation);
        var next = Safe(_collect);
        lock (_gate) _current = next;
        Changed?.Invoke();
        return next;
    }

    private static KnownEnvironment Collect(CorePipelineService core)
    {
        IReadOnlyList<CatalogEntry> entries;
        try { entries = core.CatalogStore.LoadAll().Entries; }
        catch (Exception ex)
        {
            AppLogger.Warn($"Environment: the app policies could not be read ({ex.Message}); only alwaysblue.json's tenants are known");
            entries = Array.Empty<CatalogEntry>();
        }
        return BundleEnvironment.Collect(core.Config, entries, core.ReadOnlyState);
    }

    private static KnownEnvironment Safe(Func<KnownEnvironment> collect)
    {
        try
        {
            var known = collect();
            foreach (var note in known.Notes) AppLogger.Info($"Environment: {note}");
            return known;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Environment: could not be read ({ex.Message})");
            return new KnownEnvironment();
        }
    }
}
