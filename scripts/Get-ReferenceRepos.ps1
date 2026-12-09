<#
    .SYNOPSIS
        Clones (or refreshes) the upstream repositories AlwaysBlue builds on into reference/.
        The folder is gitignored; this script is the record of what to fetch.
#>
[CmdletBinding()]
param(
    [string] $Path = (Join-Path -Path $PSScriptRoot -ChildPath '..\reference')
)
$repos = @(
    'https://github.com/aaronparker/packagefactory',
    'https://github.com/EUCPilots/evergreen-module',
    'https://github.com/EUCPilots/evergreen-apps'
)
New-Item -ItemType Directory -Path $Path -Force | Out-Null
foreach ($repo in $repos) {
    $name = ($repo -split '/')[-1]
    $target = Join-Path -Path $Path -ChildPath $name
    if (Test-Path -Path (Join-Path -Path $target -ChildPath '.git')) {
        Write-Host "Updating $name"
        git -C $target pull --ff-only
    }
    else {
        Write-Host "Cloning $name"
        git clone --depth 1 $repo $target
    }
}
