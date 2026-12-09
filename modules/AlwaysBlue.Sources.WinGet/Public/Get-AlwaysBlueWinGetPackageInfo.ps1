function Get-AlwaysBlueWinGetPackageInfo {
    <#
        .SYNOPSIS
            What a winget package is: its name, publisher, description, homepage, licence, release notes and icon,
            from the default-locale manifest in winget-pkgs. Needs no winget on the machine.

        .DESCRIPTION
            With -Version, reads <Id>.yaml (for DefaultLocale) and <Id>.locale.<DefaultLocale>.yaml of that version
            from raw.githubusercontent.com: no GitHub API call, so no rate limit. Without -Version, one API call
            lists the version folders first and the newest is read. Files are cached like Get-AlwaysBlueWinGetVersion's.

            The icon is the manifest's own (Icons), preferring the default theme, PNG, and the largest size; many
            packages have none, and AlwaysBlue then looks in its icon list (catalog\_icons.json).

        .PARAMETER PackageIdentifier
            The winget Package ID, such as 7zip.7zip. It is case-sensitive.

        .PARAMETER Version
            The version folder to read, such as the latest version the winget index names. Leave it out to read the
            newest folder (one GitHub API call).

        .PARAMETER ManifestPath
            Read from a local folder of version folders instead of GitHub (tests, machines without internet access).

        .EXAMPLE
            Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier Google.Chrome -Version 156.0.8078.48
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [ValidatePattern('^[^\s\\/:*?"<>|.][^\s\\/:*?"<>|]*$')]
        [Alias("Id", "Name")]
        [System.String] $PackageIdentifier,

        [Parameter(Mandatory = $false)]
        [ValidatePattern('^[^\\/:*?"<>|]+$')]
        [System.String] $Version,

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
    if ([System.String]::IsNullOrWhiteSpace($Version)) {
        $folder = @(Get-AlwaysBlueWinGetVersionFolder -Context $ctx)[0]
    }
    else {
        # Named, not listed: the tree hash is unknown, so the cache is used as it is.
        $folder = [PSCustomObject]@{ Name = $Version; Sha = $null }
    }

    $locale = Read-AlwaysBlueWinGetLocale -Context $ctx -Folder $folder
    if ($null -eq $locale) {
        throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "$PackageIdentifier $($folder.Name) has no default-locale manifest in $Repository (check the Package ID, which is case-sensitive, and the version)" -Category "ObjectNotFound")
    }

    $text = {
        param([System.String] $Key)
        $v = $locale[$Key]
        if ($null -eq $v) { return $null }
        $s = ([System.String]$v).Trim()
        if ($s.Length -eq 0) { return $null }
        $s
    }

    # The manifest's own icon: default theme first, then PNG, then the largest square size.
    $icon = $null
    $icons = @($locale["Icons"] | Where-Object { $_ -is [System.Collections.IDictionary] -and $_["IconUrl"] })
    if ($icons.Count -gt 0) {
        $icon = $icons | Sort-Object -Property @(
            @{ Expression = { $t = [System.String]$_["IconTheme"]; if (-not $t -or $t -eq "default") { 0 } elseif ($t -eq "light") { 1 } else { 2 } } },
            @{ Expression = { switch ([System.String]$_["IconFileType"]) { "png" { 0 } "jpeg" { 1 } "ico" { 2 } default { 3 } } } },
            @{ Expression = { $size = [System.Text.RegularExpressions.Regex]::Match([System.String]$_["IconResolution"], '^(\d+)x\d+$'); if ($size.Success) { - [System.Int32]$size.Groups[1].Value } else { 0 } } }
        ) | Select-Object -First 1
    }

    $tags = @($locale["Tags"] | Where-Object { $_ } | ForEach-Object { [System.String]$_ })
    $manifestUrl = if ($ctx.Offline) { [System.IO.Path]::Combine($ManifestPath, $folder.Name) }
    else { "https://github.com/$Repository/tree/$Branch/$($ctx.RepoPath)/$($folder.Name)" }

    $description = & $text "Description"
    $short = & $text "ShortDescription"
    [PSCustomObject]@{
        PSTypeName        = "AlwaysBlue.WinGetPackageInfo"
        PackageIdentifier = $PackageIdentifier
        Version           = if ($locale["PackageVersion"]) { [System.String]$locale["PackageVersion"] } else { $folder.Name }
        Locale            = & $text "PackageLocale"
        PackageName       = & $text "PackageName"
        Publisher         = & $text "Publisher"
        PublisherUrl      = & $text "PublisherUrl"
        Author            = & $text "Author"
        ShortDescription  = $short
        Description       = if ($description) { $description } else { $short }
        Homepage          = & $text "PackageUrl"
        License           = & $text "License"
        LicenseUrl        = & $text "LicenseUrl"
        Copyright         = & $text "Copyright"
        ReleaseNotesUrl   = & $text "ReleaseNotesUrl"
        Moniker           = & $text "Moniker"
        Tags              = $tags
        IconUrl           = if ($icon) { [System.String]$icon["IconUrl"] } else { $null }
        IconSha256        = if ($icon -and $icon["IconSha256"]) { ([System.String]$icon["IconSha256"]).ToLowerInvariant() } else { $null }
        IconFileType      = if ($icon) { [System.String]$icon["IconFileType"] } else { $null }
        ManifestUrl       = $manifestUrl
        Source            = "WinGet"
    }
}
