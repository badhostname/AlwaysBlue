# AlwaysBlue.Sources.Chocolatey

Chocolatey's community packages as a source of versions and installers,
without Chocolatey on the machine and without running any package script.
It asks the [community feed](https://community.chocolatey.org/packages) for a
package's newest versions, reads what each version downloads, and returns
objects in the same shape as `Get-EvergreenApp`, so `Select-AlwaysBlueCandidate`,
the download check and the rest of the pipeline treat them the same way.

```powershell
Import-Module .\modules\AlwaysBlue.Sources.Chocolatey\AlwaysBlue.Sources.Chocolatey.psd1
Import-Module .\modules\AlwaysBlue.Pipeline\AlwaysBlue.Pipeline.psd1

Get-AlwaysBlueChocolateyVersion -PackageId googlechrome |
    Select-AlwaysBlueCandidate -Select @{ Architecture = 'x64'; Type = 'msi' }
```

In an app policy: `"Source": { "Provider": "Chocolatey", "App": "googlechrome", "Select": { ... } }`.

AlwaysBlue never installs the nupkg. It takes the **vendor's** installer that
the package would have downloaded, so the app is packaged exactly like an
Evergreen or winget one.

## Where the download comes from

The package is a nupkg (a zip). For each of the newest versions
(`-VersionCount`, default 3) AlwaysBlue downloads it, checks it against the
feed's SHA-512, and reads, in this order:

| `InstallerSource` | What is read | Example |
| --- | --- | --- |
| `Script` | `tools\chocolateyInstall.ps1`, parsed (never run) with PowerShell's parser: the `url` / `url64bit`, `checksum` / `checksum64`, `checksumType`, `fileType` and `silentArgs` of the argument hashtable, of `Install-ChocolateyPackage` and its relatives (named or positional), or of `$url`-style variables. Only plain strings, variables holding them, and `$env:ChocolateyPackageVersion` count. | googlechrome, vscode.install |
| `Verification` | For a package that **embeds** its installer, `legal\VERIFICATION.txt`, which names the vendor's URL and checksum in the community template (`64-Bit: <https://...>`, `checksum64: ...`) | 7zip.install, notepadplusplus.install, git.install |
| `Package` | Neither, but the nupkg holds an installer: the nupkg itself (`Type` `nupkg`, `FileName` `<id>.<version>.nupkg`, `Sha256` of the nupkg) with `EmbeddedFile` naming the installer inside. A Prepare step expands it. | rare |

`Script` and `Verification` are **heuristics** (`Heuristic` is `$true`): the
packages are written by hand. Keep the policy's signature check (Authenticode
Required, with the vendor in Signer subjects): the URL is the vendor's, and the
signature proves the file is too.

Some packages cannot be read and fail with **AB2001**, saying why:

- A **metapackage** installs nothing itself (`vlc` only depends on
  `vlc.install`): the message names the package to use.
- A script that **works out its download when it runs** (Firefox picks it by
  language) and embeds nothing: use the winget or Evergreen source for it.

A vendor URL with no version in it (Chrome's
`googlechromestandaloneenterprise64.msi`) always serves the newest file, so the
checksum of an older package version no longer matches it: only the newest
version downloads cleanly, which is the one AlwaysBlue wants.

## What it returns

| Property | From |
| --- | --- |
| `Version` | the package version (Chocolatey's, which usually is the vendor's) |
| `Architecture` | `x64` for `url64bit` / `file64` / a 64-bit label, `x86` for `url` when there is also a 64-bit one, else from the file name; `neutral` when nothing says |
| `Type`, `InstallerType` | the file type (`msi`, `exe`, `msix`, `zip`) from the URL or `fileType`; `nupkg` for the package itself (then `InstallerType` is the embedded file's) |
| `Date` | the day the version was published on the feed |
| `Sha256` | the checksum, when it is a SHA-256 (most are; some packages still use SHA-1 or MD5, kept in `Checksum` and `ChecksumType`) |
| `URI` | the vendor URL (or the nupkg's for `Package`) |
| `FileName` | set when the URL has no file name (`.../win32-x64/stable`), so the download keeps its extension |
| `SilentArgs`, `SoftwareName` | the script's, when they are plain strings |
| `PackageIdentifier`, `PackageName`, `Publisher` | the feed's ID, title and authors |
| `InstallerSource`, `Heuristic`, `EmbeddedFile` | see above |
| `ManifestUrl`, `PackageSourceUrl`, `ProjectUrl`, `Source` | the package's page, its source on GitHub, the vendor's page; `Chocolatey` |

Pre-releases and versions not yet approved by the moderators are left out
(`-IncludePrerelease` keeps pre-releases).

## Network and cache

- One feed query per check (`FindPackagesById()`, newest published first).
  The community feed rate-limits heavy use; a refusal (429) is AB2002 and the
  next check tries again. `-Source` points at an internal mirror of the feed.
- Each version's nupkg is downloaded once: what was read from it is cached as
  JSON under `ALWAYSBLUE_CHOCOLATEY_CACHE` (AlwaysBlue sets
  `<DataRoot>\Cache\Chocolatey`; by hand, `%TEMP%\AlwaysBlue\Chocolatey`), keyed
  by the package hash, so a re-published package is read again. Packages that
  embed their installer are a few MB to download that once. The cache is safe
  to delete.
- `-FeedPath <folder>` reads `<folder>\feed.xml` and a `<version>\` folder (or
  `<id>.<version>.nupkg`) per version instead, with no network: the tests use
  it with the packages saved in `tests/AlwaysBlue.Sources.Tests/Fixtures/Chocolatey/`
  (their embedded installers replaced by empty files).

## Errors

| Code | When |
| --- | --- |
| AB2001 | No such package; no approved release; a metapackage; nothing AlwaysBlue can read as a download |
| AB2002 | The feed is rate limiting (429) |
| AB2003 | The feed answered with another error, or a nupkg that is not a zip |
| AB3002 | A nupkg does not match the feed's SHA-512 (it is not read) |
| AB1001 | Network failure or a feed server error (retried by the run) |

## Reading one script by hand

`ConvertFrom-AlwaysBlueChocolateyScript -Script (Get-Content .\tools\chocolateyInstall.ps1 -Raw) -Version 1.2.3`
shows what AlwaysBlue reads from a script, and `Unresolved` lists the values
it found but could not know without running it.
`ConvertFrom-AlwaysBlueChocolateyVerification -Text (Get-Content .\legal\VERIFICATION.txt -Raw)`
does the same for the verification notes.
