function New-AlwaysBlueWinGetContext {
    <#
        .SYNOPSIS
            Where one package's manifests come from: a local folder (offline) or winget-pkgs on GitHub, and where
            they are cached.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [System.String] $PackageIdentifier,
        [Parameter(Mandatory = $false)] [System.String] $ManifestPath,
        [Parameter(Mandatory = $true)] [System.String] $Repository,
        [Parameter(Mandatory = $true)] [System.String] $Branch,
        [Parameter(Mandatory = $false)] [System.String] $CachePath
    )
    $repoPath = Get-AlwaysBlueWinGetManifestPath -PackageIdentifier $PackageIdentifier
    $offline = -not [System.String]::IsNullOrWhiteSpace($ManifestPath)
    if (-not $offline -and [System.String]::IsNullOrWhiteSpace($CachePath)) {
        $CachePath = if ($env:ALWAYSBLUE_WINGET_CACHE) { $env:ALWAYSBLUE_WINGET_CACHE }
        else { [System.IO.Path]::Combine([System.Environment]::GetFolderPath("LocalApplicationData"), "AlwaysBlue", "Cache", "WinGet") }
    }
    [PSCustomObject]@{
        PackageIdentifier = $PackageIdentifier
        RepoPath          = $repoPath
        EscapedPath       = (($repoPath -split "/") | ForEach-Object { [System.Uri]::EscapeDataString($_) }) -join "/"
        Offline           = $offline
        ManifestPath      = $ManifestPath
        PackageCache      = if ($offline) { $null } else { [System.IO.Path]::Combine($CachePath, ($PackageIdentifier -replace '[^\w.+-]', '_')) }
        Repository        = $Repository
        Branch            = $Branch
    }
}

function Get-AlwaysBlueWinGetVersionFolder {
    <#
        .SYNOPSIS
            The package's version folders, newest first, as { Name; Sha } (Sha is the git tree hash, empty offline).
            Online this is one GitHub contents API call, answered from the cached list when the ETag still matches.
            Callers wrap the result in @().
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ([Parameter(Mandatory = $true)] [System.Object] $Context)

    $utf8 = [System.Text.UTF8Encoding]::new($false)
    $folders = @()
    if ($Context.Offline) {
        if (-not (Test-Path -LiteralPath $Context.ManifestPath -PathType Container)) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "ManifestPath '$($Context.ManifestPath)' is not a folder" -Category "ObjectNotFound")
        }
        $folders = @(Get-ChildItem -LiteralPath $Context.ManifestPath -Directory | ForEach-Object { [PSCustomObject]@{ Name = $_.Name; Sha = "" } })
    }
    else {
        [void][System.IO.Directory]::CreateDirectory($Context.PackageCache)
        $listFile = [System.IO.Path]::Combine($Context.PackageCache, "versions.json")
        $etagFile = [System.IO.Path]::Combine($Context.PackageCache, "versions.etag")
        $etag = if ((Test-Path -LiteralPath $listFile) -and (Test-Path -LiteralPath $etagFile)) { [System.IO.File]::ReadAllText($etagFile).Trim() } else { $null }
        $api = "https://api.github.com/repos/$($Context.Repository)/contents/$($Context.EscapedPath)?ref=$([System.Uri]::EscapeDataString($Context.Branch))"
        $r = Invoke-AlwaysBlueWinGetRequest -Uri $api -ETag $etag -GitHubApi
        if ($r.Status -eq 404) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "$($Context.Repository) has no package '$($Context.PackageIdentifier)' (Package IDs are case-sensitive; check it with winget search or in the winget-pkgs manifests folder)" -Category "ObjectNotFound")
        }
        if ($r.Status -eq 304) { $json = [System.IO.File]::ReadAllText($listFile, $utf8) }
        else {
            $json = $r.Content
            [System.IO.File]::WriteAllText($listFile, $json, $utf8)
            if ($r.ETag) { [System.IO.File]::WriteAllText($etagFile, $r.ETag, $utf8) }
        }
        $entries = $json | ConvertFrom-Json
        $folders = @($entries | Where-Object { $_.type -eq "dir" } | ForEach-Object { [PSCustomObject]@{ Name = [System.String]$_.name; Sha = [System.String]$_.sha } })
    }

    # Newest first. A folder without a digit is a sub-package (Google/Chrome/Beta), not a version.
    $sorted = @($folders | Where-Object { $_.Name -match '\d' } | Sort-Object -Property @{ Expression = { Get-AlwaysBlueWinGetSortKey $_.Name } } -Descending)
    if ($sorted.Count -eq 0) {
        throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "$($Context.PackageIdentifier) has no version folders in $($Context.Repository)" -Category "ObjectNotFound")
    }
    $sorted
}

