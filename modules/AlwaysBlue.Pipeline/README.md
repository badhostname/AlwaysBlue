# AlwaysBlue.Pipeline

The AlwaysBlue stages as PowerShell cmdlets. Everything the orchestrator runs,
a technician can run by hand in a console: pick the version, verify the
download, build the next bundle the way Wrapp's Upgrade Installer does, run
the Prepare steps, wrap the `.intunewin`. Windows PowerShell 5.1 and
PowerShell 7.

| Cmdlet | Does |
|---|---|
| `ConvertTo-AlwaysBlueVersion`, `Compare-AlwaysBlueVersion` | Parse and compare vendor versions under a scheme (SystemVersion, SemVer, Pattern, Date). |
| `Test-AlwaysBlueVersionPolicy` | Take, Same, Downgrade, Ignored, MajorBlocked, MinorBlocked, AboveMax or Unparsable for a candidate against the recorded version. |
| `Select-AlwaysBlueCandidate` | From an app function's output, the highest version matching the catalog's `Select`, honouring `MinReleaseAgeDays`. |
| `Test-AlwaysBlueDownload` | Size, SHA256, Authenticode and signer, MSI properties, optional Defender scan; quarantines on failure. |
| `Test-AlwaysBlueBundle` | What a Wrapp bundle is: framework, binary folder, placeholders still literal, AlwaysBlue's marker. |
| `New-AlwaysBlueBundle` | Copy a bundle to the new version folder; keep only the new installer and the `Keep` globs in `B\` or `Files\`. |
| `Invoke-AlwaysBluePrepareStep` | One Prepare verb: Expand, Copy, Move, Delete, Rename, SetJson, ReplaceText, SetIcon, Script. |
| `Update-AlwaysBlueBundleVersion` | Wrapp's version rules on `Config.json` (dots and underscores, names, tags, detection values) and the placeholder fill. |
| `Invoke-AlwaysBluePrepare` | The whole Prepare stage from a catalog entry's `Packaging` block. Also what the Wrapp GUI (1.0.15+) does at save: writes `Shortcuts\Install.lnk` and `Uninstall.lnk` when missing (a shortcut the bundle carries is kept unless it is an earlier Wrapp default; a failure only warns), and with `-IntuneWinOutput <folder>` records the `.intunewin` folder as `Script.IntunePackager.Output` (`Source` Custom, `Layout` Direct) so Wrapp's packaging at Publish wraps there too. |
| `Set-AlwaysBlueBundleEnvironment` | Tenants, sites and domains from `alwaysblue.json` into the bundle, and routing. Every `Domain.<fqdn>.AppFolder` is computed from the bundle's real folder as Wrapp does: relative to that domain's `isDistPath` when the bundle is under it, else the two folders above the bundle, else `Company\Name`. |
| `New-AlwaysBluePackage` | `Test-WrappConfig` then `New-IntuneWin32Package` (Wrapp.Packager must be imported). |
| `Set-AlwaysBlueJsonValue`, `Expand-AlwaysBluePlaceholder`, `Get-AlwaysBluePlaceholderName` | The small tools the stages are built from, public because they are useful on their own. |
| `New-AlwaysBlueCatalogEntry` | `catalog\<Name>.json` from the template with a fresh `AlwaysBlueId`. |

## The result and error contract

Every stage cmdlet emits exactly one object of type `AlwaysBlue.Result`:
`Status` (`Succeeded`, `Skipped`, `Failed`), `Detail` (one line), `ErrorCode`
(`$null` unless failed) and the cmdlet's own properties (`BundlePath`,
`Sha256`, `IntunewinPath`, ...). Progress and what-was-done lines go to the
Information stream; problems that do not stop the stage go to the Warning
stream.

A failure is a terminating error whose `FullyQualifiedErrorId` starts with the
AlwaysBlue code and whose message starts with `[ABnnnn]`:

| Range | Class | The orchestrator |
|---|---|---|
| AB1xxx | transient (network, timeouts) | retries, then fails the app for this run |
| AB2xxx | provider (empty, rate limited, unparsable version) | counts toward Degraded |
| AB3xxx | integrity (size, hash, signature, signer, installer version, scan) | quarantines, never retries automatically |
| AB4xxx | validation (catalog, bundle source, Prepare step, Wrapp config, wrap) | skips the app until the input is fixed |
| AB9xxx | fatal (missing module, configuration) | ends the run |

## A full Prepare by hand

```powershell
Import-Module Evergreen
Import-Module .\modules\AlwaysBlue.Apps\AlwaysBlue.Apps.psd1
Import-Module .\modules\AlwaysBlue.Pipeline\AlwaysBlue.Pipeline.psd1

