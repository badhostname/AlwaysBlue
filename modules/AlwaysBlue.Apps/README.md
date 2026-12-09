# AlwaysBlue.Apps

A PowerShell module in the pattern of [Evergreen](https://github.com/EUCPilots/evergreen-module) for AlwaysBlue's own catalog of application functions: it returns the latest version and download URL for applications that are not in the Evergreen catalog (internal file drops, vendor feeds, GitHub releases, and so on).

```powershell
Import-Module .\modules\AlwaysBlue.Apps\AlwaysBlue.Apps.psd1

Find-AlwaysBlueApp                               # list the catalog (Name, Application, Link, Fragile)
Get-AlwaysBlueApp -Name AlwaysBlueSample         # alias: gaba
Get-AlwaysBlueApp -Name FileDrop -AppParams @{ Path = "\\server\drop\MyApp"; Filter = "*.msi" }
Get-AlwaysBlueApp -Name FileDrop -AppParams @{ Path = "D:\drop" } | Save-AlwaysBlueApp -Path "D:\cache"
Test-AlwaysBlueApp -InputObject (Get-AlwaysBlueApp -Name AlwaysBlueSample)
Export-AlwaysBlueManifest -Name FileDrop
Get-AlwaysBlueAppsPath; Get-AlwaysBlueAppsVersion
Get-AlwaysBlueAppPattern                         # patterns New-AlwaysBlueApp can generate
New-AlwaysBlueApp -Name MyApp -Pattern GitHubRelease -Application "My App" -Repository owner/repo -MatchFileTypes "\.msi$"
```

## Layout

| Folder / file | Purpose |
| --- | --- |
| `Public/` | Exported functions, one per file (filename == function name). |
| `Private/`, `Shared/` | Helpers vendored from Evergreen (see `THIRD-PARTY-NOTICES.txt`). Helpers whose name contained "Evergreen" are renamed, e.g. `Invoke-AlwaysBlueRestMethod`, `Invoke-AlwaysBlueWebRequest`, `Get-AlwaysBlueUserAgent`, `New-AlwaysBluePath`. All others keep their Evergreen names (`Get-GitHubRepoRelease`, `Get-FunctionResource`, `Get-Architecture`, ...). |
| `Apps/Get-<Name>.ps1` | One app function per file. Dot-sourced on demand by `Get-AlwaysBlueApp`. |
| `Manifests/<Name>.json` | One manifest per app, passed to the app function as `$res`. |
| `Templates/<Pattern>.ps1.template`, `Templates/<Pattern>.json.template` | Pattern templates rendered by `New-AlwaysBlueApp`. |
| `AlwaysBlue.Apps.json` | Module resource strings (user agents, filters, GitHub property lists). |
| `.rules/` | PSScriptAnalyzer settings and the `Measure-LowercaseKeyword` custom rule (copied from evergreen-apps). |

## Adding an app function

`New-AlwaysBlueApp` writes a working `Apps/Get-<Name>.ps1` and `Manifests/<Name>.json` from a pattern template, checks that the function parses and that `Find-AlwaysBlueApp` lists it, and returns `{ Name; FunctionPath; ManifestPath; Pattern }`:

```powershell
New-AlwaysBlueApp -Name "PowerShellGitHub" -Pattern "GitHubRelease" -Application "PowerShell" -Repository "PowerShell/PowerShell" -MatchFileTypes "\.msi$"
Get-AlwaysBlueApp -Name "PowerShellGitHub"
```

Pick the pattern with `Get-AlwaysBlueAppPattern` (one line per pattern with the parameters it needs and an example):

| Pattern | Source | Needs | Helper used |
| --- | --- | --- | --- |
| `GitHubRelease` | Latest GitHub release assets | `-Repository owner/name` | `Get-GitHubRepoRelease` |
| `GitLabRelease` | Assets of the newest GitLab release | `-Repository group/project` (or project ID) | `Get-GitLabRepoRelease` |
| `SourceForge` | Files of the best Windows release | `-Repository <project name>` | `Get-SourceForgeRepoRelease` |
| `StaticUrl` | Evergreen vendor link that redirects to the versioned installer | `-Uri <download link>` | `Resolve-SystemNetWebRequest` |
| `UpdateApi` | Vendor JSON/XML update feed | `-Uri <feed URL>` | `Invoke-AlwaysBlueRestMethod` |
| `FileDrop` | Installers in a local or UNC folder | `-Uri <folder>` | `Get-ChildItem` |

Common parameters: `-Application` (display name, required), `-Source` (vendor URL, derived from the repository or URL when omitted), `-MatchFileTypes` (regex selecting the files to return, e.g. `\.msi$`), `-MatchVersion` (regex with one capture group that extracts the version, default `(\d+(\.\d+){1,4}).*`), `-Fragile`, `-Path` (apps folder, default `Get-AlwaysBlueAppsPath`) and `-Force` (overwrite an existing `Get-<Name>`). `Name` must match `^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$`.

What to edit afterwards:

1. `Manifests/<Name>.json`: fill in `Install.Setup` (glob of the installer, e.g. `PowerShell*.msi`) and `Install.Physical/Virtual.Arguments` (silent switches); they are empty by default. Tighten `Get.MatchFileTypes` / `Get.MatchVersion` if too many files or the wrong version come back. Set `"Fragile": true` for sources that break often.
2. `Apps/Get-<Name>.ps1`: the `.NOTES` block explains the manifest keys for that pattern.
   - `UpdateApi`: complete the `# TODO` block, which maps the feed to `$Version` and `$Uri` (the example expects `{ "version": "...", "url": "..." }`). Run `Get-AlwaysBlueApp -Name <Name> -Verbose` to see the raw feed. Set `Get.Download.Uri` in the manifest when the feed has no download link.
   - `StaticUrl`: if the version is not in the resolved file name, change `Get.MatchVersion` or match against the whole URL as described in the function.
   - `GitLabRelease`: `Get.Uri` uses the URL-encoded project path (`group%2Fproject`); set `$env:GITLAB_TOKEN` for private projects.
3. Run `Get-AlwaysBlueApp -Name <Name>` and check `Version` and `URI`, then run the tests and analyzer:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\AlwaysBlue.Apps.Tests\Invoke-Tests.ps1
   ```

The templates are in `Templates/<Pattern>.ps1.template` and `Templates/<Pattern>.json.template`; tokens `{{Name}}`, `{{Application}}`, `{{Source}}`, `{{Repository}}`, `{{RepositoryEncoded}}`, `{{Uri}}`, `{{MatchFileTypes}}`, `{{MatchVersion}}`, `{{Fragile}}` and `{{Date}}` are replaced by plain string replacement (values are JSON-escaped in the manifest template). Edit a template to change what every new function of that pattern looks like.

### By hand

A function written by hand needs the same two files. `Manifests/<Name>.json`:

```json
{
    "Name": "Display name",
    "Source": "https://vendor.example.com/",
    "Fragile": false,
    "Get": { "Uri": "https://api.github.com/repos/owner/repo/releases/latest", "MatchVersion": "(\d+(\.\d+){1,4}).*", "MatchFileTypes": "\.msi$" },
    "Install": { "Setup": "*.msi", "Physical": { "Arguments": "/quiet", "PostInstall": [] }, "Virtual": { "Arguments": "/quiet", "PostInstall": [] } }
}
```

`Apps/Get-<Name>.ps1` contains exactly one function named `Get-<Name>` that follows the evergreen-apps conventions (lowercase keywords and constants, LF line endings, UTF-8 without BOM) and emits objects with at least `Version` and `URI` (add `Sha256` when the source publishes one; `Save-AlwaysBlueApp` verifies it):

```powershell
function Get-<Name> {
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, Position = 0)]
        [ValidateNotNull()]
        [System.Management.Automation.PSObject]
        $res = (Get-FunctionResource -AppName ("$($MyInvocation.MyCommand)".Split("-"))[1])
    )
    Get-GitHubRepoRelease -Uri $res.Get.Uri -MatchVersion $res.Get.MatchVersion -Filter $res.Get.MatchFileTypes
}
```

Extra parameters on the function can be supplied by callers with `Get-AlwaysBlueApp -AppParams @{ ... }` (see `Apps/Get-FileDrop.ps1`).

## Shipped app functions

- `AlwaysBlueSample`: a working sample of the GitHub-release pattern (the latest PowerShell x64 zip from `PowerShell/PowerShell`; PowerShell 7.7 stopped publishing an MSI there).
- `FileDrop`: lists installers in a local or UNC folder. `Version` comes from `VersionInfo.ProductVersion`, then `FileVersion`, then a `version.json` beside the file (`{ "Version": "1.2.3" }`). Emits `Version`, `URI` (`file:///...`), `Sha256`, `Size`, `Type`, `Filename`, `Date`.
- `AWSWickr`: the AWS Wickr desktop client for Windows, one object per channel (`Pro`, `Enterprise`). Wickr's "latest" link per channel redirects to the versioned MSI on S3; the version is read from that file name. The link answers GET only, so it goes through `Resolve-AlwaysBlueDownloadUri`. Installs per user (`MSIINSTALLPERUSER=1`).

