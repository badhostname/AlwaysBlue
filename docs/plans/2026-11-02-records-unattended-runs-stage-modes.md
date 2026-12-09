# Plan: download records, unattended runs, stage-only runs

Written 2026-11-02 from the review of the same day. Three workstreams, in the
order they are built. Each item names the files it touches and the test that
proves it. The boundary holds throughout: PowerShell does the work a
technician could repeat by hand (writing and reading a download record,
proving a file against it); C# orchestrates (when to repair, what to save,
which stages to run).

## A. The download and the state are two sources of truth

Today the state (`State\apps\<App>.json`) is the only description of a
download: delete the file and nothing notices; delete the state and the file
is downloaded again (unless the source publishes a hash); replace the file and
the next run quietly overwrites the recorded hash. The fix makes the download
folder self-describing and makes every run check one side against the other.

### A1. A record beside every download

`Work\Downloads\<App>\<version>\<installer>.alwaysblue.json`, written by
Acquire once `Test-AlwaysBlueDownload` has passed:

```json
{ "App": "7zip", "AlwaysBlueId": "…", "Version": "25.01", "DotVersion": "25.01",
  "Source": "WinGet", "SourceApp": "7zip.7zip", "Uri": "https://…", "Filename": "7z2501-x64.msi",
  "Sha256": "…", "Size": 1234567, "Signer": "Igor Pavlov", "SignerThumbprint": "…",
  "ProductCode": "{…}", "VerifiedUtc": "2026-11-02T14:00:00Z", "RunId": "…", "Host": "PKG01" }
```

- `Write-AlwaysBlueDownloadRecord` / `Read-AlwaysBlueDownloadRecord` (Pipeline
  module, Public; Pester in `Download.Tests.ps1`). The record never holds a secret.
- `AcquireStage` writes it after a verified download or a re-verification.
- Retention already deletes the whole version folder, so the record goes with
  its file.

### A2. Repair from whichever side survives (every run, current version)

| Found | Done |
| --- | --- |
| State says Acquire done, file gone | Discover no longer answers "Already at X": it resumes at Acquire. Acquire fetches the file again and **requires the recorded hash** (`-RecordedSha256`: a different file is an AB3002 integrity failure, quarantined). |
| File present, state gone (or the version unknown) | Acquire reads the record beside the file, verifies the file against it, and rebuilds the version state (hash, size, signer, product code, discovery time) from it: nothing is downloaded. Prepare's "previous bundle" lookup falls back to the bundle markers in `Work\Bundles` when the state names none. |
| File present but its hash differs from the state's | The file is quarantined (`State\quarantine\<App>\<version>\`), a warning is logged, and the download is fetched again against the recorded hash. |
| Record and state disagree | The state is the newer description; the record is rewritten. |

Files: `DiscoverStage.UnfinishedStage` (a missing download is unfinished),
`AcquireStage`, `Test-AlwaysBlueDownload -RecordedSha256`, `PrepareStage.FindPreviousBundle`.
Tests: `DownloadRecordTests` (Core, against a scratch data root and a fake
host), `Download.Tests.ps1` (Pester), `ResumeTests`.

### A3. Hash history

- `VersionState.Verifications`: one line per time the file was proven
  (`Utc, Sha256, Size, Signer, RunId, Host, How`: Downloaded, Reverified,
  Reused, Repaired, Rebuilt). The latest also stays in the flat `Sha256`/`Size`
  fields, so nothing that reads them changes.
- `HistoryEntry.Sha256` and `Size` on every history line of a run that
  acquired a version.
- `AlwaysBlueService files --name X` shows the record and whether it agrees with the state.

### A4. Clearing

