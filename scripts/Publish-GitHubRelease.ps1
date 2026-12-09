<#
.SYNOPSIS
    Publishes the release scripts\Publish-Release.ps1 built to GitHub: pushes the branch and creates the release
    v<version> with Setup.exe, the Velopack packages and a releases.win.json scoped to this release.

.DESCRIPTION
    Adapted from Wrapp's scripts\Publish-GitHubRelease.ps1, with the GitHub CLI (gh) doing the API calls. Velopack's
    GithubSource (the GUI's Settings > Updates, UpdateService) reads releases.win.json from the latest release's own
    assets and downloads each package it names from that SAME release, so the manifest uploaded here lists only this
    release's full package and, when there is one, its delta. The release notes are the top CHANGELOG section, which
    must be [<version>].

    Needs: gh signed in as the repository owner (gh auth status), git, and the artifacts in -ReleasesDir.

.PARAMETER Repo
    owner/name of the GitHub repository (default badhostname/AlwaysBlue). It must exist.

.PARAMETER Branch
    The local branch pushed to the repository's main (default main).

.PARAMETER DryRun
    Checks the version, the assets and the notes; pushes and creates nothing.

.EXAMPLE
    .\scripts\Publish-Release.ps1; .\scripts\Publish-GitHubRelease.ps1
#>
[CmdletBinding()]
param(
    [string] $Repo = 'badhostname/AlwaysBlue',
    [string] $Branch = 'main',
    [string] $ReleasesDir,
    [switch] $SkipPush,
    [switch] $DryRun
)

$ErrorActionPreference = 'Stop'
# $PSScriptRoot is empty in Windows PowerShell's param() defaults: resolve here.
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $ReleasesDir) { $ReleasesDir = Join-Path $repoRoot 'releases' }
$ReleasesDir = [System.IO.Path]::GetFullPath($ReleasesDir)
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'The GitHub CLI (gh) is not installed.' }

# ---- version and tag ----
$props = [xml](Get-Content (Join-Path $repoRoot 'Directory.Build.props') -Raw)
$prefix = ($props.Project.PropertyGroup.VersionPrefix | Where-Object { $_ }) | Select-Object -First 1
$suffix = ($props.Project.PropertyGroup.VersionSuffix | Where-Object { $_ }) | Select-Object -First 1
$version = if ($suffix) { "$prefix-$suffix" } else { $prefix }
$tag = "v$version"
Write-Host "==> AlwaysBlue $version (tag $tag) -> $Repo" -ForegroundColor Cyan

# ---- assets, with the manifest scoped to this release ----
$setup = Join-Path $ReleasesDir 'AlwaysBlueApp-win-Setup.exe'
$fullPkg = Join-Path $ReleasesDir "AlwaysBlueApp-$version-full.nupkg"
$deltaPkg = Join-Path $ReleasesDir "AlwaysBlueApp-$version-delta.nupkg"
$manifest = Join-Path $ReleasesDir 'releases.win.json'
foreach ($required in @($setup, $fullPkg, $manifest)) {
    if (-not (Test-Path $required)) { throw "Missing asset: $required. Run scripts\Publish-Release.ps1 first." }
}
$uploadNames = @("AlwaysBlueApp-$version-full.nupkg")
if (Test-Path $deltaPkg) { $uploadNames += "AlwaysBlueApp-$version-delta.nupkg" }
$feed = [System.IO.File]::ReadAllText($manifest) | ConvertFrom-Json
$kept = @($feed.Assets | Where-Object { $uploadNames -contains $_.FileName })
if ($kept.Count -eq 0) { throw "releases.win.json lists no package for ${version}: repack before publishing." }
$scopedDir = Join-Path ([IO.Path]::GetTempPath()) "alwaysblue-release-$version-manifest"
New-Item -ItemType Directory -Path $scopedDir -Force | Out-Null
$scopedManifest = Join-Path $scopedDir 'releases.win.json'
[System.IO.File]::WriteAllText($scopedManifest, (@{ Assets = $kept } | ConvertTo-Json -Depth 8), (New-Object System.Text.UTF8Encoding $false))
$assets = @($setup, $fullPkg)
if (Test-Path $deltaPkg) { $assets += $deltaPkg }
$assets += $scopedManifest
foreach ($a in $assets) { Write-Host ("    {0}  {1:N1} MB" -f (Split-Path $a -Leaf), ((Get-Item $a).Length / 1MB)) }

# ---- notes: the top CHANGELOG section ----
$changelog = [System.IO.File]::ReadAllText((Join-Path $repoRoot 'CHANGELOG.md'), [System.Text.Encoding]::UTF8)
$sections = [regex]::Matches($changelog, '(?ms)^## \[.+?$.*?(?=^## \[|\z)')
if ($sections.Count -eq 0) { throw 'Could not read a version section from CHANGELOG.md' }
$notes = $sections[0].Value.Trim()
if ($notes -notmatch ('^## \[' + [regex]::Escape($version) + '\]')) { throw "The top CHANGELOG section is not [$version]: add the entry before releasing." }
$notes = ($notes -replace '(?ms)\s*---\s*\z', '').Trim()
$notesPath = Join-Path $scopedDir 'notes.md'
[System.IO.File]::WriteAllText($notesPath, $notes, (New-Object System.Text.UTF8Encoding $false))

if ($DryRun) {
    Write-Host 'Dry run: version, assets and notes check out. Nothing pushed or created.' -ForegroundColor Green
    return
}

# ---- push ----
if (-not $SkipPush) {
    $remoteUrl = "https://github.com/$Repo.git"
    $origin = (git -C $repoRoot remote get-url origin 2>$null)
    if (-not $origin) { git -C $repoRoot remote add origin $remoteUrl }
    elseif ($origin.Trim() -ne $remoteUrl) { throw "origin is $origin, not ${remoteUrl}: fix the remote or pass -Repo." }
    Write-Host "==> git push origin $Branch" -ForegroundColor Cyan
    git -C $repoRoot push -u origin "$($Branch):refs/heads/main"
    if ($LASTEXITCODE -ne 0) { throw 'git push failed.' }
}

# ---- release: created, or resumed when it exists (assets replaced) ----
$target = (git -C $repoRoot rev-parse $Branch).Trim()
# Probe without Stop: Windows PowerShell turns a native command's stderr ("release not found") into a terminating error.
$ErrorActionPreference = 'Continue'
gh release view $tag --repo $Repo 2>$null | Out-Null
$exists = $LASTEXITCODE -eq 0
$ErrorActionPreference = 'Stop'
if ($exists) {
    Write-Host "==> Release $tag exists: replacing its assets and notes" -ForegroundColor Cyan
    gh release edit $tag --repo $Repo --notes-file $notesPath
    if ($LASTEXITCODE -ne 0) { throw 'gh release edit failed.' }
    gh release upload $tag @assets --repo $Repo --clobber
}
else {
    Write-Host "==> Creating release $tag" -ForegroundColor Cyan
    gh release create $tag @assets --repo $Repo --target $target --title "AlwaysBlue $version" --notes-file $notesPath --latest
}
if ($LASTEXITCODE -ne 0) { throw 'Creating or uploading the release failed.' }
Remove-Item $scopedDir -Recurse -Force
$published = gh release view $tag --repo $Repo --json url,assets | ConvertFrom-Json
Write-Host $published.url -ForegroundColor Green
foreach ($a in $published.assets) { Write-Host ("    {0}  {1:N1} MB  {2}" -f $a.name, ($a.size / 1MB), $a.state) }