function Read-AlwaysBlueWinGetManifestFile {
    <#
        .SYNOPSIS
            One manifest file of one version folder, or $null when the folder has no such file.

        .DESCRIPTION
            Online, files come from raw.githubusercontent.com (no API rate limit) and are cached under the package's
            cache folder by version. A folder's cache is dropped when its git tree hash (Folder.Sha) differs from the
            one it was cached under. A null Sha means the hash is not known (the version was named, not listed): the
            cache is used as it is, and the next listing checks it.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [System.Object] $Context,
        [Parameter(Mandatory = $true)] [System.Object] $Folder,
        [Parameter(Mandatory = $true)] [System.String] $File
    )
    $utf8 = [System.Text.UTF8Encoding]::new($false)
    if ($Context.Offline) {
        $p = [System.IO.Path]::Combine($Context.ManifestPath, $Folder.Name, $File)
        if (Test-Path -LiteralPath $p -PathType Leaf) { return [System.IO.File]::ReadAllText($p, $utf8) }
        return $null
    }
    $dir = [System.IO.Path]::Combine($Context.PackageCache, ($Folder.Name -replace '[^\w.+-]', '_'))
    $treeFile = [System.IO.Path]::Combine($dir, ".tree")
    $knownSha = $null -ne $Folder.Sha
    if ($knownSha -and (Test-Path -LiteralPath $dir) -and -not ((Test-Path -LiteralPath $treeFile) -and [System.IO.File]::ReadAllText($treeFile).Trim() -eq $Folder.Sha)) {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
    if (-not (Test-Path -LiteralPath $dir)) {
        [void][System.IO.Directory]::CreateDirectory($dir)
        if ($knownSha) { [System.IO.File]::WriteAllText($treeFile, $Folder.Sha, $utf8) }
    }
    $cached = [System.IO.Path]::Combine($dir, $File)
    if (Test-Path -LiteralPath $cached -PathType Leaf) { return [System.IO.File]::ReadAllText($cached, $utf8) }
    if (Test-Path -LiteralPath "$cached.missing" -PathType Leaf) { return $null }
    $raw = "https://raw.githubusercontent.com/$($Context.Repository)/$($Context.Branch)/$($Context.EscapedPath)/$([System.Uri]::EscapeDataString($Folder.Name))/$([System.Uri]::EscapeDataString($File))"
    $resp = Invoke-AlwaysBlueWinGetRequest -Uri $raw
    if ($resp.Status -eq 404) { [System.IO.File]::WriteAllText("$cached.missing", "", $utf8); return $null }
    [System.IO.File]::WriteAllText($cached, $resp.Content, $utf8)
    return $resp.Content
}

function Read-AlwaysBlueWinGetLocale {
    <#
        .SYNOPSIS
            The default-locale manifest of one version folder as a dictionary, or $null. Reads <Id>.yaml for
            DefaultLocale (en-US when it does not say), then <Id>.locale.<DefaultLocale>.yaml. A single-file manifest
            is its own locale.
    #>
    [OutputType([System.Collections.IDictionary])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [System.Object] $Context,
        [Parameter(Mandatory = $true)] [System.Object] $Folder
    )
    $id = $Context.PackageIdentifier
    $versionText = Read-AlwaysBlueWinGetManifestFile -Context $Context -Folder $Folder -File "$id.yaml"
    $defaultLocale = "en-US"
    if ($null -ne $versionText) {
        $vm = ConvertFrom-AlwaysBlueWinGetYaml -Yaml $versionText
        if ([System.String]$vm["ManifestType"] -eq "singleton") { return $vm }
        if ($vm["DefaultLocale"]) { $defaultLocale = [System.String]$vm["DefaultLocale"] }
    }
    $localeText = Read-AlwaysBlueWinGetManifestFile -Context $Context -Folder $Folder -File "$id.locale.$defaultLocale.yaml"
    if ($null -eq $localeText) { return $null }
    ConvertFrom-AlwaysBlueWinGetYaml -Yaml $localeText
}
