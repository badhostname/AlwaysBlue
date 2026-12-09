# Recover a failed run

Goal: understand why an app failed, fix the cause, and get the version through.
One app failing never stops the others; the run summary (Runs, the CLI's table,
the Failure mail) names the stage and the error code.

## Where to look

- **Runs view**: the app's card shows the stage and the message; the run's log
  link opens the CMTrace log (`<data root>\Logs\AlwaysBlue.log`).
- **Apps view**: the status pill's tooltip repeats the last error; the Files
  card shows what was produced before the failure.
- `AlwaysBlueService files --name <App>` prints the same paths; `(gone)` marks a file
  that was cleaned up.

## By error code

| Code | Meaning | What to do |
|---|---|---|
| AB1xxx | Network: download, vendor API, Graph throttling | Nothing, usually: discovery and download are retried twice in the run and again at the next check. Check the proxy (`Proxy.Url` in alwaysblue.json) when every app fails. |
| AB2xxx | The app function returned nothing, an unparsable version, or GitHub's rate limit | Run `AlwaysBlueService discover --name <App>` to see what comes back. Fix the filter (Apps > What to download > *Choose from versions…*) or the app function. Three in a row mark the app Degraded; it keeps being checked. For rate limits set `GitHubToken`. |
| AB3xxx | Integrity: hash, signature or installer version mismatch (AB3005: set the policy's Installer version check to Warn or Ignore when the vendor never keeps it in step) | The file is in `<data root>\State\quarantine\<App>\<version>` and is **not** fetched again by the schedule. Compare with the vendor's published hash; if the vendor re-released, press *Run now* (it forces a fresh download); if the signer changed, update Signer subjects after checking the certificate. |
| AB4xxx | Validation: the policy, a Prepare step, the bundle, Wrapp's config check, a path too long | The message names the field, step or file. Fix the policy or the template bundle and press *Run now*. The half-built bundle stays under `Work\Bundles\<App>\<version>` for inspection. AB4006 = a path of 260 characters or more: shorten `DataRoot` or the bundle. |
| AB5xxx | Publish: Graph error, name collision, distribution failure | The bundle and package are kept; publish is retried at the next check. A collision ("already in Intune") is recorded as published, not as a failure. `AlwaysBlueService undo-publish --name <App>` removes an evaluation app that must not stay. |
| AB9xxx | Fatal: configuration, lock, secrets, missing module | Fix alwaysblue.json or the secret store; `AlwaysBlueService health` lists what is wrong. A stale `State\run.lock` (a crashed run) is ignored after `Scheduling.MaxRuntimeMinutes`; delete it to run sooner. |

## Resume rules

- A version whose later stage failed is **resumed** at the next check: the
  verified download and the prepared bundle are reused, only the failed stage
  and the ones after it run again.
- *Run now* (`AlwaysBlueService run --name <App> --force`) redoes every stage for the
  current version, including a fresh download, and ignores the schedule.
- *Build package (no publish)* (the arrow beside *Run now*; `--stop-after Package`) is the safe way to
  test a fix; publishing then happens at the next scheduled check.
- A **paused** app only checks for versions; nothing is downloaded until it
  is resumed.

## When the run itself did not start

Exit code 2 and a `fatal:` line: another run holds the lock, the configuration
is invalid, or the PowerShell host could not load the modules. `alwaysblue
health` shows which; the service log (Event Viewer, source AlwaysBlue, when
`Logging.EventLog` is on) has the same line.
