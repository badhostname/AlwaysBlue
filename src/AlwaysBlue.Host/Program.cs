// AlwaysBlue.Host: the headless runner. One-shot CLI verbs for technicians
// and pipelines, and `serve` for the Windows service that ticks the schedule.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Services;
using AlwaysBlue.Sources;
using AlwaysBlue.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AlwaysBlue.Host;

public static class Program
{
    private const string Usage = @"AlwaysBlue - keeps supported software current in Intune
(ConfigMgr publishing and technician notifications are not available yet)

usage: AlwaysBlueService <command> [options]

commands
  health                       check paths, modules and the PowerShell host
  catalog [validate]           list the app policies in the catalog folder (validate: problems only)
  discover --name <App>        check one app for new versions and show which one would be taken
                               (<App> is a policy name, or an Evergreen app ID; --alwaysblue for a custom
                               app, --winget for a winget Package ID such as 7zip.7zip, --chocolatey for a
                               Chocolatey Package ID such as googlechrome, --store for a Microsoft Store
                               product ID such as 9WZDNCRFJ3PZ)
  winget search <words>        find winget packages in winget's package index (ID, name, latest version)
  metadata [--name <App> ...] [--refresh]
                               each app policy's winget package, description and icon, as the Catalog shows
                               them, and how many enabled apps have both (--refresh reads them all again)
  status                       one line for everything (running, failed, awaiting evaluation, new versions), then
                               each enabled app's schedule, last run, next check and pins
  pin --name <App> [--version <v> | --all | --until yyyy-MM-dd] [--remove]
                               hold an app's updates back without editing its policy: skip one version, ignore all
                               updates, or take nothing before a date; --remove drops the pin (all of them without a rule)
  history [--name <App>] [--take 50] [--clear]
                               what runs did, newest first: new versions taken, failures, stops
                               --clear                remove the history (every line, or one app's with --name)
  files [--name <App> ...]     where downloads, bundles and packages are kept, per app, and whether the record
                               beside each download agrees with the state
  forget --name <App> [--version <v>] [--keep-files] [--force]
                               forget a version (or the whole app without --version): its state entry and its
                               download, bundle and package; the app policy and the quarantine stay, and so does
                               anything outside AlwaysBlue's work folder (a bundle on a share: listed, not deleted)
                               --keep-files          forget the state only, leave the files
                               --force                also a version published to Intune (undo-publish first is safer)
  tenants                      the tenants, ConfigMgr sites and domains a run can meet: from alwaysblue.json
                               and from the bundles the app policies use (the GUI edits the same list)
  run [--name <App> ...] [--stop-after <Stage>] [--from <Stage> [--version <v>]] [--force] [--dry-run]
                               run every app that is due, or the named apps now
                               --stop-after Package   build the package and stop before publishing
                               --from Prepare         start at a stage (Acquire, Prepare, Package, Publish) for the
                                                      named app, with the version the state recorded (--version
                                                      picks another): rebuild the bundle from the download on disk,
                                                      package the bundle on disk, publish a version already packaged
                               --force                redo stages already done for the current version
                               --dry-run              validate the publish without changing Intune
  evaluate --name <App> --version <v> [--assign me|<upn,...>] [--status Pending|InProgress|Approved|Rejected] [--notes ""...""]
                               take or update the evaluation of a published version (writes the state and an audit line)
  notify-test --to <address>   send a RunSummary-style test mail through the configured SMTP (really sends)
  undo-publish --name <App> [--version <v>] [--tenant <id>] [--force]
                               remove a published version from Intune (its evaluation assignment, then the app) and
                               forget it in state, so the next check republishes if the policy still wants it
                               --force                also remove assignments AlwaysBlue did not create
  serve                        run as a Windows service: every Scheduling.TickEvery (a minute), run the apps that are due
  version                      print the version

stages, in order: Discover, Acquire (download and verify), Prepare (bundle), Package (.intunewin), Publish, Notify

options
  --config <path>              alwaysblue.json to use (default: search)
  --verbose                    include verbose log lines on the console";

    public static async Task<int> Main(string[] args)
    {
        var a = new Args(args);
        if (a.Command is null or "help" or "--help" or "-h") { Console.WriteLine(Usage); return 0; }
        if (a.Command == "version") { Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3)); return 0; }

        AlwaysBlueConfig cfg;
        try { cfg = AlwaysBlueConfig.Load(a.Option("config")); }
        catch (Exception ex) { Console.Error.WriteLine($"Config: {ex.Message}"); return 2; }

