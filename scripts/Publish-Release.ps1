<#
.SYNOPSIS
    Builds a distributable AlwaysBlue release (Setup.exe + Velopack update packages) from the current tree.

.DESCRIPTION
    Adapted from Wrapp's scripts\Publish-Release.ps1. Pipeline: tests -> a fresh self-contained publish of the GUI
    (AlwaysBlue.exe) and the command line / service (AlwaysBlueService.exe) into ONE folder -> the PowerShell modules,
    the bundle templates, a pinned copy of the Evergreen module, the example configuration, the catalog seed, the
    schemas, the runbooks and the service installer beside them -> release notes from the top CHANGELOG section ->
    `vpk pack` (delta against the previous release found in -ReleasesDir).

    The installed layout (%LOCALAPPDATA%\AlwaysBlueApp\current\) is what AlwaysBlueConfig.Resolve looks for when no
    repository is around: modules\<name>\ and templates\bundles\ beside the exe. The packId is AlwaysBlueApp, never
    AlwaysBlue: %LOCALAPPDATA%\AlwaysBlue is the GUI's own data folder (settings, app.log).

    Prereqs: the .NET 8 SDK, and the Velopack CLI (`dotnet tool install -g vpk`, the version of the Velopack package
    the GUI references). The Evergreen module comes from the PowerShell Gallery (its latest release), or from
    reference\evergreen-module when the Gallery cannot be reached.

.PARAMETER ReleasesDir
    The local release store. vpk reads the previous release here to build the delta package and writes the new
    artifacts into it. Keep it between releases (it is gitignored).

.PARAMETER SkipTests
    Skips scripts\Test-Change.ps1 -Suite All (only when the tree was just validated).

.EXAMPLE
    .\scripts\Publish-Release.ps1
    .\scripts\Publish-GitHubRelease.ps1
#>
[CmdletBinding()]
param(
    [string] $ReleasesDir,
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
# $PSScriptRoot is empty in Windows PowerShell's param() defaults: resolve here.
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $ReleasesDir) { $ReleasesDir = Join-Path $repoRoot 'releases' }
$ReleasesDir = [System.IO.Path]::GetFullPath($ReleasesDir)

# ---------------------------------------------------------------------------
# 0. The version: Directory.Build.props VersionPrefix (+ VersionSuffix), SemVer2 for Velopack
# ---------------------------------------------------------------------------
$props = [xml](Get-Content (Join-Path $repoRoot 'Directory.Build.props') -Raw)
$prefix = ($props.Project.PropertyGroup.VersionPrefix | Where-Object { $_ }) | Select-Object -First 1
$suffix = ($props.Project.PropertyGroup.VersionSuffix | Where-Object { $_ }) | Select-Object -First 1
if (-not $prefix) { throw 'VersionPrefix not found in Directory.Build.props' }
if ($prefix -notmatch '^\d+\.\d+\.\d+$') { throw "VersionPrefix '$prefix' is not MAJOR.MINOR.PATCH; Velopack requires SemVer2." }
$version = if ($suffix) { "$prefix-$suffix" } else { $prefix }
Write-Host "==> Packaging AlwaysBlue $version" -ForegroundColor Cyan

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) { throw 'The Velopack CLI is not installed. Run: dotnet tool install -g vpk' }

# ---------------------------------------------------------------------------
# 1. Tests: everything CI runs
# ---------------------------------------------------------------------------
if (-not $SkipTests) {
    Write-Host '==> Running scripts\Test-Change.ps1 -Suite All' -ForegroundColor Cyan
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repoRoot 'scripts\Test-Change.ps1') -Suite All
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed; aborting the release.' }
}

# ---------------------------------------------------------------------------
# 2. A fresh publish of both programs into one folder
# ---------------------------------------------------------------------------
$staging = Join-Path ([IO.Path]::GetTempPath()) "alwaysblue-release-$version"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Path $staging | Out-Null
foreach ($project in @('src\AlwaysBlue.GUI\AlwaysBlue.GUI.csproj', 'src\AlwaysBlue.Host\AlwaysBlue.Host.csproj')) {
    Write-Host "==> Publishing $project" -ForegroundColor Cyan
    dotnet publish (Join-Path $repoRoot $project) -c Release -r win-x64 --self-contained true -o $staging --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $project" }
}
foreach ($exe in @('AlwaysBlue.exe', 'AlwaysBlueService.exe')) {
    if (-not (Test-Path (Join-Path $staging $exe))) { throw "The publish produced no $exe" }
}

# ---------------------------------------------------------------------------
# 3. What runs need beside the programs
# ---------------------------------------------------------------------------
function Copy-Tree ([string] $From, [string] $To) {
    New-Item -ItemType Directory -Path $To -Force | Out-Null
    Copy-Item -Path (Join-Path $From '*') -Destination $To -Recurse -Force
}