## Helpers for a vendor without a feed

Evergreen's helpers read feeds and APIs (`Invoke-AlwaysBlueRestMethod`, `Invoke-AlwaysBlueWebRequest`, `Resolve-SystemNetWebRequest`, `Get-GitHubRepoRelease`...). Three more, adapted from the HoC UpdaterCore scripts, cover a vendor that offers only a download page or a bare link. They are private to the module, for app functions to call:

| Helper | What it does |
| --- | --- |
| `Resolve-AlwaysBlueDownloadUri -Uri <link>` | Follows a link to its final address and reads the headers without downloading the body (one GET, so a link that hangs on HEAD still resolves). Returns `ResponseUri`, `Filename` (Content-Disposition first, then the address), `ContentLength`, `ContentType`, `LastModified`, `StatusCode`; tries the module's user agent, then a browser's and a crawler's. |
| `Get-AlwaysBlueWebVersion -Uri <page> -Pattern <regex>` (or `-String`) | Reads a version from a page's content, or from text, with a regex whose first group is the version. `-All` returns every distinct match in order; `-ReplaceWithDot` turns `1_2_3` into `1.2.3` first. |
| `Get-AlwaysBlueWebLink -Uri <page> -Pattern <regex>` | Returns the first link on a page whose `href` (or `-MatchProperty`) matches, as an absolute address (relative links resolve against the page, HTML entities are decoded). `-All` returns every match; `-ReturnProperty innerText` returns the link's text instead. |

A function that reads a page is marked `"Fragile": true` in its manifest: a page changes without notice, so scheduled runs skip it until the policy sets `Source.AllowFragile`. Tests: `tests/AlwaysBlue.Apps.Tests/WebHelpers.Tests.ps1` (offline, the request is mocked).

## How it differs from Evergreen

- `Apps/` and `Manifests/` ship inside the module folder. There is no `Update-` command and no GitHub sync, and nothing is downloaded to `%LOCALAPPDATA%`. Set `$env:ALWAYSBLUE_APPS_PATH` to point at a different catalog folder.
- No network calls at import time.
- `Save-AlwaysBlueApp` computes the SHA256 of every file it emits (as a `Sha256` NoteProperty on the `FileInfo`) and, when the input object carries a `Sha256` property, verifies it (case-insensitive), deletes the file and throws on mismatch.
- `Test-AlwaysBlueApp` also returns the HTTP `StatusCode`.
- `Find-AlwaysBlueApp` returns a `Fragile` flag read from each manifest (default `false`).

Portions derived from Evergreen, MIT License, Copyright (c) 2018 Aaron Parker. See `THIRD-PARTY-NOTICES.txt`.
