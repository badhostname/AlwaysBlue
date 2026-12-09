# AlwaysBlue: instructions for coding agents

`CLAUDE.md` points here. This file is for any agent (Claude Code, Copilot,
Codex) and for people new to the code. README.md is the user-facing overview.

AlwaysBlue keeps applications up to date for Intune: find new versions
(Evergreen, winget, Chocolatey and its own app functions), download and verify them, prepare a
Wrapp bundle, package an `.intunewin`, publish to an evaluation group, notify
technicians, track the evaluation. It never installs software on the machine
it runs on.

## The boundary: PowerShell does the work, C# orchestrates

- **PowerShell owns everything a technician might run or change by hand.**
  `modules/AlwaysBlue.Apps` holds the app functions (Evergreen's pattern).
  `modules/AlwaysBlue.Sources.WinGet` reads winget packages from the
  winget-pkgs manifests on GitHub (no winget on the machine).
  `modules/AlwaysBlue.Sources.Chocolatey` reads the community feed and the
  vendor download each nupkg's install script or VERIFICATION.txt names
  (parsed with PowerShell's AST, never run). `modules/AlwaysBlue.Sources.Store`
  reads Microsoft Store apps from StoreEdge; they are never downloaded.
  `modules/AlwaysBlue.Pipeline` holds the stages as cmdlets: selection,
  version policy, download verification, the bundle upgrade, the Prepare
  steps, packaging, publishing, notifications.
- **C# owns orchestration only**: catalog and config models, state, scheduling,
  the run orchestrator, the runspace host, logging, the CLI and service
  (`AlwaysBlue.Host`), and the WPF GUI. A stage adapter in
  `src/AlwaysBlue.Core/Pipeline/*Stage.cs` calls a cmdlet and maps its result.
- Every source returns Evergreen-shaped objects (Version, URI, Architecture,
  Type, Sha256, Date...) that `VersionCandidateMapper` reads. Its commands and
  capabilities are registered once in `src/AlwaysBlue.Core/Sources/SourceKinds.cs`;
  stages, CLI and GUI ask the registry, never branch on the kind.
- The Catalog's metadata (what an app is, not how it updates) is C# in
  `src/AlwaysBlue.Core/Metadata/`: winget's package index, the crosswalk,
  the icon list the organisation maintains (`catalog\_icons.json`, started from
  UniGetUI's; never downloaded unless `Metadata.IconDatabaseUrl` names another),
  the icon cache, and a package's description from winget's CDN (`WinGetCdn`:
  the merged manifest, as winget and UniGetUI read it; no PowerShell, no GitHub).
  When the CDN cannot be read, the Catalog falls back to the module's
  `Get-AlwaysBlueWinGetPackageInfo` (winget-pkgs on GitHub). Details technicians
  set by hand (`catalog\_metadata.json`, `_media\`) come before all of it. Runs
  download none of it; the one thing they read is an icon file already on disk,
  for the bundle (`BundleIcon`).
- New stage behaviour goes into the Pipeline module (Pester-tested), never
  into C#. A new bundle manipulation is a new declarative Prepare verb
  (`Private/Steps/Invoke-AlwaysBluePrepareStep<Verb>.ps1`), not app-specific code.

## Build, test, format

Run from the repo root. Only Windows PowerShell 5.1 is assumed (no `pwsh`).

```powershell
dotnet build AlwaysBlue.slnx
powershell -File scripts/Test-Change.ps1              # build, format check, the suites for what changed
powershell -File scripts/Test-Change.ps1 -Suite All   # everything CI runs on Windows PowerShell
powershell -File scripts/Invoke-Format.ps1            # fix C# whitespace (ported files left alone)
```

Individual suites:

```powershell
dotnet test tests/AlwaysBlue.Core.Tests
dotnet test tests/AlwaysBlue.GUI.Tests                # off-screen view renders + help-key contract
powershell -File tests/AlwaysBlue.Apps.Tests/Invoke-Tests.ps1       # Pester + PSScriptAnalyzer
powershell -File tests/AlwaysBlue.Pipeline.Tests/Invoke-Tests.ps1   # Pester + PSScriptAnalyzer
powershell -File tests/AlwaysBlue.Sources.Tests/Invoke-Tests.ps1    # winget source, offline
```

**Before handing work back, run `scripts/Test-Change.ps1` and report its
summary table.** If a suite fails, say which and why; do not route around it.

### Formatting

CI fails on any C# whitespace difference from `.editorconfig`
(`scripts/Invoke-Format.ps1 -Check`). Files whose first five lines say
`Ported from Unwrapped` or `Ported from Wrapp` are excluded: they stay
near-verbatim so upstream fixes can be ported by diff. Never reformat them.
`scripts/Install-GitHooks.ps1` installs a pre-commit hook that runs the check.
Line endings are LF everywhere (`.gitattributes`).

## Conventions

**PowerShell**
- Windows PowerShell 5.1 compatible: no `?.`, `??`, ternaries, `-Parallel`,
  or `ForEach-Object -Parallel`. `$PSScriptRoot` is empty inside `param()`
  defaults; resolve paths in the body. `Add-Type` compiles C# 5 (no `=>` members).
- Names are `Verb-AlwaysBlue<Noun>`. App functions follow Evergreen exactly:
  `Get-AlwaysBlueApp -Name X` dot-sources `Apps/Get-X.ps1` with `Manifests/X.json`.
  A vendor with no feed uses the module's own helpers (`Private/`, adapted from
  the HoC UpdaterCore scripts; module README "Helpers for a vendor without a
  feed"): `Resolve-AlwaysBlueDownloadUri` (a link's final address, file name,
  size and date, body never read; `Apps/Get-AWSWickr.ps1`),
  `Get-AlwaysBlueWebVersion` and `Get-AlwaysBlueWebLink` (a version or a
  download link read off a page; such a function is `Fragile`). App functions
  are dot-sourced at call time, so a Pester test mocks a helper in
  `InModuleScope` and calls `Get-AlwaysBlueApp`, never the function by name.
- One `AlwaysBlue.Result` object per cmdlet. Failures throw with an
  `ErrorId` that is an AB code and a message prefixed `[ABnnnn]`
  (`New-AlwaysBlueErrorRecord`). Classes, from `src/AlwaysBlue.Core/Pipeline/Errors.cs`:
  AB1 transient (retried), AB2 provider (counts toward Degraded), AB3 integrity
  (quarantined, never retried automatically), AB4 validation (app skipped until
  fixed), AB5 publish (bundle kept, retried), AB9 fatal (run ends, exit 2).
- A function returning a one-element array unrolls to a scalar: callers wrap
  with `@()`. Do not use the leading-comma trick. Never name a variable `$matches`.
  Never use `Invoke-Expression` (the analyzer refuses it).

**C#**
- .NET 8, nullable on, implicit usings, file-scoped namespaces for new files.
- GUI async work follows Unwrapped: `BackgroundJobTracker` + `JobHandle`,
  `Task.Run` + `UiProgress`, `SafeFireAndForget`, cancellation tokens. Never
  block the WPF dispatcher.
- Job cards' times come from one monotonic clock (`SystemClock.Timestamp`) and
  read as `Services/DurationText` (whole seconds while running, tenths once
  finished). The tracker's clock ticks only while an element with
  `helpers:JobClock.Tracker` is visible, timed to the next text change; no
  other timer drives card or step times (`JobClockTests`).
- In-process `PowerShell.BeginInvoke` with an output collection never
  completes here; `RunspaceHost` runs synchronous `Invoke` on a worker thread.

**GUI (WPF, WPF-UI Fluent, CommunityToolkit.Mvvm)**
- Every tooltip and info icon uses a key from `src/AlwaysBlue.GUI/Help/HelpContent.xaml`
  (`{StaticResource Help.X}` or `HelpKey="Help.X"`). `HelpKeyContractTests`
  fails on a missing key. Help text is plain words for technicians: say what
  the thing does and when to use it.
- Use assembly-qualified pack URIs (`/AlwaysBlue;component/Assets/...`);
  root-relative ones break under the test host.
- Colours come from theme brushes (`Foundation/Themes/Dark.xaml`, `Light.xaml`),
  never literal colours in a view. A status word is a `views:StatusBadge`
  (tone from `Services/StatusTones.cs`, brushes `Status<Tone>Bg/FgBrush`), the
  same in Apps, Runs, Home and the nav bubbles; `Compact="True"` for an icon's corner.
  A glyph or number inside a small circle is a `views:InkCenteredText` (it centres
  the drawn ink, not the text line box, which sits off-centre); `BadgeCenteringTests`
  measures it.
- A view header's counts go in `ViewHeader.Subtitle` (`**n**` is bold), not in
  a TextBlock in the toolbar. A list's filter rules live in
  `ViewModels/ListFilters.cs` (unit-tested in `ListFilterTests`), never in XAML.
  Typing in a list goes to its search box with `helpers:TypeToSearch.Target="<search box AutomationId>"`.
- Filtering is Unwrapped's, and only that: the search box matches every word
  against every column, and one Filter button holds any number of conditions.
  No per-list filter panes or search modes. Filter by column: a list declares its filterable
  columns as `ListColumn<T>` (key, header, cell text; dates as
  `yyyy-MM-dd HH:mm`) in `ListFilters.cs`; `ColumnFilter<T>` holds the
  conditions (remembered in ViewPrefs), `Views/ColumnFilterDialog.cs` edits
  them, `Views/ColumnFilterStrip.xaml` shows them, and a DataGrid gets the
  header menu with `helpers:ColumnHeaderFilter.Command` and a
  `helpers:ColumnHeaderFilter.Key` per column. Tests in `ColumnFilterTests`.
- A virtualised list measures only the rows on screen, so a popup or column
  sized to its content widens as you scroll: fix the width from all the values
  up front (`ColumnFilterDialog.PickerWidth`). The scroll thumb's floor (32 px)
  is `VerticalScrollBarButtonHeightKey` in `SharedStyles.xaml` (`LongListTests`).
- Every DataGrid column states a `MinWidth` (`ListLayoutTests` lints it): a
  fast window resize squeezes a column without one to 20 px.
- The app-wide DataGrid style forwards the wheel to the page around the table
  (`helpers:ScrollBubbling.BubbleScroll`), right for a table that shows all its
  rows. A bounded table (`MaxHeight`) inside a scrolling form or page sets
  `helpers:ScrollBubbling.BubbleScroll="False"` so SmoothScroll's inner-first
  rule applies: the wheel scrolls the table, then the page once the table is at
  its end (CandidatesGrid, the Bundles tables; `EnableAppFilterTests`).
- One accent action per screen; the rest goes under a More menu (a Button
  with a ContextMenu and `helpers:MenuButton.OpensMenu="True"`). Variants of
  the main action go under an accent ▾ beside it (Run now in Apps, Run
  scheduled apps now in Runs). Ctrl+Enter runs the main action,
  Ctrl+1..8 open the views in rail order (MainWindow.ShortcutSection).
- Activity (the dashboard) and Home's Recent activity card read one pure
  report, `Services/ActivityReport.cs` (Core): per app the current version and
  when it was downloaded, the newest found, each version's five milestones
  (Found, Downloaded, Bundled, Packaged, Published, from `VersionState.Stages`),
  versions passed over (never downloaded, found before the newest download) and
  pins; the timeline of milestones; a digest per `RunRecord` (runs with nothing
  new count too; `history.jsonl` does not have them); the period's totals. It
  lists every policy file that parses (`CatalogStore.ReadAll`), so an invalid
  policy keeps its history (shown Invalid). Tests: `ActivityReportTests`,
  `ActivityViewTests`.
- A view header's buttons and fields sit in a `controls:AdaptiveToolbar`, never
  a horizontal StackPanel: when the width runs short, fields marked
  `AdaptiveToolbar.Shrinks` (with MinWidth and MaxWidth) narrow, then buttons
  with a `CompactOrder` show only their icon (the icon and words are TextBlocks
  styled `ToolbarIcon` and `ToolbarLabel`; give the button an
  `AutomationProperties.Name`). `NarrowWindowTests` renders every section at
  the window's minimum (1012 px of content) and the toolbars down to 560 px,
  and fails on any button, field or dropdown cut off.
- One run goes at a time (the orchestrator's lock); a run asked for from the
  GUI meanwhile waits its turn in `CorePipelineService`'s line
  (`Services/RunQueue.cs`, `RunQueueTests`): Run now on a second app, Run
  selected, the Runs buttons. The same run asked twice is not queued; an app's
  Run buttons grey out only while a run naming it goes or waits
  (`core.IsActive(name)`). The Apps table is `SelectionMode="Extended"`; the
  view copies `SelectedItems` to `AppsViewModel.SelectedRows` (no binding
  exists), and the bar above the table runs them as one run regardless of
  Enabled (`Due()` runs named apps). The nav rail's Apps item carries two
  bubbles (attention, error tone; new version waiting, info tone) in a
  `NavBubbleRow`; collapsed, only the attention one shows. A bubble click sets
  the list's filter (`AppsFilter.NeedsAttention/NewVersions`) and the item
  under it opens Apps. `AppRow.HasNewVersion` is `StatusSummary`'s "new
  version not taken" rule, so Home, the bubble and the filter agree.
- Styles more than one view uses go in `Views/SharedStyles.xaml` (merged in
  App.xaml); a view remembers small choices with `Services/ViewPrefs.cs`
  (tests point `ViewPrefs.StorePath` at a scratch file, as `Gui.Get` does).
- List and preview screens use a `GridSplitter` styled `PaneSplitter` with
  `helpers:PaneSplit.Key` and MinWidth on both sides; table columns carry
  MinWidth so narrow tables scroll sideways.
- Files ported from Unwrapped or Wrapp keep their origin header
  (`// Ported from Unwrapped: <path> - keep near-verbatim; port fixes by diff.`)
  and a short note of what AlwaysBlue changed.

**Testing the GUI**
- Only through `tests/AlwaysBlue.GUI.Tests`: one STA thread, views rendered
  off-screen to `bin\...\renders\*.png`, binding path errors fail the test.
  Open the PNGs you render and look at them.
- Never simulate mouse or keyboard input, and never let a test process show a
  window or a MessageBox: the user's desktop is live. `App.OnStartup` returns
  early unless AlwaysBlue.exe is the entry assembly; keep that guard.
- A real-app launch check is a short `Start-Process`, `CloseMainWindow`, then
  read `app.log`. Say so when you do it.
- `CorePipelineService.Metadata` stays null in the test host (App sets it), so
  no GUI test downloads anything. A test that needs metadata builds a
  `CatalogMetadata` over local files (`MetadataViewTests`) and resets it to null.

## Safety rules

- Never publish to a tenant, sign in to one, or start a run with Publish
  enabled unless the user asks in this conversation. The first `--dry-run`
  against a tenant is the user's to start.
- Never modify the user's production bundles or their catalog policy files
  without asking. Use a scratch copy (see `catalog/*.local.json`, gitignored).
- Secrets are references only (`SecretManagement:`, `Env:`, `Dpapi:`,
  `CredMan:`). Bundles, catalog files and logs never hold a secret value.
- `alwaysblue.json` is gitignored and names the organisation's tenants and
  shares; start from `alwaysblue.example.json`.
- Commit or push only when asked.

## Domain gotchas

- Wrapp built-in placeholders (`{{TagFolder}}` and others) always replace,
  even when empty, so Prepare must supply `TagFolder` and `LocalAppFolder`.
  AlwaysBlue-owned names (`InstallArgs`, `EvalGroup`, `UninstallMatch`...)
  also replace when empty; other custom names stay literal.
- IntuneWinAppUtil fails with `0x80070005` on paths of 260 characters or more;
  `New-AlwaysBluePackage` checks first (AB4006).
- Wrapp embeds `Script.Detect` in single quotes: no quote may appear in a test.
- Wrapp's validation refuses a bundle with no `IntuneTenant`, so packaging
  from a built-in template needs one tenant in `alwaysblue.json` even when
  nothing is published.
- Wrapp 0.6+ moves a root `.git` aside, so a bundle's git history lives in `Script\`.
- winget Package IDs are case-sensitive (they are folder names in winget-pkgs),
  and a sub-package lives inside its parent's folder (`Google/Chrome/Beta`):
  the winget source treats a folder name without a digit as a sub-package.
  Anonymous GitHub API calls allow 60 an hour; set `GitHubToken` for more.
- winget's index (`source2.msix` from cdn.winget.microsoft.com) is a zip with
  `Public/index.db`, a SQLite database of schema 2 (`packages`, `norm_names2`,
  `norm_publishers2`, `tags2`). It names each package's latest version, so a
  manifest read with that version needs no GitHub API call. Its `hash` column
  (SHA-256 of the package's versionData file) gives
  `<source>/packages/<Id>/<hash[0..8]>/versionData.mszyml`: MSZIP-packed YAML
  (unpacked with cabinet.dll, `MsZip`) naming each version's merged manifest and
  its SHA-256. Both files are checked against their hashes. raw.githubusercontent.com
  now answers anonymous requests with 429 when busy, so the Catalog avoids it.
- Module loaders read their files into ONE script block (`using` lines hoisted):
  dot-sourcing file by file costs Windows PowerShell a fixed ~50 ms per file
  (Pipeline's 87 files: 4.4 s against 0.2 s). A function body must not rely on
  `$PSScriptRoot` (it is empty there); use `$MyInvocation.MyCommand.Module.ModuleBase`.
  `$env:ALWAYSBLUE_MODULE_FILES = "1"` loads file by file for debugging. Keep
  imports free of slow work (no CIM queries, no network): the GUI opens its
  PowerShell pool in the background at start (`CorePipelineService.WarmUp`).
- A policy's Select picks the kind of download (Architecture, Type, Channel...);
  the newest version passing it is taken each run. `DistinguishingSelect` never
  pins what changes every release (versions, dates, file names, ProductCode and
  other GUIDs, values carrying the version), the template has no default Select,
  and an empty Select is written as empty (iZArc offers one x86 exe).
- Other operators live in `Source.Where` (`Property`, `Op`, `Value`/`Values`),
  with the list filter's words and rules; "is" lines stay in Select. Runs read
  it in `Test-AlwaysBlueSelectCondition`, previews in `SelectFilter` (Core);
  both are tested against `tests/Shared/select-conditions.json`, so change
  the rules in both and add the case to the table.
- The crosswalk (`<catalog>\_crosswalk.json`, skipped as a policy by its
  leading underscore) holds only technicians' answers. Suggestions are
  computed from the index each time; a clear one (90 or more, no rival within
  5) is used before it is confirmed.
- Details set by hand (publisher, description, homepage, icon) live in
  `<catalog>\_metadata.json` (`DetailsStore`, keyed `Source/App` like the
  crosswalk; both files are written by `CatalogAnswers`: sorted, LF, atomic)
  and are laid over every record `MetadataService` reads, so an edit shows at
  once. An icon is a file under `<catalog>\_media\` (the GUI copies a picked
  file there as a PNG of at most 512 px, `CatalogMetadata.ImportIcon`), an
  `_icons.json` key, or an http(s) address; a file's SHA-256 goes to the icon
  cache so a replaced file is fetched again. The GUI edits them in one form
  (`EditDetailsViewModel`, Catalog pencil and the policy's More menu); the
  icon list search sits inside that form because ContentDialogs do not nest.
  Prepare gives the bundle an icon (`BundleIcon.Resolve`: the chosen file, else
  the Catalog's cached icon when PNG or JPEG; never a download) through
  `Invoke-AlwaysBluePrepare -IconFile -IconChosen` and the `SetIcon` verb.
- The icon list is looked up when a record is read, not frozen in it, so an edit
  to `catalog\_icons.json` shows at once; a file that does not parse keeps the last
  good copy. Keep it one entry per line, sorted, with no case-only duplicate keys
  (PowerShell 5.1's ConvertFrom-Json refuses them).
- Icon URLs from the icon database are kept only when they are http(s), unless
  the database itself is a local file: a downloaded list must never point
  AlwaysBlue at a file or a share.
- Schedules: `ScheduleEvaluator.Evaluate` is pure (spec, state, now). The
  service ticks every `Scheduling.TickEvery` (PT1M) and starts a run only when
  `RunOrchestrator.DueNow()` names an app. A scheduled run saves `LastRunUtc`
  before it starts and puts it back on failure or stop, so a crash mid-run is
  retried (twice per slot, 15 minutes apart); an integrity (AB3) or validation
  (AB4) failure is not retried and waits for the next slot
  (`ScheduleEvaluator.RetriedInSlot`, read from `LastFailure.Code`); `LastFailure`
  survives a later success. Editing a schedule sets `ConfiguredAt`, so the edit
  never fires a slot that has already passed. A run with no app due says which
  app is checked next ("No app is due. Next check: ..."), in its log line, run
  card and notes. Forget deletes only under `Paths.WorkPath`; a bundle on a share
  is left in place and listed (`ForgetReport.PathsKept`).
- Holding back: pins live in `<DataRoot>\State\pins.json` (`*`, a version, or
  `<yyyy-MM-dd`), read by `PinStore`. Pinned versions reach Select as plain
  `-Ignore` entries (Ignore is exact or `157.*`, never a regex). Release age is
  the larger of the policy's and `Scheduling.MinReleaseAgeDays`.
- Every source downloads through `Save-AlwaysBlueApp` (Evergreen's too): a
  matching `-SkipIfSha256` reuses the file, a download goes to `.part` and is
  moved into place, and progress lines on the information stream are tagged
  `AlwaysBlue.Progress` (`AcquireStage.DownloadPercent` reads them).
- Run history is `State\History\history.jsonl` (Succeeded, Failed, Stopped;
  capped at 5000 lines, with the hash and size of what was taken), written by
  `HistoryStore`; `AlwaysBlueService history --clear` and the Runs view clear it.
- The download and the state are two sources of truth. Every verified download
  has `<installer>.alwaysblue.json` beside it (`Write-AlwaysBlueDownloadRecord`,
  `DownloadRecord` in C#). Before Acquire fetches anything, `DownloadChecker`
  compares the file with the state: a missing or changed file is fetched again
  and must match the recorded hash (`Test-AlwaysBlueDownload -RecordedSha256`,
  AB3002 otherwise; the changed file is quarantined); a lost state is rebuilt
  from the record; Discover treats a current version whose file is gone as
  unfinished at Acquire. `VersionState.Verifications` keeps every proof.
  `AlwaysBlueService forget` / the policy's More menu drop a version or an app
  (`StateCleanup`); a published version is refused without `--force`.
- Proving a download: `Integrity.InstallerVersion` compares the version the file
  carries, whatever its type (`Get-AlwaysBlueInstallerVersion`: .msi
  ProductVersion, .exe/.dll version resource, .msix/.appx Identity; an .msp or
  archive has none), on the parts both have. Default: an .msi must match, others
  only warn; Required, Warn, Ignore (Chrome's MSI never carries the published
  version). The old name `MsiVersion` is still read, never written (its Required
  reads as Default). It and `Sha256: Ignore` switch the built-in checks; `Integrity.Checks` are the policy's own verbs, one file each
  under `Private/Checks/Invoke-AlwaysBlueCheck<Verb>.ps1` (TextVersion,
  FileVersion, Hash, Signature, Script), run by `Test-AlwaysBlueDownloadCheck`
  after `Test-AlwaysBlueDownload` (AB3008 on failure, quarantined). A check
  that finds a version compares it with the discovered one; `OnMismatch: Adopt`
  makes it the version of record: Acquire moves the download folder and the
  state entry to it and keeps the source's string as `VersionState.SourceVersion`,
  and Discover maps that string back to the current version ("Same"). An
  AlwaysBlue app with a fixed link and no feed uses the `StaticUrlStamped`
  pattern (Last-Modified as the stamp, `Date` scheme) with an `Adopt` check.
  `Source.AfterDiscover` (Inline or File) runs `Invoke-AlwaysBlueDiscoverScript`
  over what any source returned, before the filter; the winget and Evergreen
  discovery and download paths themselves never change for this.
- Every write to an app's state from outside a run goes through
  `IStateStore.UpdateApp` (read, change, write under a machine-wide mutex);
  the orchestrator's final save merges the technician-owned evaluation fields
  from disk (`StateMerge`). `SaveApp` alone would overwrite them.
- A run writes `RunInProgress`, `PreviousRunUtc` and `RunSlotUtc` before an
  app's stages and clears them after; `RecoverCrashedRuns` (run start, and the
  service tick when the lock is free) treats a mark left by a dead run as a
  failed try of its slot. A stage longer than `Scheduling.StageTimeoutMinutes`
  is stopped (AB1002); an AB9 app failure ends the run (exit 2); the service
  refuses to start on an invalid configuration or an interactive tenant with
  Publish on (`UnattendedIssues`).
- The Event Log is AlwaysBlue's own (`Applications and Services Logs\AlwaysBlue`),
  ids in `Logging/EventIds.cs` (tested), runbook `watch-the-event-log.md`.
- `RunOptions.StartAt` (Acquire, Prepare, Package, Publish) with `Version`
  starts a named app at a stage from what the state recorded
  (`RecordedVersionLoader` checks the download's hash and the bundle); the
  CLI's `--from`, the policy editor's run variants. It implies Force.
- The open-dropdown guard (`ScrollBubbling.RegisterDropDownScrollGuard`,
  Wrapp's) hooks a ComboBox on Loaded and also on PreviewMouseDown,
  PreviewKeyDown and PreviewGotKeyboardFocus. A ComboBox that is Collapsed
  when the window loads (a field shown only for some choices, a detail shown
  on selection) never gets Loaded raised, reads IsLoaded true, and stayed
  unhooked when it later showed: its open list floated while the page
  scrolled. `DropDownGuardTests` checks every policy editor ComboBox through
  the event store; tests never open a list (a Popup is a real window).
- A search box is a `ui:TextBox` alone: WPF-UI draws its own clear X while the
  box has text and focus (as in Apps and Unwrapped). A second X laid over it
  showed as two (Catalog, Logs, fixed 2026-11-10).
- Editor lists with a row per item (the Select filter, the policy's own
  checks) are an ItemsControl of rows: an X at the right
  (`RemoveXCommand` with the row as parameter), ComboBoxes and `ui:TextBox`
  fields with placeholders, and an Add button below. Not a ListBox of
  summaries with a detail card.
- Sign-in is Wrapp's split (`TenantBinding`): the account button, "Sign in
  with a different account" and a cached-account switch sign in with no
  tenant pinned (`IAuthSession.SignInDiscoverAsync`; the first configured
  tenant only lends client id and flow), adopt the tenant from the token, name
  it through Graph and offer it for the settings when they lack it. The run
  gate (`RunSignIn`), a tenant row and Test connection sign in pinned
  (`SignInAsync`): a token for another tenant is refused. Every request asks
  for `GraphScopes.For(tenant)` (DeviceManagementApps.ReadWrite.All,
  Group.Read.All, plus DeviceManagementRBAC.Read.All only with ScopeTags),
  never Wrapp's full set; a signed-in status and the gate say which of those
  the tenant has not granted. A re-sign-in keeps the tenant's refresh handle
  (`MsalRefreshRegistry.Update`), so a run holding `$Global:WrappMsalRefreshHandle`
  keeps refreshing; when the silent refresh needs the technician,
  `Invoke-WrappTokenRefresh` asks the GUI through `MsalRefreshRegistry.SignInRequired`
  and the run waits (null in the service: Wrapp's own tiers follow).
- The tray icon (`Services/TrayService.cs`, WinForms `NotifyIcon`) is created
  in `App.OnStartup` only, so tests never show one. The GUI project sets
  `UseWindowsForms` with `<Using Remove>` for `System.Windows.Forms` and
  `System.Drawing`, so WPF names stay unambiguous; refer to WinForms as `Forms.`.
- Chocolatey package IDs are not case-sensitive, but a metapackage (`vlc`)
  installs nothing: use its `.install` package. The source never runs a
  package script; a value it cannot read from the AST is Unresolved, never
  guessed. Sort-Object compares strings by culture and skips `-` and `~`, so
  version sort keys use digits only.
- A source whose registry entry says `Downloads: false` (the Store) skips
  Acquire, Prepare and Package and publishes through `Publish-AlwaysBlueStoreApp`
  (Graph winGetApp, written with `Invoke-AlwaysBlueGraphWrite`; IntuneWin32App
  has no Store type). It reuses an app with the same packageIdentifier, never
  a second one. Stages ask `SourceKinds.Downloads(kind)`, never the kind.
- Tests and fixtures must not depend on the network: the winget suite reads
  saved manifests (`tests/AlwaysBlue.Sources.Tests/Fixtures/`) and mocks
  `Invoke-AlwaysBlueWinGetRequest`.
- The taskbar icon: `Foundation/Helpers/TaskbarIconGuard.cs` (ported from
  Wrapp) sets the window class icon at SourceInitialized and re-sends it on
  session unlock, display and DPI changes; without it Windows 11 shows the
  generic icon after a lock and unlock.
- In PowerShell, `R` is an alias of `Invoke-History`: never name a helper
  function `R` (its calls silently do nothing).
- `perl` and `sed` edits in Git Bash drop backslashes in regexes and JSON (a
  bash heredoc does too: a manifest's `\\d` came out `\d`), and Git Bash's
  `cat`/`grep` hide carriage returns; edit with the editor tools and check
  bytes with .NET when line endings matter. Module files are UTF-8 without a
  BOM, which Windows PowerShell reads as ANSI: no non-ASCII literal in a
  `.ps1` (build it from the code point, `[char] 0xE9`).

## Key files

| Purpose | Path |
| --- | --- |
| Solution | `AlwaysBlue.slnx` |
| Shared build settings | `Directory.Build.props`, `.editorconfig` |
| Catalog policy model and validation | `src/AlwaysBlue.Core/Catalog/CatalogEntry.cs`, `CatalogStore.cs` |
| Runner configuration (`alwaysblue.json`) | `src/AlwaysBlue.Core/Config/AlwaysBlueConfig.cs`, `schemas/alwaysblue.schema.json` |
| Tenants, sites, domains from config and bundles | `src/AlwaysBlue.Core/Config/BundleEnvironment.cs` |
| Source registry (commands and capabilities per kind) | `src/AlwaysBlue.Core/Sources/SourceKinds.cs` |
| What a source returns, normalised | `VersionCandidate` in `src/AlwaysBlue.Core/Pipeline/Stages.cs`, `VersionCandidateMapper` |
| winget source | `modules/AlwaysBlue.Sources.WinGet/` (YAML reader, GitHub reads, cache) |
| Chocolatey source | `modules/AlwaysBlue.Sources.Chocolatey/` (feed reader, script and VERIFICATION.txt parsers, cache) |
| Microsoft Store source and publish | `modules/AlwaysBlue.Sources.Store/`; `Publish-AlwaysBlueStoreApp`, `PublishStage.StoreParameters` |
| Catalog metadata (winget index, crosswalk, icons) | `src/AlwaysBlue.Core/Metadata/`; GUI side `src/AlwaysBlue.GUI/Services/CatalogMetadata.cs` |
| Orchestrator, stages, error codes | `src/AlwaysBlue.Core/Pipeline/RunOrchestrator.cs`, `*Stage.cs`, `Errors.cs` |
| Schedule evaluation, retries | `src/AlwaysBlue.Core/Scheduling/ScheduleEvaluator.cs` |
| State store | `src/AlwaysBlue.Core/State/JsonStateStore.cs`, `Models.cs` |
| Pins and run history | `src/AlwaysBlue.Core/State/PinStore.cs`, `HistoryStore.cs` |
| Overall status (Home, tray, `AlwaysBlueService status`) | `src/AlwaysBlue.Core/Services/StatusSummary.cs` |
| Tray icon and notifications | `src/AlwaysBlue.GUI/Services/TrayService.cs`, `RunNotifications.cs` |
| PowerShell runspace host | `src/AlwaysBlue.Core/PowerShell/RunspaceHost.cs` |
| Pipeline entry for CLI, service and GUI | `src/AlwaysBlue.Core/Services/PipelineBuilder.cs` |
| CLI and service | `src/AlwaysBlue.Host/Program.cs` |
| Stage cmdlets | `modules/AlwaysBlue.Pipeline/Public/*.ps1` |
| Prepare verbs | `modules/AlwaysBlue.Pipeline/Private/Steps/` |
| App functions and patterns | `modules/AlwaysBlue.Apps/Apps/`, `Manifests/`, `New-AlwaysBlueApp` |
| Built-in bundle templates | `templates/bundles/` |
| GUI views, view models, help text | `src/AlwaysBlue.GUI/Views/`, `ViewModels/`, `Help/HelpContent.xaml` |
| GUI shared pieces (status badge, filters, nav status) | `Views/StatusBadge.xaml`, `Views/SharedStyles.xaml`, `ViewModels/ListFilters.cs`, `ViewModels/MainViewModel.Nav.cs` |
| GUI foundation ported from Unwrapped | `src/AlwaysBlue.GUI/Foundation/` |
| Runbooks for technicians | `docs/runbooks/` |
| CI | `.github/workflows/ci.yml` |
| Reference clones (Evergreen, UniGetUI...) | `reference/` (gitignored; `scripts/Get-ReferenceRepos.ps1`) |
| Installer, updates, release | `scripts/Publish-Release.ps1` (vpk pack, packId `AlwaysBlueApp`), `scripts/Publish-GitHubRelease.ps1` (badhostname/AlwaysBlue), `CHANGELOG.md` (top section = release notes); GUI `Program.cs` (Velopack hooks), `Services/UpdateService.cs`, `Services/ServiceUpdateControl.cs` |
| Service install on a workstation | `scripts/Install-AlwaysBlueService.ps1`, runbook `docs/runbooks/install-the-service.md` |

## Installed layout and releases

- The GUI is `AlwaysBlue.exe`, the command line and Windows service
  `AlwaysBlueService.exe` (Windows file names ignore case, so they cannot both
  be `alwaysblue`). Velopack installs both in one folder,
  `%LOCALAPPDATA%\AlwaysBlueApp\current\`, with `modules\AlwaysBlue.*`,
  `modules\Evergreen` (pinned per release), `templates\bundles`, `schemas`,
  `catalog-seed`, `docs\runbooks` and `scripts\Install-AlwaysBlueService.ps1`
  beside them: what `AlwaysBlueConfig.Resolve` finds when no repository is
  around. Never name the packId `AlwaysBlue`: `%LOCALAPPDATA%\AlwaysBlue` is
  the GUI's own data folder.
- The service runs from the install folder, so an update stops it first:
  Settings > Updates (`UpdateService.ApplyAsync`) and Velopack's before-update
  hook stop it and leave a marker; the after-update hook (or the next GUI
  start) starts it again. The install script lets the installing user start
  and stop that one service.
- A release is `scripts/Publish-Release.ps1` then
  `scripts/Publish-GitHubRelease.ps1`; bump `VersionPrefix` in
  `Directory.Build.props` and add the CHANGELOG section first.

## Skills

Repeatable tasks have a skill under `.claude/skills/`; each wraps a script in
`scripts/` so the logic stays testable outside the agent:

- `add-app-function`: scaffold, run and test a new app function.
- `add-an-app-source`: add a new kind of source (a package repository such
  as Chocolatey) behind the source contract.
- `review-help-text`: flag unclear or inconsistent UI help and terminology.
- `verify-change`: run `scripts/Test-Change.ps1` and report the result.
