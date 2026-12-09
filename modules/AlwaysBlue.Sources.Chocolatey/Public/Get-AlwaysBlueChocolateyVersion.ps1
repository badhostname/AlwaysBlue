function Get-AlwaysBlueChocolateyVersion {
    <#
        .SYNOPSIS
            The newest versions of a Chocolatey package and the installers they install, read from the community
            feed. Needs no Chocolatey on the machine and runs none of the package's scripts.

        .DESCRIPTION
            Asks the feed (OData v2) for the package's latest versions, keeps the approved releases, and for the newest
            -VersionCount of them downloads the nupkg (checked against the feed's SHA-512) and reads, without running it:
            - tools\chocolateyInstall.ps1, for the vendor URLs and checksums it downloads (InstallerSource Script);
            - for a package that embeds its installer, legal\VERIFICATION.txt, which names the vendor's URL and
              checksum (InstallerSource Verification);
            - failing both, when the nupkg holds an installer, the nupkg itself is the download (InstallerSource
              Package, Type nupkg), with EmbeddedFile naming the installer inside it.
            A package whose script works out its download when it runs (Firefox picks it by language) fails with
            AB2001 and says so: use the winget or Evergreen source for it.
            Script and Verification are heuristics (Heuristic = $true): packages are written by hand. Their URLs are
            the vendor's, so Integrity should check the signature, and a checksum that no longer matches means the
            vendor changed the file under an unchanged URL.

            Returns one object per installer, shaped like Evergreen's output: Version, Architecture, Type,
            InstallerType, Date (published), Sha256 (when the checksum is a SHA-256), URI, plus PackageIdentifier,
            PackageName, Publisher, SilentArgs, SoftwareName, Checksum, ChecksumType, EmbeddedFile, FileName and
            ManifestUrl (the package's page). Pipe it to Select-AlwaysBlueCandidate to pick one.

            A metapackage (vlc, which only depends on vlc.install) has nothing to install: it fails with AB2001 and
            names the package to use instead.

        .PARAMETER PackageId
            The Chocolatey package ID, such as googlechrome or 7zip.install. Case does not matter.

        .PARAMETER VersionCount
            How many of the newest versions to return (default 3), so an ignored or too-young newest version can fall
            back to the one before it.

        .PARAMETER FeedPath
            Read from a local folder instead of the feed: <FeedPath>\feed.xml (the feed's answer) and, per version, a
            <version>\ folder with the package's files or <id>.<version>.nupkg. For tests and machines without internet.

        .PARAMETER Source
            The feed's address (default https://community.chocolatey.org/api/v2), for an internal repository that
            mirrors the community feed.

        .PARAMETER IncludePrerelease
            Return pre-release versions too.

        .EXAMPLE
            Get-AlwaysBlueChocolateyVersion -PackageId googlechrome | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" }
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')]
        [Alias("Id", "Name")]
        [System.String] $PackageId,

        [Parameter(Mandatory = $false)]
        [ValidateRange(1, 20)]
        [System.Int32] $VersionCount = 3,

        [Parameter(Mandatory = $false)]
        [System.String] $FeedPath,

        [Parameter(Mandatory = $false)]
        [ValidatePattern('^https?://')]
        [System.String] $Source = "https://community.chocolatey.org/api/v2",

        [Parameter(Mandatory = $false)]
        [System.String] $CachePath,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $IncludePrerelease
    )

    if (-not $CachePath) {
        $CachePath = if ($env:ALWAYSBLUE_CHOCOLATEY_CACHE) { $env:ALWAYSBLUE_CHOCOLATEY_CACHE }
        else { Join-Path -Path ([System.IO.Path]::GetTempPath()) -ChildPath "AlwaysBlue\Chocolatey" }
    }

    if ($FeedPath) {
        $feedFile = Join-Path -Path $FeedPath -ChildPath "feed.xml"
        if (-not (Test-Path -LiteralPath $feedFile -PathType Leaf)) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "No feed.xml in $FeedPath" -Category "ObjectNotFound")
        }
        $xml = [System.IO.File]::ReadAllText($feedFile, [System.Text.UTF8Encoding]::new($false))
    }
    else {
        # Newest first by publication; a few more than asked, so pre-releases and unapproved versions can be skipped.
        $top = [System.Math]::Min(40, $VersionCount + 10)
        $uri = "$($Source.TrimEnd('/'))/FindPackagesById()?id='$([System.Uri]::EscapeDataString($PackageId))'&`$orderby=Published%20desc&`$top=$top"
        $response = Invoke-AlwaysBlueChocolateyRequest -Uri $uri
        if ($response.Status -eq 404) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "The feed at $Source does not answer package queries (404)" -Category "ObjectNotFound")
        }
        $xml = $response.Content
    }

    $all = @(ConvertFrom-AlwaysBlueChocolateyFeed -Xml $xml | Where-Object { $_.Version })
    if ($all.Count -eq 0) {
        throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "There is no Chocolatey package $PackageId" -Category "ObjectNotFound")
    }
    $usable = @($all | Where-Object { ($IncludePrerelease -or -not $_.IsPrerelease) -and ($_.IsApproved -or $_.PackageStatus -eq "Approved") })
    if ($usable.Count -eq 0) {
        throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "$PackageId has no approved release among its $($all.Count) newest versions" -Category "ObjectNotFound")
    }
    $newest = @($usable | Sort-Object -Property @{ Expression = { Get-AlwaysBlueChocolateySortKey -Version $_.Version }; Descending = $true } | Select-Object -First $VersionCount)

    $first = $true
    foreach ($p in $newest) {
        $content = Get-AlwaysBlueChocolateyPackageContent -Package $p -FeedPath $FeedPath -CachePath $CachePath
        if ($first -and -not $content.InstallScript -and @($content.Dependencies).Count -gt 0) {
            $deps = @($content.Dependencies) -join ", "
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "$($p.Id) is a metapackage: it installs nothing itself and depends on $deps. Use that Package ID instead" -Category "ObjectNotFound")
        }
        $reason = ""
        $objects = @(ConvertTo-AlwaysBlueChocolateyInstaller -Package $p -Content $content -Reason ([ref]$reason))
        if ($first -and $objects.Count -eq 0) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "AlwaysBlue cannot tell what $($p.Id) $($p.Version) downloads: $reason. Use the winget or Evergreen source for this app" -Category "ObjectNotFound")
        }
        $first = $false
        $objects
    }
}
