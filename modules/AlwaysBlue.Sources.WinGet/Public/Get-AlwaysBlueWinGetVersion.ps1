function Get-AlwaysBlueWinGetVersion {
    <#
        .SYNOPSIS
            The newest versions of a winget package and their installers, read from the winget-pkgs manifests on
            GitHub. Needs no winget on the machine.

        .DESCRIPTION
            Lists the package's version folders through the GitHub contents API (one call, with GITHUB_TOKEN when
            set; with a token, an unchanged folder answers 304 from the cached ETag and costs no rate limit), then reads
            <Id>.installer.yaml for the newest versions and the default-locale manifest of the newest one from
            raw.githubusercontent.com. Older single-file manifests are read too.

            Returns one object per installer, shaped like Evergreen's output: Version, Architecture, Type (file type),
            InstallerType (winget's), Scope, Language, Date (ReleaseDate), Sha256, URI, plus PackageIdentifier,
            PackageName, Publisher, ProductCode, UpgradeCode, SilentArgs, MinimumOSVersion and ManifestUrl. Pipe it to
            Select-AlwaysBlueCandidate to pick one.

            Manifests are cached under -CachePath by version folder and the folder's git tree hash, so a manifest
            edited in winget-pkgs (a corrected hash) is read again.

        .PARAMETER PackageIdentifier
            The winget Package ID, such as 7zip.7zip or Notepad++.Notepad++. It is case-sensitive.

        .PARAMETER VersionCount
            How many of the newest versions to return (default 3), so an ignored or too-young newest version can fall
            back to the one before it.

        .PARAMETER ManifestPath
            Read from a local folder of version folders (<ManifestPath>\<version>\<Id>.installer.yaml) instead of
            GitHub: for tests and machines without internet access.

        .EXAMPLE
            Get-AlwaysBlueWinGetVersion -PackageIdentifier 7zip.7zip | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" }
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [ValidatePattern('^[^\s\\/:*?"<>|.][^\s\\/:*?"<>|]*$')]
        [Alias("Id", "Name")]
        [System.String] $PackageIdentifier,

        [Parameter(Mandatory = $false)]
        [ValidateRange(1, 20)]
        [System.Int32] $VersionCount = 3,

        [Parameter(Mandatory = $false)]
        [System.String] $ManifestPath,

        [Parameter(Mandatory = $false)]
        [ValidatePattern('^[\w.-]+/[\w.-]+$')]
        [System.String] $Repository = "microsoft/winget-pkgs",

        [Parameter(Mandatory = $false)]
        [ValidatePattern('^[\w./-]+$')]
        [System.String] $Branch = "master",

        [Parameter(Mandatory = $false)]
        [System.String] $CachePath
    )

    $ctx = New-AlwaysBlueWinGetContext -PackageIdentifier $PackageIdentifier -ManifestPath $ManifestPath -Repository $Repository -Branch $Branch -CachePath $CachePath
    $sorted = @(Get-AlwaysBlueWinGetVersionFolder -Context $ctx)

    $found = [System.Collections.Generic.List[System.Object]]::new()
    $probes = 0
    foreach ($folder in $sorted) {
        if ($found.Count -ge $VersionCount -or $probes -ge ($VersionCount + 5)) { break }
        $probes++
        $installerText = Read-AlwaysBlueWinGetManifestFile -Context $ctx -Folder $folder -File "$PackageIdentifier.installer.yaml"
        $installer = $null
        if ($null -ne $installerText) { $installer = ConvertFrom-AlwaysBlueWinGetYaml -Yaml $installerText }
        else {
            $singleText = Read-AlwaysBlueWinGetManifestFile -Context $ctx -Folder $folder -File "$PackageIdentifier.yaml"
            if ($null -ne $singleText) {
                $single = ConvertFrom-AlwaysBlueWinGetYaml -Yaml $singleText
                if ([System.String]$single["ManifestType"] -eq "singleton") { $installer = $single }
            }
        }
        if ($null -eq $installer) { Write-Verbose -Message "$PackageIdentifier $($folder.Name): no installer manifest; not a version folder"; continue }
        if (-not $installer["PackageVersion"]) { $installer["PackageVersion"] = $folder.Name }
        $found.Add([PSCustomObject]@{ Folder = $folder; Installer = $installer })
    }
    if ($found.Count -eq 0) {
        throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "None of the newest folders of $PackageIdentifier in $Repository holds an installer manifest" -Category "ObjectNotFound")
    }

    # Publisher and name come from the newest version's default-locale manifest.
    $locale = Read-AlwaysBlueWinGetLocale -Context $ctx -Folder $found[0].Folder

    foreach ($v in $found) {
        $manifestUrl = if ($ctx.Offline) { [System.IO.Path]::Combine($ManifestPath, $v.Folder.Name) }
        else { "https://github.com/$Repository/tree/$Branch/$($ctx.RepoPath)/$($v.Folder.Name)" }
        ConvertTo-AlwaysBlueWinGetInstaller -Installer $v.Installer -Locale $locale -ManifestUrl $manifestUrl
    }
}