$entry = Get-Content .\catalog\GoogleChrome.json -Raw | ConvertFrom-Json
$sel   = Get-EvergreenApp -Name $entry.Source.App |
         Select-AlwaysBlueCandidate -Select @{ Channel = 'Extended'; Architecture = 'x64'; Type = 'zip' } -MinReleaseAgeDays 1
Test-AlwaysBlueVersionPolicy -Candidate $sel.Candidate.Version -Current '155.0.7970.61' -Policy Any

$file = $sel.Candidate | Save-EvergreenApp -CustomPath C:\AB\Downloads\Chrome
$ok   = Test-AlwaysBlueDownload -Path $file.FullName -Authenticode None -QuarantinePath C:\AB\Quarantine

$prep = Invoke-AlwaysBluePrepare -Packaging $entry.Packaging -Installer $file.FullName -DotVersion $sel.Candidate.Version `
          -Source \\fileserver\bundles\Google\Chrome\template -Destination C:\AB\Bundles\Chrome\156_0_8078_48 `
          -Name GoogleChrome -Company Google -Sha256 $ok.Sha256

Import-Module C:\Program' Files'\Wrapp\modules\IntuneWin32App\1.5.0\IntuneWin32App.psd1
Import-Module C:\Program' Files'\Wrapp\modules\Wrapp.Packager\Wrapp.Packager.psd1
New-AlwaysBluePackage -Bundle $prep.BundlePath -OutputPath C:\AB\Output\Chrome
```

Chrome's `Packaging.Prepare` in the catalog is two steps (expand the enterprise
zip into `{{Staging}}`, copy the MSI into `{{Binaries}}`) with
`PlaceInstaller` false and `SetupFile` naming the MSI. Adobe Reader needs no
step: `Keep: ["*.mst"]` carries the transform forward.

## Adding a Prepare verb

One file: `Private\Steps\Invoke-AlwaysBluePrepareStep<Verb>.ps1`, holding one
function of the same name with the signature `param ($Step, $Context, $Values,
$Label)`.

- `$Step` is the catalog step object as `ConvertFrom-Json` gives it; read
  fields with `Get-AlwaysBlueStepValue -Step $Step -Name Source` (returns
  `$null` when absent).
- `$Context` is a hashtable: `Installer`, `Staging`, `Bundle`, `Binaries`,
  `Previous`, `Version`, `DotVersion`, `Name`, `Company`, `Sha256`,
  `CatalogDir`.
- `$Values` is the placeholder table for `Expand-AlwaysBluePlaceholder`; use
  `Resolve-AlwaysBluePreparePath -Path ... -Root $Context["Staging"]` for a
  source and `-Root $Context["Bundle"]` for a destination, then
  `@(Resolve-AlwaysBlueGlob -Glob ...)` for file matching.
- When the source matches nothing call `Test-AlwaysBlueStepMissing -Step $Step
  -Label $Label -What <text> | Out-Null; return`: it throws `AB4004` unless the
  step says `Required: false`, in which case it warns and you return.
- Log one line per thing done with `Write-AlwaysBlueLog`.

The dispatcher (`Invoke-AlwaysBluePrepareStep`) finds the function by the
step's `Do` value; nothing else to register. Add the verb to the schema enum in
`schemas\catalog-entry.schema.json` so editors offer it, and a test in
`tests\AlwaysBlue.Pipeline.Tests\Prepare.Tests.ps1`.

## Tests

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests\AlwaysBlue.Pipeline.Tests\Invoke-Tests.ps1
```

Pester 5 plus PSScriptAnalyzer with the same rules as the Apps module
(lowercase keywords, one function per file, LF, UTF-8 without BOM).