- `StateCleanup` (Core service, tested): forget one version (state entry,
  download, bundle, package; the quarantine stays), forget an app (every
  version, the app's state file, its work folders; the catalog policy stays),
  clear the history (all, or one app's). Published versions are refused unless
  `--force`: forgetting one would lose the Intune app ids `undo-publish` needs.
- CLI: `AlwaysBlueService forget --name <App> [--version <v>] [--keep-files] [--force]`
  and `AlwaysBlueService history --clear [--name <App>]`.
- GUI: policy editor More menu "Forget version…" and "Forget this app's
  history…" (confirm dialogs say exactly what goes), Runs history "Clear
  history…". Help keys for each.

## B. Unattended runs

### B1. Timeouts

- `Scheduling.StageTimeoutMinutes` (default 60): the orchestrator cancels a
  stage that runs longer (AB1002 transient, so a scheduled slot retries it).
  `RunspaceHost.InvokeAsync` already honours cancellation with `BeginStop`.
- `Invoke-AlwaysBlueDownload`: `Timeout` (connect, 60 s) and
  `ReadWriteTimeout` (2 min without a byte) on the request, so a stalled
  socket fails instead of waiting forever.
- The service cancels a run that passes `MaxRuntimeMinutes` (the stale-lock
  age) instead of waiting on it.

### B2. Lost updates between a run and a technician

- `IStateStore.UpdateApp(name, Action<AppState>)`: read, change, write under
  a cross-process named mutex (`Global\AlwaysBlue.State.<hash of the root>`).
  Every technician-side write (evaluate, undo-publish, the GUI's Evaluation
  dialog, forget) uses it.
- The orchestrator's final save merges: it reloads the file and keeps the
  disk's evaluation fields (`AssignedTo, AssignedAt, EvaluationStatus,
  EvaluationNotes`) for every version, since runs never set those; everything
  else is the run's. Test: an evaluation saved while a fake stage runs survives.

### B3. A dedicated Event Viewer log

- Log `AlwaysBlue` (Applications and Services Logs), source `AlwaysBlue`.
  A source already registered in the Application log keeps working with a
  one-time warning that says how to move it.
- Event ids, in `EventIds` (pure, tested):
  1000 run started · 1001 run finished, all well · 1002 run finished with
  failures (Warning) · 1003 run could not start (Error) · 1100 service started ·
  1101 service stopping · 1200 configuration invalid · 1300 crash recovered ·
  2000 other warning · 3100 transient (AB1) · 3200 provider (AB2) · 3300
  integrity (AB3) · 3400 validation (AB4) · 3500 publish (AB5) · 3900 fatal (AB9) ·
  3000 other error.
- `Install-AlwaysBlueService.ps1` creates the log and source; the runbook
  says which ids to alert on.

### B4. The service checks itself at start

- `serve` validates the configuration before the first tick and refuses to
  start (exit 2, event 1200) when it is invalid, or when `Features.Publish` is
  on and a tenant uses an interactive sign-in (`Interactive`, `DeviceCode`):
  a service has no desktop.
- `health` gains "Free space" (the data root's drive, warn under
  `Retention.MinFreeSpaceGB`, default 5) and "Tenant sign-in" (every tenant's
  flow is unattended when Publish is on).
- Acquire refuses to start a download that would leave less than
  `MinFreeSpaceGB` (AB1 transient: the slot retries once space is freed).

### B5. Crash recovery as documented

`AppState.RunInProgress` (run id) and `PreviousRunUtc` are written with
`LastRunUtc` at the start of an app's run and cleared at the end. At the start
of every run, an app still marked in progress by a run that is not this one is
a crashed run: `LastRunUtc` goes back, the failure is counted against the slot
(so Daily and Weekly apps retry twice, 15 minutes apart, as AGENTS.md says),
event 1300 is written. Test in `SchedulingTests`.

### B6. The rest

- `Logs\AlwaysBlue.log` rolls at 20 MB (`AlwaysBlue.1.log` … `.5.log`).
- An AB9 (fatal) app failure ends the run: the other apps are cancelled and
  the run's exit code is 2, as `Errors.cs` says.
- `Logging.Level` is honoured; `--verbose` still overrides it.
- `Install-AlwaysBlueService.ps1`'s doc says PT1M, the real default.
- `NotYetImplementedStage` is deleted; README no longer claims ConfigMgr
  publishing or seven verbs.

Out of scope here, noted for later: refreshing a Graph token during a
publish pass longer than an hour; re-reading `alwaysblue.json` without a
restart; a Host test project.

## C. Stage-only runs

`RunOptions.StartAt` (Acquire, Prepare, Package, Publish) and
`RunOptions.Version`. With `StartAt`, Discover does not run: the version comes
from the state (`Version`, else the current one) and the context is rebuilt
from what the state recorded: the candidate (uri, file name, hash, size), the
verified download (hashed again), the bundle, the package. Stages before
`StartAt` are marked skipped ("not requested"); `Force` makes the rest run
again even when they finished before.

| Mode | CLI | GUI |
| --- | --- | --- |
| Discover only | `run --stop-after Discover` (unchanged) | — |
| Download only (one app) | `run --name X --stop-after Acquire` | Policy editor › run variants › "Download latest (no bundle)" |
| Bundle and package from the download on disk | `run --name X --from Prepare --stop-after Package [--version v]` | "Rebuild bundle and package" |
| Package from the bundle on disk | `run --name X --from Package --stop-after Package` | — (same menu, "Rebuild package") |
| Publish a version already packaged | `run --name X --from Publish --version v` | "Publish this version…" (confirm; the sign-in gate applies) |

Files: `Stages.cs` (`RunOptions`), `RunOrchestrator` (`LoadRecordedVersion`),
`Program.cs` (`--from`, `--version`), `RunsViewModel`/`PolicyEditorViewModel`,
`AppsView.xaml`, help keys. Tests: `StageModeTests` (Core: a fake Acquire sees
the recorded candidate; Publish-only refuses an unknown version; Discover never
runs), GUI render of the menu.

## Order and checks

A1 → A2 → A3 → A4 → B2 → B5 → B1 → B3 → B4 → B6 → C. `scripts/Test-Change.ps1`
after each workstream; the help scan stays at its baseline.
