// AlwaysBlue.Core: wires the pipeline the same way for the host and the GUI:
// one RunspaceHost, the services over it, the stages, the orchestrator.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

public sealed class Pipeline : IDisposable
{
    public required AlwaysBlueConfig Config { get; init; }
    public required RunspaceHost Host { get; init; }
    public required CatalogStore Catalog { get; init; }
    public required IStateStore State { get; init; }
    public required RunOrchestrator Orchestrator { get; init; }
    public required AppDiscoveryService Discovery { get; init; }
    public required IAbLog Log { get; init; }

    /// <summary>
    /// One run, the same for the CLI, the service and the GUI: the Evergreen cache is brought up to date
    /// when it is due, the orchestrator runs every due app, then the work folders are trimmed. Neither the
    /// sync nor the clean-up can fail the run.
    /// </summary>
    public async Task<RunRecord> RunAsync(RunOptions options, CancellationToken ct)
    {
        await PrepareEnvironmentAsync(ct).ConfigureAwait(false);
        await EvergreenSync.SyncIfDueAsync(Config, Host, Log, ct).ConfigureAwait(false);
        var run = await Orchestrator.RunAsync(options, ct).ConfigureAwait(false);
        if (run.FatalError is null)
        {
            try { Retention.Apply(Config, State, Log); }
            catch (Exception ex) { Log.Warn($"Retention: {ex.Message}", "Retention"); }
        }
        return run;
    }

    private bool _environmentReady;

    /// <summary>
    /// Once per process: the GitHub token reference in alwaysblue.json is resolved through the secret store and
    /// exported as GITHUB_TOKEN, which Evergreen and the AlwaysBlue.Apps helpers read for their GitHub calls
    /// (60 anonymous requests an hour otherwise). The value is registered with the redactor and never logged.
    /// </summary>
    public async Task PrepareEnvironmentAsync(CancellationToken ct)
    {
        if (_environmentReady) return;
        _environmentReady = true;
        if (string.IsNullOrWhiteSpace(Config.GitHubToken)) return;
        try
        {
            var r = await Host.InvokeAsync(@"
param($Reference, $Provider, $Vault, $Path)
$ErrorActionPreference = 'Stop'
$p = @{ Reference = $Reference; Provider = $Provider; Path = $Path }
if ($Vault) { $p['Vault'] = $Vault }
$s = Resolve-AlwaysBlueSecret @p
$b = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
try { [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
", new Dictionary<string, object?>
            {
                ["Reference"] = Config.GitHubToken, ["Provider"] = Config.Secrets.Provider, ["Vault"] = Config.Secrets.Vault,
                ["Path"] = Path.Combine(Config.Paths.StatePath, "secrets"),
            }, null, ct).ConfigureAwait(false);
            if (r.HadErrors) { Log.Warn($"GitHubToken: {r.ErrorText}; GitHub calls stay anonymous", "Secrets"); return; }
            var token = r.Output.LastOrDefault()?.BaseObject as string;
            if (string.IsNullOrWhiteSpace(token)) { Log.Warn("GitHubToken resolved to nothing; GitHub calls stay anonymous", "Secrets"); return; }
            Redactor.SetSensitiveValues(new[] { token });
            Environment.SetEnvironmentVariable("GITHUB_TOKEN", token);
            Log.Info("GitHubToken resolved and exported as GITHUB_TOKEN", "Secrets");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Warn($"GitHubToken: {ex.Message}; GitHub calls stay anonymous", "Secrets"); }
    }

    public void Dispose() => Host.Dispose();
}

public static class PipelineBuilder
{
    /// <param name="configureHost">Lets the GUI add its own cmdlets (the MSAL refresh command) before the runspace pool opens.</param>
    public static Pipeline Build(AlwaysBlueConfig cfg, IAbLog log, IJobSink jobs, Action<RunspaceHostOptions>? configureHost = null)
    {
        Redactor.SetOrgPatterns(cfg.Logging.SensitivePatterns);
        var hostOptions = RunspaceHostFactory.Options(cfg, includeWrapp: true);
        configureHost?.Invoke(hostOptions);
        var host = new RunspaceHost(hostOptions, log);
        var state = new JsonStateStore(cfg.Paths.StatePath);
        var catalog = new CatalogStore(cfg.Paths.ResolvedCatalogPath);
        var discovery = new AppDiscoveryService(host, log);
        var notify = new NotifyService(cfg, host, state, log);

        // Every stage is a thin adapter over the AlwaysBlue.Pipeline cmdlets (see Pipeline/PowerShellStages.cs).
        var stages = new IStage[]
        {
            new DiscoverStage(host),
            new AcquireStage(host, state),
            new PrepareStage(host),
            new PackageStage(host),
            new PublishStage(host),
            new NotifyStage(notify),
        };
        var orchestrator = new RunOrchestrator(cfg, catalog, state, stages, jobs, log)
        {
            Notifier = notify,
            Pins = new PinStore(cfg.Paths.StatePath),
            History = new HistoryStore(cfg.Paths.StatePath),
        };
        return new Pipeline
        {
            Config = cfg,
            Host = host,
            Catalog = catalog,
            State = state,
            Orchestrator = orchestrator,
            Discovery = discovery,
            Log = log,
        };
    }
}