Write-Host '==> Copying the modules, templates and scripts' -ForegroundColor Cyan
foreach ($module in (Get-ChildItem (Join-Path $repoRoot 'modules') -Directory | Where-Object { $_.Name -like 'AlwaysBlue.*' })) {
    Copy-Tree $module.FullName (Join-Path $staging "modules\$($module.Name)")
}
Copy-Tree (Join-Path $repoRoot 'templates\bundles') (Join-Path $staging 'templates\bundles')
Copy-Tree (Join-Path $repoRoot 'schemas') (Join-Path $staging 'schemas')
Copy-Tree (Join-Path $repoRoot 'docs\runbooks') (Join-Path $staging 'docs\runbooks')
Copy-Item (Join-Path $repoRoot 'alwaysblue.example.json') $staging
Copy-Item (Join-Path $repoRoot 'README.md') $staging
Copy-Item (Join-Path $repoRoot 'CHANGELOG.md') $staging
New-Item -ItemType Directory -Path (Join-Path $staging 'scripts') | Out-Null
foreach ($script in (Get-ChildItem (Join-Path $repoRoot 'scripts') -File | Where-Object { $_.Name -like 'Install-AlwaysBlueService.ps1' -or $_.Name -like 'AlwaysBlueServiceSetup*' })) {
    Copy-Item $script.FullName (Join-Path $staging 'scripts')
}
# The catalog seed: the template a new policy starts from and the icon list (the organisation's own policies are copied
# to the workstation by Install-AlwaysBlueService.ps1 -CatalogSource, never shipped).
New-Item -ItemType Directory -Path (Join-Path $staging 'catalog-seed') | Out-Null
foreach ($seed in @('_template.json', '_icons.json')) {
    $path = Join-Path $repoRoot "catalog\$seed"
    if (Test-Path $path) { Copy-Item $path (Join-Path $staging 'catalog-seed') }
}

# The Evergreen module, pinned per release: the Gallery's latest, else the reference clone. Saved as modules\Evergreen\
# (the module folder itself, no version folder), where AlwaysBlueConfig.Resolve looks for Evergreen.psd1.
$evergreenTarget = Join-Path $staging 'modules\Evergreen'
$saved = Join-Path ([IO.Path]::GetTempPath()) "alwaysblue-evergreen-$version"
if (Test-Path $saved) { Remove-Item $saved -Recurse -Force }
New-Item -ItemType Directory -Path $saved | Out-Null
$evergreenSource = $null
try {
    Save-Module -Name Evergreen -Repository PSGallery -Path $saved -Force -ErrorAction Stop
    $evergreenSource = Get-ChildItem (Join-Path $saved 'Evergreen') -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
catch {
    Write-Warning "The PowerShell Gallery could not be reached ($($_.Exception.Message)); using reference\evergreen-module."
}
if (-not $evergreenSource) {
    $evergreenSource = Join-Path $repoRoot 'reference\evergreen-module\Evergreen'
    if (-not (Test-Path (Join-Path $evergreenSource 'Evergreen.psd1'))) { throw 'No Evergreen module: run scripts\Get-ReferenceRepos.ps1, or reach the PowerShell Gallery.' }
}
Copy-Tree $evergreenSource $evergreenTarget
$evergreenVersion = (Import-PowerShellDataFile (Join-Path $evergreenTarget 'Evergreen.psd1')).ModuleVersion
Remove-Item $saved -Recurse -Force
Write-Host "==> Evergreen $evergreenVersion bundled" -ForegroundColor Cyan

# Nothing the organisation owns ships: no alwaysblue.json, no local policies.
foreach ($private in @('alwaysblue.json')) {
    $path = Join-Path $staging $private
    if (Test-Path $path) { Remove-Item $path -Force; Write-Host "==> Stripped $private from staging" -ForegroundColor Yellow }
}

# ---------------------------------------------------------------------------
# 4. Release notes = the top CHANGELOG section
# ---------------------------------------------------------------------------
$notesPath = Join-Path ([IO.Path]::GetTempPath()) "alwaysblue-release-notes-$version.md"
# .NET with explicit UTF-8: Windows PowerShell's Get-Content reads a BOM-less file as ANSI.
$changelog = [System.IO.File]::ReadAllLines((Join-Path $repoRoot 'CHANGELOG.md'), [System.Text.Encoding]::UTF8)
$sectionLines = New-Object System.Collections.Generic.List[string]
$inSection = $false
foreach ($line in $changelog) {
    if ($line -match '^##\s*\[') {
        if ($inSection) { break }
        if ($line -notmatch [regex]::Escape("[$version]")) { throw "The top CHANGELOG section is not [$version]: add the entry before releasing." }
        $inSection = $true
    }
    if ($inSection -and $line.Trim() -ne '---') { $sectionLines.Add($line) }
}
if (-not $inSection) { throw 'No CHANGELOG section found.' }
[System.IO.File]::WriteAllText($notesPath, ($sectionLines -join "`n"), (New-Object System.Text.UTF8Encoding $false))

# ---------------------------------------------------------------------------
# 5. vpk pack
# ---------------------------------------------------------------------------
New-Item -ItemType Directory -Force $ReleasesDir | Out-Null
Write-Host "==> vpk pack -> $ReleasesDir" -ForegroundColor Cyan
$vpkArgs = @(
    'pack'
    '--packId', 'AlwaysBlueApp'
    '--packVersion', $version
    '--packDir', $staging
    '--mainExe', 'AlwaysBlue.exe'
    '--packTitle', 'AlwaysBlue'
    '--packAuthors', 'AlwaysBlue Project'
    '--icon', (Join-Path $repoRoot 'src\AlwaysBlue.GUI\Assets\alwaysblue.ico')
    '--releaseNotes', $notesPath
    '--outputDir', $ReleasesDir
)
vpk @vpkArgs
if ($LASTEXITCODE -ne 0) { throw 'vpk pack failed.' }

Remove-Item $staging -Recurse -Force
Remove-Item $notesPath -Force
Write-Host "==> Done. AlwaysBlue $version (Evergreen $evergreenVersion) in $ReleasesDir" -ForegroundColor Green
Get-ChildItem $ReleasesDir | Sort-Object LastWriteTime -Descending | Select-Object -First 6 Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
