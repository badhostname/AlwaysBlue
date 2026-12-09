# AlwaysBlue

Unattended software maintenance for Microsoft Intune (Configuration Manager
publishing is modelled in the configuration but not built yet): find new
versions (Evergreen, winget, Chocolatey, the Microsoft Store and AlwaysBlue's
own app functions), download and prove them, package them as Wrapp bundles,
publish them to an evaluation ring, and tell the technicians. Every download
sits beside a record of what it is and how it was proven, so the files and the
state store check each other on every run.

| Part | What it is |
|---|---|
| `modules/AlwaysBlue.Apps` | PowerShell module in Evergreen's pattern: `Get-AlwaysBlueApp -Name X` dot-sources `Apps/Get-X.ps1` with `Manifests/X.json`; `New-AlwaysBlueApp` scaffolds a new app function from a pattern. |
| `modules/AlwaysBlue.Sources.WinGet` | winget as a source without winget installed: `Get-AlwaysBlueWinGetVersion -PackageIdentifier 7zip.7zip` reads the winget-pkgs manifests on GitHub and returns Evergreen-shaped objects (every installer with its SHA-256). A policy uses it with `Source.Provider = WinGet` and the Package ID as `Source.App`. `Get-AlwaysBlueWinGetPackageInfo` reads a package's description, homepage, licence and icon. |
| `modules/AlwaysBlue.Sources.Chocolatey` | Chocolatey's community packages as a source, without Chocolatey installed and without running a package script: `Get-AlwaysBlueChocolateyVersion -PackageId googlechrome` reads the feed's newest versions and the vendor download each one names in its install script or `VERIFICATION.txt`, as Evergreen-shaped objects. A policy uses it with `Source.Provider = Chocolatey`. Heuristic: keep the signature check on. |
| `modules/AlwaysBlue.Sources.Store` | Microsoft Store apps: `Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ` reads the name, publisher, icon and version from the Store's catalog. Nothing is downloaded or packaged: Publish adds it as Intune's Store app type (`Publish-AlwaysBlueStoreApp`, once per product) and assigns the evaluation group. |
| `modules/AlwaysBlue.Pipeline` | PowerShell module with the stages as cmdlets a technician can run by hand: `Select-AlwaysBlueCandidate`, `Test-AlwaysBlueVersionPolicy`, `Test-AlwaysBlueDownload`, `New-AlwaysBlueTemplateBundle`, `New-AlwaysBlueBundle`, `Invoke-AlwaysBluePrepare` (one file per Prepare verb under `Private/Steps`), `Update-AlwaysBlueBundleVersion`, `Set-AlwaysBlueBundleEnvironment`, `Set-AlwaysBlueDetection`, `New-AlwaysBluePackage`, `Set-AlwaysBluePublishMode`, `Publish-AlwaysBluePackage`, `New-AlwaysBlueCatalogEntry`. |
| `src/AlwaysBlue.Core` | .NET 8 library, orchestration only: catalog and policy models with validation, JSON state store, scheduling and run lock, the async orchestrator (one background job per app), CMTrace and Event Log logging with redaction, the PowerShell runspace host, and the stage adapters (Discover, Acquire, Prepare, Package, Publish) that call the module. `Metadata/` keeps the Catalog's winget package index, the Evergreen-to-winget crosswalk (`catalog\_crosswalk.json`), the icon list you maintain (`catalog\_icons.json`, see the runbook), the details technicians set by hand for one app (`catalog\_metadata.json` and `_media\`, Edit details in the Catalog; a chosen icon also goes into the app's bundle for Intune) and the icon cache. |
| `src/AlwaysBlue.Host` | `AlwaysBlueService.exe`: the command line (`health`, `catalog`, `discover`, `winget search`, `metadata`, `status`, `pin`, `history`, `files`, `forget`, `tenants`, `run`, `evaluate`, `notify-test`, `undo-publish`; `AlwaysBlueService help` lists them) and Windows service (`serve`, installed with `scripts/Install-AlwaysBlueService.ps1`, which also creates AlwaysBlue's Event Viewer log). |
| `src/AlwaysBlue.GUI` | WPF front end on the Wrapp / Unwrapped foundation: Catalog (Evergreen, custom and winget apps with icons and details, filter conditions on any column, table, card and tile views; enable an app, new app function), Apps (filter conditions on any column, policy editor with Run now as its main action), Bundles (inspect, preview the next version), Runs as job cards, Activity (a dashboard of what runs did: each app's version and when it was updated, the newest found, how far each version went - found, downloaded, bundled, packaged, published - versions passed over, the timeline and the runs of a period; Home shows the last run and the week's updates). |
| `catalog/` | One JSON policy per app. `_template.json` is the starting point. |
| `templates/bundles/` | Built-in Wrapp bundle templates (`appease-msi`, `appease-exe`): Config.json with placeholders and the install scripts. The Appease framework scripts come from the installed Wrapp (`Paths.WrappFrameworkPath`) each time. |
| `schemas/` | JSON Schemas for catalog entries and `alwaysblue.json`. |
| `reference/` | Upstream clones (gitignored; `scripts/Get-ReferenceRepos.ps1` fetches them). |

The technical plan and phased roadmap live in the project's planning doc
(AlwaysBlue Technical Plan and Roadmap).

## Install

Download `AlwaysBlueApp-win-Setup.exe` from the
[latest release](https://github.com/badhostname/AlwaysBlue/releases/latest) and
run it: AlwaysBlue installs for you in `%LOCALAPPDATA%\AlwaysBlueApp`
(`AlwaysBlue.exe` the window, `AlwaysBlueService.exe` the command line and the
service). To run apps unattended, install Wrapp, then run
`scripts\Install-AlwaysBlueService.ps1` from the install folder once as an
administrator: [Install the service](docs/runbooks/install-the-service.md).
Settings > Updates brings later releases.

## Release

```powershell
dotnet tool install -g vpk                  # once: the Velopack CLI (the version the GUI references)
# bump VersionPrefix in Directory.Build.props and add its section at the top of CHANGELOG.md, then:
powershell -File scripts/Publish-Release.ps1         # tests, publish both programs, bundle modules + Evergreen, vpk pack -> releases\
powershell -File scripts/Publish-GitHubRelease.ps1   # push main, create the GitHub release with Setup.exe and the update packages
```

Keep `releases\` (gitignored) between releases: vpk builds the delta package
from the previous one.

## Build and test

```powershell
powershell -File scripts/Test-Change.ps1 -Suite All   # build, format check, every suite below
powershell -File scripts/Invoke-Format.ps1            # fix C# whitespace (ported Unwrapped/Wrapp files untouched)
powershell -File scripts/Install-GitHooks.ps1         # optional: format check before each commit
```

Coding agents start from `AGENTS.md` (conventions, safety rules, key files);
repeatable tasks have skills under `.claude/skills/`. The suites one by one:

```powershell
dotnet build AlwaysBlue.slnx
dotnet test  AlwaysBlue.slnx      # Core, and the GUI tests (views rendered off-screen, no desktop input)
powershell -NoProfile -ExecutionPolicy Bypass -File tests/AlwaysBlue.Apps.Tests/Invoke-Tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/AlwaysBlue.Pipeline.Tests/Invoke-Tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/AlwaysBlue.Sources.Tests/Invoke-Tests.ps1   # offline: saved manifests, requests mocked
```

The logo's master artwork is `src/AlwaysBlue.GUI/Assets/source/alwaysblue-master.png`;
`powershell -File scripts/New-AlwaysBlueIcons.ps1` rebuilds the transparent
`alwaysblue.png` and the multi-size `alwaysblue.ico` (exe, window, taskbar) from it.

`.github/workflows/ci.yml` runs the same on every push (windows-latest, after
`scripts/Get-ReferenceRepos.ps1`). Wrapp.Packager is absent there, so the
tests that wrap or validate with it skip themselves; run the suites on a
machine with Wrapp before a release (Publish-Release.ps1 does).

## Running a stage by hand

```powershell
Import-Module .\reference\evergreen-module\Evergreen            # or Install-Module Evergreen
Import-Module .\modules\AlwaysBlue.Apps\AlwaysBlue.Apps.psd1
Import-Module .\modules\AlwaysBlue.Pipeline\AlwaysBlue.Pipeline.psd1

$sel = Get-EvergreenApp -Name GoogleChrome | Select-AlwaysBlueCandidate -Select @{ Channel = 'Extended'; Architecture = 'x64'; Type = 'zip' }
$file = $sel.Candidate | Save-EvergreenApp -CustomPath C:\Temp\chrome
$ok = Test-AlwaysBlueDownload -Path $file.FullName -Authenticode None
$packaging = (Get-Content .\catalog\GoogleChrome.json -Raw | ConvertFrom-Json).Packaging
$prep = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $file.FullName -DotVersion $sel.Candidate.Version `
        -Source '\\fileserver\bundles\Google\Chrome\template' -Destination C:\Temp\bundles\Chrome\156_0_8078_48 -Name GoogleChrome -Company Google
New-AlwaysBluePackage -Bundle $prep.BundlePath -OutputPath C:\Temp\out
```

## First run

```powershell
# optional: copy alwaysblue.example.json to alwaysblue.json and edit paths
dotnet run --project src/AlwaysBlue.Host -- health
dotnet run --project src/AlwaysBlue.Host -- catalog
dotnet run --project src/AlwaysBlue.Host -- discover --name NotepadPlusPlus
dotnet run --project src/AlwaysBlue.Host -- run --name 7zip --stop-after Acquire
dotnet run --project src/AlwaysBlue.Host -- files --name 7zip
```

Without `alwaysblue.json`, dev defaults apply: the Evergreen module and apps
cache from `reference/`, the catalog from `catalog/`, data under
`%LOCALAPPDATA%\AlwaysBlue\data`. Packaging an app from a built-in template
needs at least one tenant in `alwaysblue.json` even when nothing is published:
Wrapp's validation refuses a bundle with no `IntuneTenant`.

A version that was downloaded but not finished (a later stage failed, the
maintenance window held Publish, or `--stop-after` stopped it) is picked up at
the next scheduled check. A download that fails its integrity check is
quarantined and not fetched again until a run with `--force` (Run now in the GUI).

## Packaging and publishing

A policy's bundle starts from a Wrapp-authored template bundle (`Packaging.Source`
`TemplateBundle`) or a built-in one (`BuiltIn` with `Packaging.Template`
`appease-msi`, `appease-exe` or `psadt-v4`); later versions upgrade the previous version's
bundle, the way Wrapp's Upgrade Installer does. Prepare then fills the version,
runs the policy's steps, merges `alwaysblue.json`'s Tenants, Sites and Domains
into the bundle (the bundle's own values win; no secret is ever written), routes
unrouted packages the way the Wrapp GUI does (never guessing between several
tenants), and rewrites detection when `Packaging.Detection.Mode` asks for it.

**psadt-v4** builds a PSAppDeployToolkit v4 bundle laid out the way the Wrapp GUI
does: `Invoke-AppDeployToolkit.ps1` and the toolkit folders at the root (copied
from Wrapp's `psadt-template`, `Paths.WrappPsadtFrameworkPath`), the installer in
`Files\`, `Script\Config.json` and `DetectScript.ps1`. The deploy script installs
the MSI (`Start-ADTMsiProcess`) or EXE (`Start-ADTProcess`) with
`Packaging.InstallArgs` and passes the installer's exit codes back. An MSI
detects by its ProductCode; for an EXE choose FileVersion or RegistryDisplayVersion.

**Signing.** With `Features.SignScripts` on and `Signing.CertThumbprint` naming a
code-signing certificate in CurrentUser\My or LocalMachine\My (`AlwaysBlueService health`
checks it), Prepare's last step signs `Script\*.ps1` and
`Invoke-AppDeployToolkit.ps1` (SHA256, timestamped by `Signing.TimestampServer`);
`Set-AlwaysBlueScriptSignature` does the same by hand. A missing certificate fails
the app with AB9005.

**Bundle history.** When git is on PATH, each bundle's `Script\` folder is a git
repository (where the Wrapp GUI keeps it, so installers are never tracked); Prepare
commits every release as `AlwaysBlue <alwaysblue@localhost>` without touching your
git config, and `Script\AlwaysBlue.json` records `TemplateCommit` (what the
release was filled from) and `BundleCommit`. When a template's HEAD has moved since
the previous release, Prepare warns "template changed since the last release".
Without git nothing fails; the bundle is just not versioned.

Publish (`Publish.Enabled` and `Features.Publish`) hands the bundle to
Wrapp.Packager's `Invoke-WrappPackaging` after applying `Publish.Intune.Mode`
(NewVersion with supersedence of the previous version's app, UpdateContent, or
Stage). Each tenant signs in with its own AuthFlow; for unattended runs use
`ClientCert`. Try it with `run --name <App> --dry-run` first: Wrapp's validation
mode signs in and checks, and changes nothing.

### Signing in from the GUI

Until a tenant has app-only permissions, a technician publishes from the GUI
with their own account: tenants with `AuthFlow` `Interactive` (Windows account
dialog, browser fallback) or `DeviceCode` (a code shown in a dialog, with Copy)
sign in through the account button in the title bar, or per tenant on the
Settings > Tenants card. The account button works the way Wrapp's does: **Sign
in** pins no tenant (the first configured tenant only lends its client id and
flow), the account you pick decides the tenant, and when that tenant is not in
the settings yet the flyout reopens with **Add this tenant to settings**, so a
fresh machine needs no tenant id typed in. Per-tenant Sign in, Test connection
and the run gate stay pinned to their tenant: a publish must never carry
another tenant's token. Before **Run now**, **Run scheduled apps now** or
**Run every app now**, the GUI works out which of those tenants the run's
apps with Publish on publish to (`Publish.Intune.Tenants`, or every configured
tenant when the list is empty), signs in silently where a cached account allows
it and prompts for the rest; cancelling a prompt cancels the run, and so does a
token that lacks a permission the publish needs. Build package (no publish)
and Download latest never ask. The tokens are handed to every PowerShell call
as `$Global:WrappTokenMap`, each with a refresh handle that Wrapp.Packager's
`Invoke-WrappTokenRefresh` uses mid-run; when that silent refresh needs you
(the sign-in ran out), the GUI asks you to sign in again while the run waits,
so a long run never stops on an expired token. App-only tenants (`ClientSecret`,
`ClientCert`, `ManagedIdentity`) show "no sign-in needed" and sign in on the
PowerShell side. Sign-ins are kept in a DPAPI-protected cache
(`%LOCALAPPDATA%\AlwaysBlue\msal_cache.bin`, or `ALWAYSBLUE_MSAL_CACHE_PATH`);
the Settings card shows the path.

**Permissions asked for.** AlwaysBlue only creates and assigns apps, so a
sign-in asks for `DeviceManagementApps.ReadWrite.All` and `Group.Read.All`
(an evaluation group's name to its id), plus `DeviceManagementRBAC.Read.All`
only for a tenant with scope tags; never Wrapp's configuration and RBAC write
scopes. A tenant that granted Wrapp's set needs no new consent. An app-only
registration needs the matching application permissions.

**Managing tenants in Settings.** Tenants, ConfigMgr sites and domains are
managed the way Wrapp does it rather than typed into `alwaysblue.json` by hand:
Settings > Tenants is a list with a detail form (tenant id, name, how it signs
in, client id, secret reference or certificate thumbprint, domain, Wrapp's
per-tenant defaults, scope tags) with Add, Remove, **Test connection** (a
sign-in pinned to that tenant) and Sign out; ConfigMgr sites and Domains have
the same shape. **Add a tenant by signing in** (there and in the account
flyout) does it the MSAL way: sign in with any account, no tenant pinned, and
the tenant the account belongs to is added with its organisation name (Graph
`/organization`) and saved; when the account button finds you signed in to a
tenant the settings lack, it offers *Add this tenant to settings*. Save
validates and writes `alwaysblue.json` in place (a running pipeline sees the
new lists), creating it next to the solution in dev or under
`%ProgramData%\AlwaysBlue` when there is none; the CLI and the service read
the same file, so the file alone is enough for a CLI-only setup.

**Bundle-sourced tenants.** Each Wrapp bundle's `Script\Config.json` carries
its own `IntuneTenant.<id>`, `SCCMSite.<code>` and `Domain.<fqdn>` sections.
AlwaysBlue reads them from every app's template bundle and newest prepared
bundle (`BundleEnvironment.Collect`) and shows them in the same Settings lists
marked "from bundle of \<App\>", read-only until **Add to settings** copies
them into `alwaysblue.json` (Wrapp's "sync add"). The sign-in gate and the
token map use that union: a run of an app whose bundle names DEV and PROD
prompts for both even if `alwaysblue.json` has neither, and every known
`Interactive`/`DeviceCode` tenant with a token is in `$Global:WrappTokenMap`.

**Per-tenant auth.** `ClientCert`, `Interactive` and `DeviceCode` are Wrapp's
own: Wrapp.Packager signs in from the bundle's `IntuneTenant` entry (the
`CertThumbprint` and `ClientId` come from `Tenants`). `ClientSecret` and
`ManagedIdentity` are AlwaysBlue's: Wrapp would need the secret in plaintext in
Config.json (or has no such flow), so `Get-AlwaysBlueGraphToken` acquires the
token itself (client credentials, or IMDS / `IDENTITY_ENDPOINT`) and injects it
through Wrapp's `$Global:WrappTokenMap` contract for the duration of the call.

**Secrets** are never values in `alwaysblue.json`, only `secret:<name>`
references (`Tenants[].ClientSecret`, `Smtp.Credential`, `GitHubToken`), resolved
at run time by `Resolve-AlwaysBlueSecret` through `Secrets.Provider`:
`SecretManagement` (`Get-Secret -Name <name> -Vault <Secrets.Vault>`),
`Environment` (the variable `<name>`), `Dpapi` (`<DataRoot>\State\secrets\<name>.xml`,
written with `Set-AlwaysBlueSecret -Reference secret:<name> -Secret (Read-Host -AsSecureString) -Path <DataRoot>\State\secrets`
*as the account that runs AlwaysBlue*) or `CredMan` (a generic Windows credential
named `<name>` of that account). A missing secret is AB9003 and names the
reference, never the value.

**Read-back and lineage.** Every package AlwaysBlue publishes carries
`AlwaysBlueId` and `AlwaysBlueVersion` in the app's Notes (inside the JSON Wrapp
writes there), so earlier versions are found without display names. After a
publish, `Get-AlwaysBluePublishedApp` reads the app back (id, version,
assignments, content version) into the version's `Published` state; when the
state store does not know the previous version's app (first run on an existing
tenant, state lost), supersedence falls back to a Notes lookup by `AlwaysBlueId`,
best-effort: a failed lookup logs a warning and publishes without it.

**Undo.** `AlwaysBlueService undo-publish --name <App> [--version <v>] [--tenant <id>] [--force]`
removes the evaluation assignment, then the app (Wrapp's
`Remove-IntuneWin32AppSafe`), and clears the version's Publish record so the next
check republishes if the policy still wants it. It refuses (AB5004) when the app
has assignments AlwaysBlue did not create unless `--force`. From a console:
`Undo-AlwaysBluePublish -TenantId <id> -AppId <id> -EvaluationGroup <group>` or
`Undo-AlwaysBluePublish -Bundle <path>` (the ids are in the bundle's `Script\AlwaysBlue.json`).

Keep `DataRoot` (and any `Packaging.BundleRoot`) short: IntuneWinAppUtil cannot
read paths of 260 characters or more, and a bundle carrying its own modules gets
deep quickly. AlwaysBlue stops with AB4006 and names the file when that happens.

When a bundle was upgraded by hand before, check it in the GUI's Bundles view
(or `(Test-AlwaysBlueBundle <path>).StaleVersions`): a package or assignment
name that still carries an older version than the bundle's own is never
changed by the upgrade, and Prepare warns about it on every release.

## Notifications and evaluation

A technician learns about a new version from one mail: what changed (vendor,
previous and new version, provider, SHA256 and signer), where it is (bundle,
package, a link to the app in the Intune admin center), who owns it, the
evaluation checklist from the policy's `Evaluation.Steps`, and the one-line
command to take it. Set `Smtp` in `alwaysblue.json` (`Host`, `Port`,
`UseStartTls`, `From`, and `Credential` as a `secret:<name>` reference or
`null` for an anonymous relay), then `AlwaysBlueService notify-test --to you@corp`
sends a RunSummary-style test mail, the only mail ever sent outside a run.
`Features.Notify = false` turns everything off; a dry run renders and logs
the subject without sending.

| Event | When | Who |
|---|---|---|
| `NewVersion` | Publish succeeded | `Notify.To` + `Notify.AssignTo` |
| `Packaged` | Packaged, publishing off for the app | `Notify.To` |
| `Failure` | A stage failed | `Notify.To` + `Notifications.Owners` |
| `IntegrityFailure` | AB3xxx, download quarantined | `Notifications.Security` + `Owners` (+ `Notify.To` when listed) |
| `ProviderDegraded` | Three consecutive provider failures | `Owners` (+ `Notify.To` when listed) |
| `Downgrade` | The vendor reports a lower version | `Notify.To` |
| `EvaluationReminder` | Still Pending or InProgress after `Notify.ReminderDays` (0 = never) | the assignees, else `Notify.To` |
| `RunSummary` | End of a run that updated or failed something (`Notifications.RunSummary`) | `Owners` |

The app's own recipients only get an event listed in its `Notify.On`
(default `NewVersion`, `Failure`); the global lists always get theirs, and
reminders ignore `Notify.On`. Templates are three files per event under
`modules/AlwaysBlue.Pipeline/Templates/Mail` (`<Event>.subject.txt`,
`<Event>.html`, `<Event>.txt`) with `{{Token}}` and
`{{#each List}}...{{/each}}`; a folder in `Paths.MailTemplatesPath` overrides
them file by file. `Send-AlwaysBlueNotification -Event NewVersion -Model $m -To a@corp -Preview`
renders without sending (its help lists every token).

Each published version carries an evaluation record (`AssignedTo`,
`EvaluationStatus` Pending, InProgress, Approved or Rejected, notes) in the
state store. The NewVersion mail sets it to Pending; technicians move it:

```powershell
AlwaysBlueService evaluate --name 7zip --version 24.09 --assign me            # Pending -> InProgress
AlwaysBlueService evaluate --name 7zip --version 24.09 --status Approved
AlwaysBlueService evaluate --name 7zip --version 24.09 --status Rejected --notes "crashes on start"
```

`me` is the caller's UPN (`whoami /upn`). Every change writes one
`evaluation: <who> set <App> <v> to <status>` line to the log.

## Running as a service

`AlwaysBlueService serve` looks for due apps every `Scheduling.TickEvery` (a minute by
default) and starts a run only when one is; each app's own `Schedule` decides
when it is due: every so often, every day at a time, or on some weekdays at a
time, with a grace window for a time missed while the service was off and two
retries 15 minutes apart after a failure (not after an integrity or validation
failure, which waits for the next slot). `AlwaysBlueService status` shows each app's
schedule, last run and next check; `AlwaysBlueService pin` holds an update back;
`AlwaysBlueService history` lists what runs did. To install it, from an
elevated PowerShell in the install folder (`%LOCALAPPDATA%\AlwaysBlueApp\current`),
after installing Wrapp:

```powershell
.\scripts\Install-AlwaysBlueService.ps1 -CatalogSource <your catalog folder> -Start
```

It sets up `C:\ProgramData\AlwaysBlue` (`alwaysblue.json`, `catalog\`, `data\`;
Modify for you, nothing inherited), finds the installed Wrapp, installs the
service as LocalSystem and lets you stop and start it (for updates). Running it
again repairs the setup. Details, options and checks:
[Install the service](docs/runbooks/install-the-service.md).

The GUI finds `C:\ProgramData\AlwaysBlue\alwaysblue.json` on its own, so it shares
the service's runs and state. The service reads `alwaysblue.json` once at start;
restart it after changing that file. App policies are re-read on every tick.
Teams that prefer Task Scheduler can run `AlwaysBlueService run` on a timer instead.
