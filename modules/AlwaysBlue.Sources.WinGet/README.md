# AlwaysBlue.Sources.WinGet

winget as a source of versions and installers, without winget on the machine.
It reads the public package manifests in
[microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) and returns
objects in the same shape as `Get-EvergreenApp`, so `Select-AlwaysBlueCandidate`,
the download check and the rest of the pipeline treat them the same way.

```powershell
Import-Module .\modules\AlwaysBlue.Sources.WinGet\AlwaysBlue.Sources.WinGet.psd1
Import-Module .\modules\AlwaysBlue.Pipeline\AlwaysBlue.Pipeline.psd1

Get-AlwaysBlueWinGetVersion -PackageIdentifier 7zip.7zip |
    Select-AlwaysBlueCandidate -Select @{ Architecture = 'x64'; Type = 'msi' }
```

In an app policy: `"Source": { "Provider": "WinGet", "App": "7zip.7zip", "Select": { ... } }`.

## What it returns

One object per installer of the newest versions (`-VersionCount`, default 3):

| Property | From the manifest |
| --- | --- |
| `Version` | `PackageVersion` |
| `Architecture` | `x64`, `x86`, `arm64`, `arm`, `neutral` |
| `Type` | the file type (`msi`, `exe`, `msix`, `zip`), from the URL or, when the URL has none, from `InstallerType` |
| `InstallerType` | winget's own type (`wix`, `msi`, `nullsoft`, `inno`, `burn`, `exe`, `zip`...) |
| `Scope` | `machine`, `user`, or empty when the installer does not say |
| `Language`, `Date` | `InstallerLocale`, `ReleaseDate` |
| `Sha256`, `URI` | `InstallerSha256` (lower case), `InstallerUrl` |
| `PackageName`, `Publisher` | the newest version's default-locale manifest |
| `ProductCode`, `UpgradeCode`, `SilentArgs`, `CustomArgs`, `UpgradeBehavior`, `MinimumOSVersion`, `ElevationRequirement` | the installer entry |
| `ManifestUrl`, `Source` | the version folder on GitHub; `WinGet` |

Root-level fields of the installer manifest are defaults that an installer
entry overrides, and `InstallerSwitches` merge key by key, as winget does.
Installers only for platforms other than `Windows.Desktop` are left out. Older
single-file (`singleton`) manifests are read too.

When several installers share the newest version, `Select-AlwaysBlueCandidate`
prefers x64, then neutral, x86, arm64, arm, and a machine-wide installer over a
per-user one, for whatever `Select` leaves open.

## Network, rate limit and cache

- One GitHub contents API call lists the package's version folders. It carries
  `GITHUB_TOKEN` when set (AlwaysBlue exports it from `GitHubToken`). Anonymous
  calls are limited to 60 an hour; with a token an unchanged folder answers
  304 from the cached ETag and costs nothing.
- Manifest files come from `raw.githubusercontent.com` and are cached under
  `ALWAYSBLUE_WINGET_CACHE` (AlwaysBlue sets `<DataRoot>\Cache\WinGet`; by hand,
  `%LOCALAPPDATA%\AlwaysBlue\Cache\WinGet`), keyed by version folder and its
  git tree hash, so a manifest corrected in winget-pkgs is read again. The
  cache is safe to delete.
- `-ManifestPath <folder>` reads a local folder of version folders instead,
  with no network: the tests use it with the manifests in
  `tests/AlwaysBlue.Sources.Tests/Fixtures/`.

## Errors

| Code | When |
| --- | --- |
| AB2001 | No such package (Package IDs are case-sensitive), or no version folder holds an installer manifest |
| AB2002 | The GitHub API rate limit is exhausted: set `GitHubToken` |
| AB2003 | GitHub answered with another error |
| AB2004 | A manifest line the YAML reader does not understand |
| AB1001 | Network failure or a GitHub server error (retried by the run) |

## What a package is

`Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier <Id> [-Version <v>]` returns
one object (`AlwaysBlue.WinGetPackageInfo`) from the default-locale manifest:
`PackageName`, `Publisher`, `Description` (the short one when there is no
long one), `Homepage`, `License`, `LicenseUrl`, `ReleaseNotesUrl`, `Tags`,
`Moniker`, and the manifest's own icon (`IconUrl`, `IconSha256`; default
theme, PNG, largest size first). With `-Version`, such as the latest version
winget's index names, it reads two raw files and makes no API call, so it is
free of the GitHub API's rate limit (raw.githubusercontent.com still refuses
anonymous requests now and then with 429). The Catalog reads descriptions from
winget's CDN instead and uses this only when the CDN cannot be read; a package
with no icon in its manifest takes one from the icon list (`catalog\_icons.json`).

## Commands

- `Get-AlwaysBlueWinGetVersion -PackageIdentifier <Id> [-VersionCount 3] [-ManifestPath <folder>] [-CachePath <folder>]`
- `Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier <Id> [-Version <v>] [-ManifestPath <folder>] [-CachePath <folder>]`
- `Get-AlwaysBlueWinGetManifestPath -PackageIdentifier <Id>`: the folder in winget-pkgs (`manifests/7/7zip/7zip`).
- `ConvertFrom-AlwaysBlueWinGetYaml -Yaml <text>`: the YAML subset winget manifests use, every scalar kept as a string.

Windows PowerShell 5.1 and PowerShell 7. Tests:
`powershell -File tests/AlwaysBlue.Sources.Tests/Invoke-Tests.ps1`.
