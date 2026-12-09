# Plan: custom verification, version checks and discovery after download

Written 2026-11-02 from the Chrome Enterprise failure: Evergreen reports
141.0.7390.66, the MSI inside says a ProductVersion Google never keeps in step
(a known vendor habit), and `Test-AlwaysBlueDownload` fails the download with
AB3005. Nothing in the policy can say "the discovered version is right, the
MSI's is not", and nothing can look inside the download for the truth.

The winget and Evergreen discovery and download paths stay as they are. What
changes is what a policy may say about proving a download, and what an
AlwaysBlue app (one with no feed to ask) may do before and after its download.
Everything a technician would write lives in the Pipeline module as verbs and
scripts, like the Prepare steps; C# only carries the policy and calls the cmdlet.

## 1. Policy switches for the built-in checks (fixes Chrome today)

`Integrity` gains two choices and loses nothing:

| Field | Values | Meaning |
| --- | --- | --- |
| `MsiVersion` | `Required` (today's behaviour, default), `Warn`, `Ignore` | Whether an MSI's ProductVersion must match the discovered version. `Warn` logs the difference and goes on; `Ignore` does not read it for the check (the ProductCode is still read for detection). |
| `Sha256` | adds `Ignore` to `IfProvided`, `Required`, `Pinned` | The provider's hash is not compared. The hash recorded when the version was first proven still applies (the same version must give the same bytes): a vendor that republishes a version with new bytes shows up as AB3002, which `AlwaysBlueService forget --version` clears on purpose. |

Chrome's policy becomes `"MsiVersion": "Ignore"` (or `Warn`), nothing else.

Files: `IntegritySpec` (CatalogEntry.cs), `catalog-entry.schema.json`,
`Test-AlwaysBlueDownload -MsiVersion`, `AcquireStage` passes it, the policy
editor's Integrity card (two dropdowns, help keys), `Download.Tests.ps1`,
`CatalogStore.Validate` (warn when `Ignore` is paired with `Authenticode: None`:
nothing then proves the file but the recorded hash).

## 2. Verification steps: `Integrity.Checks`

A list of declarative steps run by Acquire after the built-in checks pass,
each a verb with a file per verb under `Private/Checks/Invoke-AlwaysBlueCheck<Verb>.ps1`
(the Prepare steps' pattern), through one cmdlet `Test-AlwaysBlueDownloadChecks`:

```json
"Integrity": {
  "MsiVersion": "Ignore",
  "Checks": [
    { "Do": "TextVersion", "In": "VERSION.file", "Archive": "*.zip", "Pattern": "(\\d+\\.\\d+\\.\\d+\\.\\d+)", "OnMismatch": "Fail" },
    { "Do": "FileVersion", "In": "Installers/*.msi", "Archive": "*.zip", "Property": "ProductVersion", "OnMismatch": "Warn" },
    { "Do": "Script", "File": "checks/chrome.ps1", "Comment": "anything the verbs cannot say" }
  ]
}
```

| Verb | Reads | Says |
| --- | --- | --- |
| `TextVersion` | a text file (inside an archive when `Archive` names one, extracted to the staging folder once) | the version a regex's first group finds; `Scheme` optional (SystemVersion default) |
| `FileVersion` | a file's version resource or MSI property (`Property`: FileVersion, ProductVersion, or an MSI property name) | that version |
| `Hash` | the download, or a file inside the archive | that its SHA-256 is `Value` (a hash kept in the policy for an archive's inner installer) |
| `Signature` | a file inside the archive | that it carries a valid Authenticode signature from `SignerSubjects` / `SignerThumbprints` (an archive cannot be signed; its installer can) |
| `Script` | anything (`Inline` or `File`, as the Prepare Script verb) | passes by returning nothing; fails by throwing; returns `@{ Version = "x" }` to report the version it found |

Every verb that finds a version compares it with the discovered one, and
`OnMismatch` says what then: `Fail` (AB3008, the download is quarantined like
any integrity failure), `Warn`, or `Adopt` (part 3). A `Script` gets
`$AlwaysBlue` with `Path, Version, DotVersion, Sha256, Size, Signer, ProductCode,
ProductVersion, Staging, Name, Company, Source` and the module's own helpers
(`Get-AlwaysBlueMsiProperty`, `Expand-AlwaysBlueArchive`, the Apps module's
request helpers), so a check may call winget, a vendor page or the file
system as the technician sees fit. Scripts run in the Pipeline runspace under
`$ErrorActionPreference = 'Stop'`, never with `Invoke-Expression`.

Validation: an unknown verb or a missing `In`/`Pattern` is a policy error
(AB4001); a `Script` file must exist beside the catalog or in the bundle.
The policy editor gets a Checks list like the Prepare steps list (`StepRow`'s
pattern, one row per verb with the fields that verb uses).

## 3. The version found after the download: `Adopt`

For an app whose feed cannot name the version (an AlwaysBlue app with a fixed
download address, a vendor whose page lags), the truth is inside the download.
`OnMismatch: Adopt` makes a check's version the version of record:

- Discover's candidate keeps the feed's string as `SourceVersion` (a date, a
  build stamp, a `Last-Modified` value, or a wrong version); the adopted one
  becomes `Version` and `DotVersion`. The version state, the download folder's
  name, the record beside the file, the bundle and the package all use the
  adopted version; the state keeps `SourceVersion` beside it.
- The next discovery compares the feed's string with the current version's
  `SourceVersion` as well as its `Version`, so an unchanged feed is "Same" and
  nothing is downloaded again. A changed feed string is "Take", as today.
- An adopted version that is not newer than the current one is a downgrade
  verdict after the fact: the download is kept in the version's folder, the
  state records it, nothing is prepared, and the Downgrade notification goes
  out, as Discover does before a download.

Files: `VersionState.SourceVersion`, `VersionCandidate.SourceVersion`,
`DiscoverStage` (the "Same" test), `AcquireStage` (rename the version folder
and record when a check adopts), `Test-AlwaysBlueVersionPolicy` (unchanged;
called again with the adopted version), `Download record` gains
`SourceVersion`. Tests: Pester for each verb and for Adopt; Core tests for
the Same/Take decision with a `SourceVersion`.

## 4. AlwaysBlue apps: discovery before and after the download

What exists stays the way to write custom discovery: an app function
(`New-AlwaysBlueApp -Pattern GitHubRelease | StaticUrl | UpdateApi | FileDrop
...`) is a PowerShell script that returns Evergreen-shaped objects and may use
winget's module (`Get-AlwaysBlueWinGetVersion`), Evergreen, a vendor API or a
share, as the technician likes. Two gaps are filled:

- **A download whose version is unknown until it is opened.** The `StaticUrl`
  pattern (and a new `New-AlwaysBlueApp -Pattern StaticUrlStamped`) reports
  the server's `Last-Modified` and `Content-Length` from a HEAD request as
  `Version` under the `Date` scheme and marks the object `VersionFrom = Download`.
  The policy's `Integrity.Checks` then find the version inside with
  `OnMismatch: Adopt` (part 3). The feed stamp changing is what triggers a
  download; the stamp not changing costs one HEAD request per check.
- **A script between discovery and selection, for any source.**
  `Source.AfterDiscover` names a script (`Inline` or `File`) that receives
  `$Candidates` (the objects the source returned) and returns the objects to
  select from: drop a build, fix a version string from a vendor page, add a
  property to filter on. It runs for winget and Evergreen apps too, after
  their untouched discovery and before `Select-AlwaysBlueCandidate`. Cmdlet:
  `Invoke-AlwaysBlueDiscoverScript`; the `discover` CLI and the editor's Check
  versions show its effect.

Nothing in the winget or Evergreen modules changes.

## 5. Worked examples

**Chrome Enterprise (Evergreen, MSI).** `"Integrity": { "MsiVersion": "Ignore" }`.
Optional belt and braces: `Checks: [ { "Do": "TextVersion", "In": "VERSION.file",
"Archive": "*.zip", "Pattern": "(\\d+(\\.\\d+){3})", "OnMismatch": "Fail" } ]`
when the policy downloads the bundle zip instead of the MSI.

**A vendor with a fixed download link and no feed (AlwaysBlue app).**
`New-AlwaysBlueApp -Name VendorTool -Pattern StaticUrlStamped -Uri https://vendor/tool.zip`;
policy `Version.Scheme: Date`, `Checks: [ { "Do": "FileVersion", "In": "tool/setup.exe",
"Archive": "*.zip", "Property": "FileVersion", "OnMismatch": "Adopt" } ]`.
The run downloads when the server's stamp changes, reads the real version from
the setup inside, names the version after it, and bundles as usual.

**A winget app whose installer is an archive with the real installer inside.**
Discovery and download from winget as today; `Checks` with `Signature` on the
inner installer and `FileVersion` with `OnMismatch: Fail`.

## Order, size and checks

1. Part 1 (small: cmdlet parameter, two enums, editor dropdowns) - unblocks Chrome.
2. Part 2 without `Adopt` (the verbs and the Script hook, Pester per verb).
3. Part 3 `Adopt` and `SourceVersion` (state and Discover changes, Core tests).
4. Part 4 (`StaticUrlStamped` pattern, `AfterDiscover` script).

Each part runs `scripts/Test-Change.ps1`; the help scan stays at its baseline;
`AGENTS.md` gains the verbs and the `SourceVersion` rule. The policy schema
stays backward compatible: a policy without `Checks` or `MsiVersion` behaves
exactly as today.

## Addendum: the version check covers every installer type

`Integrity.MsiVersion` became `Integrity.InstallerVersion`: the built-in check
reads the version the download carries whatever its type
(`Get-AlwaysBlueInstallerVersion`: an .msi's ProductVersion, an .exe or .dll's
version resource, ProductVersion then FileVersion, an .msix or .appx Identity
version; an .msp, a .zip or an .exe without a version resource carries none and
is not compared). It compares the parts both versions have, so a missing
trailing part is no difference, and passes when any version the file carries
agrees. Values: `Default` (an .msi must match, other types only warn, so
nothing that downloaded before starts failing), `Required` (every type must
match), `Warn`, `Ignore`. The old name is still read and never written; its
`Required` reads as `Default`. Chrome's policy says `"InstallerVersion": "Ignore"`.