        try { Directory.CreateDirectory(cfg.Paths.LogsPath); }
        catch (Exception ex) { Console.Error.WriteLine($"Logs folder {cfg.Paths.LogsPath}: {ex.Message}"); return 2; }
        // Logging.Level from the file (Verbose, Info, Warn, Error); --verbose on the command line wins.
        var level = a.Flag("verbose") ? LogLevel.Verbose : Enum.TryParse<LogLevel>(cfg.Logging.Level, ignoreCase: true, out var configured) ? configured : LogLevel.Info;
        // The one log that lives across runs rolls at 20 MB (AlwaysBlue.1.log … .5.log); the per-run logs are trimmed by Retention.
        using var file = new CmTraceFileLog(Path.Combine(cfg.Paths.LogsPath, "AlwaysBlue.log"), level, maxBytes: 20L * 1024 * 1024);
        var sinks = new List<IAbLog> { new ConsoleLog(level), file };
        EventLogSink? eventLog = null;
        if (cfg.Logging.EventLog && OperatingSystem.IsWindows())
        {
            eventLog = new EventLogSink(new CompositeLog(sinks.ToArray()));
            if (eventLog.Available) sinks.Add(eventLog);
        }
        using var eventLogLifetime = eventLog;
        var log = new CompositeLog(sinks.ToArray());
        Redactor.SetOrgPatterns(cfg.Logging.SensitivePatterns);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        try
        {
            return a.Command switch
            {
                "health" => await HealthAsync(cfg, log, cts.Token),
                "catalog" => CatalogCommand(cfg, a),
                "files" => FilesCommand(cfg, a),
                "tenants" => TenantsCommand(cfg),
                "discover" => await DiscoverAsync(cfg, log, a, cts.Token),
                "winget" => await WinGetCommandAsync(cfg, log, a, cts.Token),
                "metadata" => await MetadataCommandAsync(cfg, log, a, cts.Token),
                "status" => StatusCommand(cfg),
                "pin" => PinCommand(cfg, a),
                "history" => HistoryCommand(cfg, log, a),
                "forget" => ForgetCommand(cfg, log, a),
                "run" => await RunAsync(cfg, log, a, cts.Token),
                "evaluate" => EvaluateCommand(cfg, log, a),
                "notify-test" => await NotifyTestAsync(cfg, log, a, cts.Token),
                "undo-publish" => await UndoPublishAsync(cfg, log, a, cts.Token),
                "serve" => await ServeAsync(cfg, log, args),
                _ => Unknown(a.Command),
            };
        }
        catch (OperationCanceledException)
        {
            log.Warn("Stopped by the user", "Host");
            return 130;
        }
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"Unknown command '{cmd}'.");
        Console.WriteLine(Usage);
        return 2;
    }

    private static async Task<int> HealthAsync(AlwaysBlueConfig cfg, IAbLog log, CancellationToken ct)
    {
        var items = await HealthCheck.RunAsync(cfg, log, ct);
        var w = items.Max(i => i.Check.Length);
        foreach (var i in items)
        {
            var mark = i.Ok ? "ok  " : i.Warning ? "warn" : "FAIL";
            Console.WriteLine($"[{mark}] {i.Check.PadRight(w)}  {i.Detail}");
        }
        var failed = items.Count(i => !i.Ok && !i.Warning);
        Console.WriteLine(failed == 0 ? "Healthy." : $"{failed} check(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    private static int CatalogCommand(AlwaysBlueConfig cfg, Args a)
    {
        var result = new CatalogStore(cfg.Paths.ResolvedCatalogPath).LoadAll();
        var validateOnly = a.Positional(1) == "validate";
        if (!validateOnly)
        {
            Console.WriteLine($"{"Name",-32} {"Provider",-10} {"App",-32} {"Enabled",-8} {"Every",-8} Publish");
            foreach (var e in result.Entries)
                Console.WriteLine($"{e.Name,-32} {e.Source.Provider,-10} {e.Source.App,-32} {(e.Enabled ? "yes" : "no"),-8} {e.Schedule.Every,-8} {(e.Publish.Enabled ? "yes" : "no")}");
            Console.WriteLine($"{result.Entries.Count} app polic{(result.Entries.Count == 1 ? "y" : "ies")} in {cfg.Paths.ResolvedCatalogPath}");
        }
        foreach (var i in result.Issues)
            Console.WriteLine($"{i.Severity,-7} {i.Entry}: {i.FieldPath}: {i.Message}");
        return result.HasErrors ? 1 : 0;
    }

    private static async Task<int> DiscoverAsync(AlwaysBlueConfig cfg, IAbLog log, Args a, CancellationToken ct)
    {
        var names = a.Options("name");
        if (names.Count == 0) { Console.Error.WriteLine("discover needs --name <App>"); return 2; }
        using var pipeline = PipelineBuilder.Build(cfg, log, new LoggingJobSink(log, ct));
        var catalog = pipeline.Catalog.LoadAll();
        var code = 0;
        foreach (var name in names)
        {
            var entry = catalog.Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                // Not in the catalog: still useful - discover the raw Evergreen, AlwaysBlue, winget or Chocolatey app by name.
                var provider = a.Flag("winget") ? ProviderKind.WinGet : a.Flag("chocolatey") ? ProviderKind.Chocolatey : a.Flag("store") ? ProviderKind.Store : a.Flag("alwaysblue") ? ProviderKind.AlwaysBlue : ProviderKind.Evergreen;
                entry = new CatalogEntry { Name = name, DisplayName = name, Source = new SourceSpec { App = name, Provider = provider } };
                log.Info($"'{name}' is not in the catalog; querying {AppDiscoveryService.CommandFor(entry.Source.Provider)} directly", "Discover");
            }
            try
            {
                var all = await pipeline.Discovery.DiscoverAsync(entry.Source, new Progress<string>(s => log.Info(s, "Discover")), ct);
                // Selection is the module's job (Select-AlwaysBlueCandidate), the same call the Discover stage makes.
                var kind = SourceKinds.For(entry.Source.Provider);
                var sel = await pipeline.Host.InvokeAsync($@"
param($Name, $AppParams, $Select, $Where, $Scheme, $Pattern, $MinAge, $Ignore, $AfterInline, $AfterFile, $CatalogDir, $Provider)
$ErrorActionPreference = 'Stop'
$all = {kind.DiscoverExpression}
if ($AfterInline -or $AfterFile) {{ $all = @(Invoke-AlwaysBlueDiscoverScript -Candidates $all -Inline $AfterInline -File $AfterFile -CatalogDir $CatalogDir -Name $Name -Source $Provider -SourceApp $Name) }}
$s = $all | Select-AlwaysBlueCandidate -Select $Select -Where $Where -Scheme $Scheme -Pattern $Pattern -MinReleaseAgeDays $MinAge -Ignore $Ignore
[PSCustomObject]@{{ Reason = $s.Reason; Uri = $s.Candidate.URI; Version = $s.Candidate.Version }}",
                    new Dictionary<string, object?>
                    {
                        ["Name"] = entry.Source.App, ["AppParams"] = entry.Source.AppParams.Count > 0 ? entry.Source.AppParams : null,
                        ["Select"] = entry.Source.Select, ["Where"] = AlwaysBlue.Catalog.SelectFilter.ToPowerShell(entry.Source.Where), ["Scheme"] = entry.Version.Scheme.ToString(), ["Pattern"] = entry.Version.Pattern,
                        ["MinAge"] = entry.Source.MinReleaseAgeDays,
                        ["Ignore"] = entry.Version.Ignore.Count > 0 ? entry.Version.Ignore.ToArray() : null,
                        ["AfterInline"] = entry.Source.AfterDiscover?.Inline, ["AfterFile"] = entry.Source.AfterDiscover?.File,
                        ["CatalogDir"] = cfg.Paths.ResolvedCatalogPath, ["Provider"] = entry.Source.Provider.ToString(),
                    }, null, ct);
                var chosen = sel.Output.LastOrDefault();
                var reason = sel.HadErrors ? sel.ErrorText : chosen?.Str("Reason") ?? "no selection";
                var chosenUri = chosen?.Str("Uri");
                Console.WriteLine($"{entry.Name}: {all.Count} candidate(s); {reason}");
                foreach (var c in all.OrderByDescending(c => c.Version, StringComparer.OrdinalIgnoreCase).Take(20))
                    Console.WriteLine($"  {(chosenUri is not null && string.Equals(c.Uri, chosenUri, StringComparison.OrdinalIgnoreCase) ? "*" : " ")} {c.Version,-16} {c.Architecture ?? "",-6} {c.Type ?? "",-6} {c.Channel ?? c.Scope ?? "",-10} {c.Uri}");
                if (chosenUri is null) code = 1;
            }
            catch (AlwaysBlueException ex)
            {
                Console.WriteLine($"{entry.Name}: {ex}");
                code = 1;
            }
        }
        return code;
    }

    /// <summary>status: the overall state (StatusSummary) and each enabled app's schedule.</summary>
    private static int StatusCommand(AlwaysBlueConfig cfg)
    {
        var policies = new CatalogStore(cfg.Paths.ResolvedCatalogPath).LoadAll().Entries;
        var store = new JsonStateStore(cfg.Paths.StatePath);
        var states = store.ListApps().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var pins = new PinStore(cfg.Paths.StatePath).ReadAll();
        var now = DateTimeOffset.UtcNow;
        var summary = StatusSummary.Compute(policies, states, 0, pins, now);
        Console.WriteLine($"{summary.Word}: {summary.Title} ({summary.Detail})");
        Console.WriteLine();
        Console.WriteLine($"{"App",-28} {"Schedule",-28} {"Last run",-17} {"Next check",-17} {"Due now",-8} Pin");
        foreach (var e in policies.Where(p => p.Enabled).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            var s = states.TryGetValue(e.Name, out var st) ? st : new AppState { Name = e.Name };
            var decision = Scheduling.ScheduleEvaluator.Evaluate(e.Schedule, s, now);
            var pin = pins.TryGetValue(e.Name, out var rules) ? PinRules.Evaluate(rules).Describe(now) : "";
            string When(DateTimeOffset? d) => d is { } x ? x.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "-";
            Console.WriteLine($"{e.Name,-28} {Scheduling.ScheduleEvaluator.Describe(e.Schedule),-28} {When(s.LastRunUtc ?? s.LastCheckUtc),-17} {When(s.NextCheckUtc),-17} {(decision.Due ? "yes" : "no"),-8} {pin}");
            if (s.LastFailure is { } f) Console.WriteLine($"    last failure {When(f.Utc)} {f.Stage} [{f.Code}] {f.Message}");
        }
        return summary.Status == OverallStatus.Failed ? 1 : 0;
    }

    /// <summary>pin: hold an app back (PinStore), shared with the GUI and the service.</summary>
    private static int PinCommand(AlwaysBlueConfig cfg, Args a)
    {
        var name = a.Option("name");
        var pins = new PinStore(cfg.Paths.StatePath);
        if (name is null)
        {
            var all = pins.ReadAll();
            if (all.Count == 0) Console.WriteLine("No pins.");
            foreach (var (app, rules) in all.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                Console.WriteLine($"{app,-28} {PinRules.Evaluate(rules).Describe(DateTimeOffset.UtcNow)}  ({string.Join(", ", rules.Select(r => $"{r.Rule} by {r.By} {r.SetUtc.ToLocalTime():yyyy-MM-dd}"))})");
            return 0;
        }
        if (!new CatalogStore(cfg.Paths.ResolvedCatalogPath).LoadAll().Entries.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine($"No app policy named '{name}'.");
            return 2;
        }
        string? rule = a.Flag("all") ? PinRules.All
            : a.Option("until") is { } until ? (DateOnly.TryParseExact(until, "yyyy-MM-dd", out var d) ? PinRules.PauseUntil(d) : "<" + until)
            : a.Option("version");
        try
        {
            if (a.Flag("remove")) { pins.Remove(name, rule); Console.WriteLine(rule is null ? $"{name}: every pin removed." : $"{name}: pin {rule} removed."); }
            else if (rule is null) { Console.Error.WriteLine("pin needs --version <v>, --all or --until yyyy-MM-dd (or --remove)"); return 2; }
            else { pins.Add(name, rule); Console.WriteLine($"{name}: {pins.Verdict(name).Describe(DateTimeOffset.UtcNow)}."); }
        }
        catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); return 2; }
        return 0;
    }

    /// <summary>history: the operation history, newest first; --clear removes it (one app's with --name).</summary>
    private static int HistoryCommand(AlwaysBlueConfig cfg, IAbLog log, Args a)
    {
        if (a.Flag("clear"))
        {
            var app = a.Option("name");
            var gone = new HistoryStore(cfg.Paths.StatePath).Clear(app);
            log.Info($"history: {gone} line(s) cleared{(app is null ? "" : $" for {app}")} by {Environment.UserName}", "History");
            Console.WriteLine(gone == 0 ? "No history to clear." : $"{gone} history line(s) cleared{(app is null ? "" : $" for {app}")}.");
            return 0;
        }
        var take = int.TryParse(a.Option("take"), out var n) ? Math.Clamp(n, 1, 5000) : 50;
        var entries = new HistoryStore(cfg.Paths.StatePath).Read(take, a.Option("name"));
        if (entries.Count == 0) { Console.WriteLine("No history yet."); return 0; }
        Console.WriteLine($"{"When",-17} {"App",-24} {"Outcome",-10} {"Version",-24} {"Stage",-9} Summary");
        foreach (var e in entries)
        {
            var version = e.FromVersion is { } from && from != e.Version ? $"{from} -> {e.Version}" : e.Version ?? "";
            Console.WriteLine($"{e.Utc.ToLocalTime():yyyy-MM-dd HH:mm} {e.App,-24} {e.Outcome,-10} {version,-24} {e.Stage ?? "",-9} {(e.ErrorCode is null ? "" : $"[{e.ErrorCode}] ")}{e.Summary}");
        }
        return 0;
    }

    /// <summary>forget --name App [--version v] [--keep-files] [--force]: drop a version, or the whole app, from the state and the work folders.</summary>
    private static int ForgetCommand(AlwaysBlueConfig cfg, IAbLog log, Args a)
    {
        var name = a.Option("name");
        if (string.IsNullOrWhiteSpace(name)) { Console.Error.WriteLine("forget needs --name <App> [--version <v>]"); return 2; }
        var store = new JsonStateStore(cfg.Paths.StatePath);
        var catalogName = new CatalogStore(cfg.Paths.ResolvedCatalogPath).ReadAll().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))?.Name ?? name;
        var version = a.Option("version");
        var report = version is null
            ? StateCleanup.ForgetApp(cfg, store, catalogName, a.Flag("keep-files"), a.Flag("force"), log)
            : StateCleanup.ForgetVersion(cfg, store, catalogName, version, a.Flag("keep-files"), a.Flag("force"), log);
        foreach (var n in report.Notes) Console.WriteLine(n);
        foreach (var p in report.PathsRemoved) Console.WriteLine($"  removed {p}");
        if (report.PathsKept.Count > 0)
        {
            Console.WriteLine("Left in place (outside AlwaysBlue's work folder):");
            foreach (var p in report.PathsKept) Console.WriteLine($"  kept {p}");
        }
        Console.WriteLine($"{catalogName}{(version is null ? "" : " " + version)}: {report}");
        return report.DidAnything ? 0 : 1;
    }

    /// <summary>winget search &lt;words&gt;: winget's package index, the same list the Catalog shows as winget rows.</summary>
    private static async Task<int> WinGetCommandAsync(AlwaysBlueConfig cfg, IAbLog log, Args a, CancellationToken ct)
    {
        if (!string.Equals(a.Positional(1), "search", StringComparison.OrdinalIgnoreCase) || a.Rest(2).Trim().Length == 0)
        {
            Console.Error.WriteLine("usage: AlwaysBlueService winget search <words>");
            return 2;
        }
        if (!cfg.Metadata.Enabled) { Console.Error.WriteLine("Metadata.Enabled is false in alwaysblue.json: the winget index is not downloaded."); return 1; }
        var store = new Metadata.WinGetIndexStore(Metadata.MetadataHttp.Create(cfg.Proxy), cfg.Metadata.WinGetIndexUrl,
            Path.Combine(cfg.Paths.MetadataCachePath, "WinGet"), TimeSpan.FromHours(cfg.Metadata.RefreshHours), log);
        var index = await store.EnsureAsync(false, ct);
        if (index is null) { Console.Error.WriteLine($"No winget index: {store.LastError}"); return 1; }
        var limit = int.TryParse(a.Option("limit"), out var l) ? Math.Clamp(l, 1, 500) : 25;
        var hits = index.Search(a.Rest(2), limit);
        Console.WriteLine($"{"Package ID",-44} {"Latest",-18} Name");
        foreach (var p in hits) Console.WriteLine($"{p.Id,-44} {p.LatestVersion,-18} {p.Name}");
        Console.WriteLine($"{hits.Count} of {index.Packages.Count:N0} packages (index built {index.BuiltUtc:yyyy-MM-dd HH:mm} UTC)");
        return hits.Count > 0 ? 0 : 1;
    }

    /// <summary>
    /// metadata: what the Catalog shows for each app policy - its winget package (through the crosswalk), a
    /// description and an icon - fetched and cached as the GUI does, and the share of enabled apps that have both.
    /// </summary>
    private static async Task<int> MetadataCommandAsync(AlwaysBlueConfig cfg, IAbLog log, Args a, CancellationToken ct)
    {
        if (!cfg.Metadata.Enabled) { Console.Error.WriteLine("Metadata.Enabled is false in alwaysblue.json."); return 1; }
        using var pipeline = PipelineBuilder.Build(cfg, log, new LoggingJobSink(log, ct));
        var tooling = new CatalogTooling(pipeline.Host);
        var svc = Metadata.MetadataService.FromConfig(cfg, (id, version, token) => tooling.GetWinGetPackageInfoAsync(id, version, token), log);
        await svc.Index.EnsureAsync(false, ct);
        var names = a.Options("name");
        var entries = pipeline.Catalog.LoadAll().Entries
            .Where(e => names.Count == 0 || names.Any(n => string.Equals(n, e.Name, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (entries.Count == 0) { Console.Error.WriteLine("No app policies match."); return 1; }

        var confirmed = svc.Crosswalk.Read();
        var refresh = a.Flag("refresh");
        Console.WriteLine($"{"Policy",-28} {"Enabled",-8} {"winget package",-34} {"How",-10} {"Description",-12} Icon");
        int enabled = 0, complete = 0;
        foreach (var e in entries)
        {
            var app = Metadata.CatalogApps.FromPolicy(cfg, e);
            var m = await svc.GetAsync(app, refresh, confirmed, ct);
            var icon = await svc.GetIconAsync(m, ct);
            var how = m.Crosswalk switch
            {
                Metadata.CrosswalkState.Self => "itself",
                Metadata.CrosswalkState.Confirmed => "confirmed",
                Metadata.CrosswalkState.ConfirmedNone => "none",
                Metadata.CrosswalkState.Suggested => "suggested",
                _ => "unknown",
            };
            var iconText = icon is not null ? "yes" : m.IconUrl is not null ? "failed" : "no";
            Console.WriteLine($"{e.Name,-28} {(e.Enabled ? "yes" : "no"),-8} {m.WinGetId ?? "-",-34} {how,-10} {(m.HasDescription ? "yes" : "no"),-12} {iconText}");
            if (m.Error is not null) Console.WriteLine($"    {m.Error}");
            if (m.Details is { } d)
            {
                var set = new List<string>();
                if (d.Publisher is not null) set.Add("publisher");
                if (d.Description is not null) set.Add("description");
                if (d.Homepage is not null) set.Add("homepage");
                if (d.HasIcon) set.Add("icon (" + (d.IconKey is not null ? "icon list " + d.IconKey : d.Icon) + ")");
                Console.WriteLine("    set by hand in _metadata.json: " + string.Join(", ", set));
            }
            if (m.Crosswalk == Metadata.CrosswalkState.Unknown)
            {
                var match = svc.Match(app, confirmed);
                if (match.Suggestions.Count > 0)
                    Console.WriteLine("    possible: " + string.Join(", ", match.Suggestions.Take(3).Select(s => s.Package.Id)) + " (confirm one in the Catalog)");
            }
            if (e.Enabled)
            {
                enabled++;
                if (m.HasDescription && icon is not null) complete++;
            }
        }
        if (enabled > 0)
            Console.WriteLine($"Enabled apps with an icon and a description: {complete} of {enabled} ({complete * 100 / enabled}%).");
        Console.WriteLine($"Crosswalk: {svc.Crosswalk.Path}; cache: {cfg.Paths.MetadataCachePath}");
        return 0;
    }

    /// <summary>
    /// Where AlwaysBlue keeps its files, and each app's current download, bundle and package
    /// (from the state store; nothing runs). With --name, those apps only.
    /// </summary>
    /// <summary>The environment a run can meet, merged from alwaysblue.json and the policies' bundles, with its sources.</summary>
    private static int TenantsCommand(AlwaysBlueConfig cfg)
    {
        var entries = new CatalogStore(cfg.Paths.ResolvedCatalogPath).ReadAll().Where(f => f.Entry is not null).Select(f => f.Entry!).ToList();
        var known = BundleEnvironment.Collect(cfg, entries, new JsonStateStore(cfg.Paths.StatePath));
        static string Sources(IEnumerable<EnvironmentSource> s) => string.Join(", ", s.Select(x => x.ToString()).Distinct());

        Console.WriteLine($"Tenants ({known.Tenants.Count})");
        foreach (var t in known.Tenants)
            Console.WriteLine($"  {t.Tenant.Key,-38} {t.Tenant.Name,-28} {t.Tenant.AuthFlow,-16} {Sources(t.Sources)}");
        Console.WriteLine($"{Environment.NewLine}ConfigMgr sites ({known.Sites.Count})");
        foreach (var s in known.Sites)
            Console.WriteLine($"  {s.Site.Key,-8} {s.Site.AppFolder,-30} groups: {string.Join(", ", s.Site.DeploymentGroups),-30} {Sources(s.Sources)}");
        Console.WriteLine($"{Environment.NewLine}Domains ({known.Domains.Count})");
        foreach (var d in known.Domains)
            Console.WriteLine($"  {d.Domain.Key,-28} {d.Domain.IsDistPath,-40} {Sources(d.Sources)}");
        foreach (var n in known.Notes) Console.WriteLine($"{Environment.NewLine}note: {n}");
        Console.WriteLine($"{Environment.NewLine}Saved list: {cfg.ConfigPath ?? "no alwaysblue.json (defaults in effect)"}. Entries found only in a bundle are used for that app's runs; add them to the saved list in the GUI (Settings > Tenants) or in the file.");
        return 0;
    }

    private static int FilesCommand(AlwaysBlueConfig cfg, Args a)
    {
        var p = cfg.Paths;
        Console.WriteLine($"Data root   {p.ResolvedDataRoot}");
        Console.WriteLine($"Downloads   {Path.Combine(p.WorkPath, "Downloads")}\\<app>\\<version>");
        Console.WriteLine($"Bundles     {Path.Combine(p.WorkPath, "Bundles")}\\<app>\\<version>");
        Console.WriteLine($"Packages    {Path.Combine(p.WorkPath, "Output")}\\<app>");
        Console.WriteLine($"State       {p.StatePath}");
        Console.WriteLine($"Logs        {p.LogsPath}");
        Console.WriteLine($"Catalog     {p.ResolvedCatalogPath}");

        var names = a.Options("name");
        var state = new JsonStateStore(p.StatePath);
        var entries = new CatalogStore(p.ResolvedCatalogPath).ReadAll()
            .Where(f => names.Count == 0 || names.Contains(f.Name, StringComparer.OrdinalIgnoreCase))
            .ToList();
        foreach (var missing in names.Where(n => !entries.Any(f => string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase))))
            Console.WriteLine($"{Environment.NewLine}{missing}: not in the catalog");
        foreach (var f in entries)
        {
            var app = state.GetApp(f.Name);
            // The current version, else the newest version anything was kept for.
            var vs = (app.CurrentVersion is not null && app.Versions.TryGetValue(app.CurrentVersion, out var cur) ? cur : null)
                     ?? app.Versions.Values.Where(v => v.DownloadPath is not null || v.BundlePath is not null).OrderByDescending(v => v.DiscoveredUtc).FirstOrDefault();
            if (vs is null) { if (names.Count > 0) Console.WriteLine($"{Environment.NewLine}{f.Name}: nothing downloaded yet"); continue; }
            Console.WriteLine($"{Environment.NewLine}{f.Name} {vs.Version}");
            static string Mark(string? path) => path is null ? "(none)" : File.Exists(path) || Directory.Exists(path) ? path : $"{path} (gone)";
            Console.WriteLine($"  download  {Mark(vs.DownloadPath)}");
            Console.WriteLine($"  record    {RecordAgreement(vs)}");
            Console.WriteLine($"  bundle    {Mark(vs.BundlePath)}");
            Console.WriteLine($"  package   {Mark(vs.IntunewinPath)}");
            if (vs.Verifications.Count > 0)
            {
                var last = vs.Verifications[^1];
                Console.WriteLine($"  verified  {vs.Verifications.Count} time(s); last {last.Utc.ToLocalTime():yyyy-MM-dd HH:mm} ({last.How}, {last.Sha256[..Math.Min(12, last.Sha256.Length)]}…, {last.Size:N0} bytes)");
            }
        }
        return 0;
    }

    /// <summary>Whether the record beside the download (the file's own description) agrees with the state store.</summary>
    private static string RecordAgreement(VersionState vs)
    {
        if (vs.DownloadPath is null) return "(no download)";
        var record = DownloadRecord.Read(vs.DownloadPath);
        if (record is null) return File.Exists(DownloadRecord.PathFor(vs.DownloadPath)) ? $"{DownloadRecord.PathFor(vs.DownloadPath)} (does not parse)" : "(none beside the file; the next run writes it)";
        if (vs.Sha256 is null) return $"{record.Sha256} verified {record.VerifiedUtc:yyyy-MM-dd HH:mm} UTC; the state has no hash (the next run rebuilds it from the record)";
        return string.Equals(record.Sha256, vs.Sha256, StringComparison.OrdinalIgnoreCase)
            ? $"agrees with the state ({record.Sha256}, verified {record.VerifiedUtc:yyyy-MM-dd HH:mm} UTC on {record.Host})"
            : $"DIFFERS from the state: record {record.Sha256}, state {vs.Sha256} (the next run fetches the file again against the state's hash)";
    }

    private static async Task<int> RunAsync(AlwaysBlueConfig cfg, IAbLog log, Args a, CancellationToken ct)
    {
        var options = new RunOptions
        {
            Names = a.Options("name").Count > 0 ? a.Options("name").ToArray() : null,
            Force = a.Flag("force"),
            // --stage is the older spelling of --stop-after.
            StopAfter = a.Option("stop-after") ?? a.Option("stage"),
            StartAt = a.Option("from"),
            Version = a.Option("version"),
            DryRun = a.Flag("dry-run"),
        };
        if (options.Problem() is { } problem)
        {
            Console.Error.WriteLine(problem.Replace("StopAfter", "--stop-after").Replace("StartAt", "--from").Replace("Version", "--version"));
            return 2;
        }
        using var pipeline = PipelineBuilder.Build(cfg, log, new LoggingJobSink(log, ct));
        var run = await pipeline.RunAsync(options, ct);

        Console.WriteLine();
        Console.WriteLine($"{"App",-32} {"Outcome",-11} {"Version",-16} Detail");
        foreach (var s in run.Apps)
            Console.WriteLine($"{s.Name,-32} {s.Outcome,-11} {s.Version ?? "",-16} {(s.Outcome == State.AppOutcome.Failed ? $"{s.FailedStage} [{s.ErrorCode}] {s.Error}" : s.Detail ?? "")}");
        var withFiles = run.Apps.Where(s => s.DownloadPath is not null || s.BundlePath is not null || s.PackagePath is not null).ToList();
        if (withFiles.Count > 0)
        {
            Console.WriteLine();
            foreach (var s in withFiles)
            {
                Console.WriteLine(s.Name);
                if (s.DownloadPath is not null) Console.WriteLine($"  download  {s.DownloadPath}");
                if (s.BundlePath is not null) Console.WriteLine($"  bundle    {s.BundlePath}");
                if (s.PackagePath is not null) Console.WriteLine($"  package   {s.PackagePath}");
            }
        }
        foreach (var n in run.Notes) Console.WriteLine($"note: {n}");
        if (run.FatalError is not null) Console.WriteLine($"fatal: {run.FatalError}");
        Console.WriteLine($"Run {run.RunId}: {run.Succeeded} succeeded, {run.NothingNew} nothing new, {run.Skipped} skipped, {run.Failed} failed. Exit {run.ExitCode}.");
        return run.ExitCode;
    }

    /// <summary>
    /// evaluate --name App --version v [--assign me|a@x,b@x] [--status ...] [--notes "..."]: the technician's side of a
    /// NewVersion mail. "me" is the caller's UPN. Writes the version's record and one audit line to the log.
    /// </summary>
    private static int EvaluateCommand(AlwaysBlueConfig cfg, IAbLog log, Args a)
    {
        var name = a.Option("name");
        var version = a.Option("version");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(version)) { Console.Error.WriteLine("evaluate needs --name <App> --version <v>"); return 2; }
        EvaluationStatus? status = null;
        if (a.Option("status") is { } s)
        {
            if (!Enum.TryParse<EvaluationStatus>(s, ignoreCase: true, out var parsed)) { Console.Error.WriteLine("--status must be Pending, InProgress, Approved or Rejected"); return 2; }
            status = parsed;
        }
        var who = Evaluation.CurrentUserPrincipalName();
        var assign = Evaluation.ParseAssignees(a.Option("assign"), () => who);

        var store = new JsonStateStore(cfg.Paths.StatePath);
        var catalogName = new CatalogStore(cfg.Paths.ResolvedCatalogPath).ReadAll().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))?.Name ?? name;
        var state = store.GetApp(catalogName);
        if (!state.Versions.ContainsKey(version))
        {
            Console.Error.WriteLine(state.Versions.Count == 0
                ? $"{catalogName}: no version has been run yet"
                : $"{catalogName}: no version '{version}'; known: {string.Join(", ", state.Versions.Keys)}");
            return 1;
        }
        string changed;
        VersionState vs;
        try
        {
            // Under the state lock: a run saving this app at the same moment loses nothing, and neither does this.
            string? result = null;
            state = store.UpdateApp(catalogName, s =>
            {
                if (s.Versions.TryGetValue(version, out var target)) result = Evaluation.Apply(target, assign, status, a.Option("notes"), who, DateTimeOffset.UtcNow);
                return s;
            });
            if (result is null || !state.Versions.TryGetValue(version, out vs!)) { Console.Error.WriteLine($"{catalogName}: version '{version}' was forgotten meanwhile"); return 1; }
            changed = result;
        }
        catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); return 2; }
        log.Info($"evaluation: {who} set {catalogName} {version} to {vs.EvaluationStatus} ({changed})", "Evaluate");
        Console.WriteLine($"{catalogName} {version}: {vs.EvaluationStatus}; assigned to {(vs.AssignedTo.Count > 0 ? string.Join(", ", vs.AssignedTo) : "(nobody)")}");
        if (!string.IsNullOrEmpty(vs.EvaluationNotes)) Console.WriteLine(vs.EvaluationNotes);
        return 0;
    }

    /// <summary>notify-test --to address: the one place a mail is sent outside a run. Says what it will do, then does it.</summary>
    private static async Task<int> NotifyTestAsync(AlwaysBlueConfig cfg, IAbLog log, Args a, CancellationToken ct)
    {
        var to = a.Options("to").SelectMany(t => t.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)).Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        if (to.Count == 0) { Console.Error.WriteLine("notify-test needs --to <address>"); return 2; }
        if (string.IsNullOrWhiteSpace(cfg.Smtp.Host)) { Console.Error.WriteLine("SMTP not configured: set Smtp.Host (and Smtp.From) in alwaysblue.json"); return 2; }
        Console.WriteLine($"Sending a RunSummary test mail through {cfg.Smtp.Host}:{cfg.Smtp.Port} (STARTTLS {(cfg.Smtp.UseStartTls ? "on" : "off")}, {(string.IsNullOrWhiteSpace(cfg.Smtp.Credential) ? "anonymous" : "credential " + cfg.Smtp.Credential)})");
        Console.WriteLine($"  from {cfg.Smtp.From ?? "(default)"} to {string.Join(", ", to)}");
        using var pipeline = PipelineBuilder.Build(cfg, log, new LoggingJobSink(log, ct));
        var notify = new NotifyService(cfg, pipeline.Host, pipeline.State, log);
        var run = new RunRecord { RunId = "notify-test", StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-1), EndedUtc = DateTimeOffset.UtcNow };
        run.Apps.Add(new AppRunSummary { Name = "SampleApp", Outcome = AppOutcome.Succeeded, Version = "1.2.3", Detail = "test mail from AlwaysBlueService notify-test" });
        run.Notes.Add($"This is a test sent by {Environment.UserName} on {Environment.MachineName}; nothing ran.");
        try
        {
            var r = await notify.SendAsync(NotifyEvents.RunSummary, NotifyModel.ForRun(run), to, preview: false, ct);
            Console.WriteLine(r.Sent ? $"Sent: {r.Subject}" : $"Not sent: {r.Detail}");
            return r.Sent ? 0 : 1;
        }
        catch (AlwaysBlueException ex)
        {
            Console.Error.WriteLine($"Not sent: {ex}");
            return 1;
        }
    }

    /// <summary>
    /// undo-publish: every Intune app the state store remembers for the version (--version, else the current one) is
    /// removed through Undo-AlwaysBluePublish (its evaluation assignment, then the app; --force also takes assignments
    /// AlwaysBlue did not create), then forgotten: PublishIds / Published entries go, and the Publish stage record is
    /// cleared once nothing of the version is left in any tenant, so the next check republishes if the policy still wants it.
    /// </summary>
    private static async Task<int> UndoPublishAsync(AlwaysBlueConfig cfg, IAbLog log, Args a, CancellationToken ct)
    {
        var name = a.Option("name");
        if (name is null) { Console.Error.WriteLine("undo-publish needs --name <App>"); return 2; }
        var store = new JsonStateStore(cfg.Paths.StatePath);
        var state = store.GetApp(name);
        var version = a.Option("version") ?? state.CurrentVersion
                      ?? state.Versions.Values.Where(v => v.PublishIds.Count > 0).OrderByDescending(v => v.DiscoveredUtc).FirstOrDefault()?.Version;
        if (version is null || !state.Versions.TryGetValue(version, out var vs))
        {
            Console.Error.WriteLine($"{name}: no version {(version is null ? "" : $"'{version}' ")}in the state store");
            return 1;
        }
        var tenantFilter = a.Option("tenant");
        var targets = vs.PublishIds
            .Select(kv => (Key: kv.Key, Parts: kv.Key.Split(':', 3), Id: kv.Value))
            .Where(x => x.Parts.Length == 3 && x.Parts[0] == "Intune" && !string.IsNullOrWhiteSpace(x.Id)
                        && (tenantFilter is null || x.Parts[1].Equals(tenantFilter, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (targets.Count == 0)
        {
            Console.WriteLine($"{name} {version}: nothing recorded as published{(tenantFilter is null ? "" : $" in tenant {tenantFilter}")}");
            return 1;
        }
        var entry = new CatalogStore(cfg.Paths.ResolvedCatalogPath).LoadAll().Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        var evaluationGroup = entry?.Assignment.EvaluationGroup;
        var force = a.Flag("force");

        using var pipeline = PipelineBuilder.Build(cfg, log, new LoggingJobSink(log, ct));
        var code = 0;
        var removed = new List<string>();
        foreach (var t in targets)
        {
            var tenant = t.Parts[1];
            var appName = t.Parts[2];
            var r = await pipeline.Host.InvokeAsync(@"
param($TenantId, $AppId, $EvaluationGroup, $Force, $Tenants, $Secrets, $DpapiPath)
$ErrorActionPreference = 'Stop'
$p = @{ TenantId = $TenantId; AppId = $AppId; Tenants = $Tenants; Secrets = $Secrets; DpapiPath = $DpapiPath }
if ($EvaluationGroup) { $p['EvaluationGroup'] = $EvaluationGroup }
if ($Force) { $p['Force'] = $true }
Undo-AlwaysBluePublish @p
", new Dictionary<string, object?>
            {
                ["TenantId"] = tenant, ["AppId"] = t.Id, ["EvaluationGroup"] = evaluationGroup, ["Force"] = force,
                ["Tenants"] = PublishStage.TenantParameters(cfg), ["Secrets"] = PublishStage.SecretsParameter(cfg), ["DpapiPath"] = PublishStage.DpapiPath(cfg),
            }, new Progress<string>(s => log.Info(s, "Undo")), ct);
            foreach (var w in r.Warnings) log.Warn($"{name}: {w}", "Undo");
            if (r.HadErrors)
            {
                var ex = PsErrors.ToException(r, ErrorCodes.PublishRollbackFailed, "Undo-AlwaysBluePublish");
                Console.WriteLine($"{name} {version}: {appName} ({t.Id}) in tenant {tenant}: {ex}");
                code = 1;
                continue;
            }
            removed.Add(t.Key);
            var detail = r.Output.LastOrDefault(x => x.Str("Status") is not null)?.Str("Detail") ?? "removed";
            Console.WriteLine($"{name} {version}: {appName} ({t.Id}) in tenant {tenant}: {detail}");
            log.Info($"{name} {version}: undo-publish {appName} ({t.Id}) in tenant {tenant}: {detail}", "Undo");
        }
        // Forgotten under the state lock, so a run saving this app meanwhile loses nothing.
        var cleared = false;
        store.UpdateApp(name, s =>
        {
            if (!s.Versions.TryGetValue(version, out var v)) return s;
            foreach (var key in removed) { v.PublishIds.Remove(key); v.Published.Remove(key); }
            if (v.PublishIds.Count == 0 && v.Stages.Remove(StageNames.Publish)) cleared = true;
            return s;
        });
        if (cleared) Console.WriteLine($"{name} {version}: Publish stage cleared; the next check republishes if the policy still wants it");
        return code;
    }

    private static async Task<int> ServeAsync(AlwaysBlueConfig cfg, IAbLog log, string[] args)
    {
        // A service checks itself before its first tick: a broken configuration would fail every run quietly, and an
        // interactive tenant sign-in has no desktop to appear on. Event 1200 says why it did not start.
        var issues = cfg.Validate().Concat(cfg.UnattendedIssues()).ToList();
        if (issues.Count > 0)
        {
            log.Error("The service did not start: the configuration is invalid for unattended runs: " + string.Join("; ", issues), "Service");
            return 2;
        }
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(args);
        builder.Services.AddWindowsService(o => o.ServiceName = "AlwaysBlue");
        builder.Services.AddSingleton(cfg);
        builder.Services.AddSingleton(log);
        builder.Services.AddHostedService<TickWorker>();
        using var host = builder.Build();
        await host.RunAsync();
        return 0;
    }
}

/// <summary>The service loop: every TickEvery (30 s at least), run the apps that are due, if any. A tick never overlaps the previous one.</summary>
public sealed class TickWorker : BackgroundService
{
    private readonly AlwaysBlueConfig _cfg;
    private readonly IAbLog _log;

    public TickWorker(AlwaysBlueConfig cfg, IAbLog log)
    {
        _cfg = cfg;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tick = _cfg.Scheduling.TryTick(out var t) && t > TimeSpan.Zero ? t : TimeSpan.FromMinutes(1);
        // A tick only reads the catalog and the state; a run (lock, logs, a run record) starts when an app is due.
        if (tick < TimeSpan.FromSeconds(30)) tick = TimeSpan.FromSeconds(30);
        _log.Info($"AlwaysBlue service started; looking for due apps every {tick}", "Service");
        using var pipeline = PipelineBuilder.Build(_cfg, _log, new LoggingJobSink(_log, stoppingToken));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var due = pipeline.Orchestrator.DueNow();
                if (due.Count > 0)
                {
                    _log.Info($"Due now: {string.Join(", ", due)}", "Service");
                    // A run that passes MaxRuntimeMinutes is stopped (its apps retry in their slots), not waited on forever.
                    var limit = TimeSpan.FromMinutes(_cfg.Scheduling.MaxRuntimeMinutes);
                    using var runLimit = new CancellationTokenSource(limit);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, runLimit.Token);
                    var run = await pipeline.RunAsync(new RunOptions(), linked.Token);
                    if (runLimit.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
                        _log.Warn($"Run {run.RunId} stopped after {limit.TotalMinutes:0} minutes (Scheduling.MaxRuntimeMinutes); its apps retry in their slots", "Service");
                    // Due at the tick but none left when the run looked (another run took them): the line says when the next one is.
                    var idle = run.Notes.FirstOrDefault(n => n.StartsWith(RunOrchestrator.NothingDuePrefix, StringComparison.Ordinal));
                    _log.Info(idle is null ? $"Tick done: exit {run.ExitCode}" : $"Tick done: exit {run.ExitCode}. {idle}", "Service");
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _log.Exception("Tick failed", ex, "Service"); }
            try { await Task.Delay(tick, stoppingToken); } catch (OperationCanceledException) { break; }
        }
        _log.Info("AlwaysBlue service stopping", "Service");
    }
}

/// <summary>Tiny argument reader: command, --flags, --option value (repeatable), positionals.</summary>
public sealed class Args
{
    private readonly List<string> _positional = new();
    private readonly Dictionary<string, List<string>> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public Args(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var name = arg[2..];
                var eq = name.IndexOf('=');
                if (eq > 0) { Add(name[..eq], name[(eq + 1)..]); continue; }
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) { Add(name, args[++i]); continue; }
                _flags.Add(name);
            }
            else _positional.Add(arg);
        }
    }

    private void Add(string name, string value)
    {
        if (!_options.TryGetValue(name, out var list)) _options[name] = list = new List<string>();
        list.Add(value);
    }

    public string? Command => _positional.Count > 0 ? _positional[0].ToLowerInvariant() : null;
    public string? Positional(int index) => index < _positional.Count ? _positional[index] : null;
    /// <summary>Every positional argument from <paramref name="index"/> on, joined by spaces ("search google chrome").</summary>
    public string Rest(int index) => string.Join(' ', _positional.Skip(index));
    public bool Flag(string name) => _flags.Contains(name) || (_options.TryGetValue(name, out var l) && l.Any(v => v.Equals("true", StringComparison.OrdinalIgnoreCase)));
    public string? Option(string name) => _options.TryGetValue(name, out var l) ? l.LastOrDefault() : null;
    public IReadOnlyList<string> Options(string name) => _options.TryGetValue(name, out var l) ? l : Array.Empty<string>();
}
