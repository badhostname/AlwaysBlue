function Get-AlwaysBlueStoreApp {
    <#
        .SYNOPSIS
            A Microsoft Store app as Intune publishes it: its name, publisher, description, icon, install scope and
            version, read from the Store's catalog (StoreEdge, the service winget's msstore source uses).

        .DESCRIPTION
            Reads two StoreEdge answers for the product ID: packageManifests/<id> (version, publisher, name,
            descriptions, privacy and publisher URLs, installers with their scope) and products/<id> (the store
            listing: images and the date it was last updated). Nothing is downloaded: Intune installs a Store app
            from the Store itself (the Microsoft Store app (new) type, winGetApp in Graph) and keeps it up to date.

            Returns one object shaped like Evergreen's output so the pipeline treats it like any source:
            Version, Architecture (neutral), Type (msstore), InstallerType, Scope (machine when any installer
            installs machine-wide, else user), Date (last update of the listing), URI (the Store page), plus
            PackageIdentifier (the product ID Intune takes), PackageName, Publisher, Description, IconUrl,
            InformationUrl, PrivacyUrl, PackageFamilyName, VersionSource and ManifestUrl.

            Store-only (UWP/MSIX) apps report their version as "Unknown". Version is then the day the listing was
            last updated (2026.10.5, VersionSource UpdateDate), so a changed listing shows as a new version while
            the app itself stays Intune's to update. Win32 apps in the Store report a real version (VersionSource Store).

        .PARAMETER ProductId
            The Store product ID, as in the Store page's address: 9WZDNCRFJ3PZ (Company Portal) or
            XP89DCGQ3K6VLD (PowerToys, a Win32 app in the Store).

        .PARAMETER ManifestPath
            Read <ManifestPath>\<id>.manifest.json and <id>.product.json (the saved answers) instead of the network:
            for tests and machines without internet.

        .EXAMPLE
            Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ | Select-Object Version, PackageName, Publisher, Scope
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [ValidatePattern('^[A-Za-z0-9]{12,14}$')]
        [Alias("Id", "Name")]
        [System.String] $ProductId,

        [Parameter(Mandatory = $false)]
        [System.String] $ManifestPath,

        [Parameter(Mandatory = $false)]
        [ValidatePattern('^[A-Z]{2}$')]
        [System.String] $Market = "US",

        [Parameter(Mandatory = $false)]
        [ValidatePattern('^[a-z]{2}(-[a-z]{2,4})?$')]
        [System.String] $Locale = "en-us"
    )

    $id = $ProductId.ToUpperInvariant()
    $manifestText = $null
    $productText = $null
    if ($ManifestPath) {
        $utf8 = [System.Text.UTF8Encoding]::new($false)
        $m = Join-Path -Path $ManifestPath -ChildPath "$id.manifest.json"
        $p = Join-Path -Path $ManifestPath -ChildPath "$id.product.json"
        if (-not (Test-Path -LiteralPath $m -PathType Leaf)) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "There is no Store app $id in $ManifestPath" -Category "ObjectNotFound")
        }
        $manifestText = [System.IO.File]::ReadAllText($m, $utf8)
        if (Test-Path -LiteralPath $p -PathType Leaf) { $productText = [System.IO.File]::ReadAllText($p, $utf8) }
    }
    else {
        $base = "https://storeedgefd.dsx.mp.microsoft.com/v9.0"
        $r = Invoke-AlwaysBlueStoreRequest -Uri "$base/packageManifests/$id"
        if ($r.Status -eq 404) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "There is no Store app $id (check the product ID in the Store page's address)" -Category "ObjectNotFound")
        }
        $manifestText = $r.Content
        # The listing only adds the icon and the update date: without it the app is still published.
        try {
            $pr = Invoke-AlwaysBlueStoreRequest -Uri "$base/products/$($id)?market=$Market&locale=$Locale&deviceFamily=Windows.Desktop"
            if ($pr.Status -ne 404) { $productText = $pr.Content }
        }
        catch { Write-Warning -Message "The Store listing of $id could not be read, so there is no icon: $($_.Exception.Message)" }
    }

    try { $manifest = $manifestText | ConvertFrom-Json -ErrorAction "Stop" }
    catch { throw (New-AlwaysBlueErrorRecord -Code "AB2003" -Message "The Store's answer for $id is not JSON: $($_.Exception.Message)" -Category "InvalidResult") }
    $payload = if ($null -ne $manifest.PSObject.Properties["Data"]) { $manifest.PSObject.Properties["Data"].Value } else { $null }
    $versions = @(if ($null -ne $payload) { $payload.Versions })
    if ($versions.Count -eq 0 -or $null -eq $versions[0]) {
        throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "The Store lists no version of $id" -Category "ObjectNotFound")
    }
    $v = $versions[0]
    $listing = $v.DefaultLocale
    $installers = @($v.Installers | Where-Object { $null -ne $_ })
    $product = $null
    if ($productText) {
        try { $product = ($productText | ConvertFrom-Json -ErrorAction "Stop").Payload } catch { $product = $null }
    }

    $updated = $null
    if ($product -and $product.LastUpdateDateUtc) {
        $parsed = [System.DateTime]::MinValue
        if ([System.DateTime]::TryParse([System.String]$product.LastUpdateDateUtc, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AdjustToUniversal, [ref]$parsed)) { $updated = $parsed }
    }
    $storeVersion = [System.String]$v.PackageVersion
    if ($storeVersion -match '^\d+(\.\d+){1,3}$') { $version = $storeVersion; $versionSource = "Store" }
    elseif ($null -ne $updated) { $version = "{0}.{1}.{2}" -f $updated.Year, $updated.Month, $updated.Day; $versionSource = "UpdateDate" }
    else {
        throw (New-AlwaysBlueErrorRecord -Code "AB2004" -Message "The Store gives $id no version ('$storeVersion') and no update date" -Category "InvalidResult")
    }

    $types = @($installers | ForEach-Object { ([System.String]$_.InstallerType).ToLowerInvariant() } | Where-Object { $_ } | Select-Object -Unique)
    $scopes = @($installers | ForEach-Object { ([System.String]$_.Scope).ToLowerInvariant() } | Where-Object { $_ } | Select-Object -Unique)

    [PSCustomObject]@{
        PSTypeName        = "AlwaysBlue.StoreApp"
        Version           = $version
        Architecture      = "neutral"
        Type              = "msstore"
        InstallerType     = if ($types.Count -gt 0) { $types[0] } else { "msstore" }
        Scope             = if ($scopes -contains "machine") { "machine" } elseif ($scopes.Count -gt 0) { $scopes[0] } else { $null }
        Date              = if ($null -ne $updated) { $updated.ToString("yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture) } else { $null }
        Sha256            = $null
        URI               = "https://apps.microsoft.com/detail/$id"
        PackageIdentifier = $id
        PackageName       = if ($listing.PackageName) { [System.String]$listing.PackageName } elseif ($product) { [System.String]$product.Title } else { $id }
        Publisher         = if ($listing.Publisher) { [System.String]$listing.Publisher } elseif ($product) { [System.String]$product.PublisherName } else { $null }
        Description       = if ($listing.ShortDescription) { ([System.String]$listing.ShortDescription).Trim() } else { [System.String]$listing.Description }
        IconUrl           = if ($product) { Select-AlwaysBlueStoreIcon -Images $product.Images } else { $null }
        InformationUrl    = [System.String]$listing.PublisherUrl
        PrivacyUrl        = [System.String]$listing.PrivacyUrl
        PackageFamilyName = (@($installers | ForEach-Object { [System.String]$_.PackageFamilyName } | Where-Object { $_ }) + @($null))[0]
        StoreVersion      = $storeVersion
        VersionSource     = $versionSource
        ManifestUrl       = "https://apps.microsoft.com/detail/$id"
        Source            = "Store"
    }
}
