function Get-AlwaysBlueChocolateyPackageContent {
    <#
        .SYNOPSIS
            What one package version holds: its file list, install script, VERIFICATION.txt and dependencies.

        .DESCRIPTION
            Online, the nupkg is downloaded, checked against the feed's SHA-512 (AB3002 when it differs) and read in
            memory; nothing runs. What was read is cached as JSON under <CachePath>\<id>\<version>.json with the
            package hash, so a version is downloaded once, and again only if Chocolatey re-publishes it.
            Offline (-FeedPath), <FeedPath>\<version>\ is a folder with the nupkg's files, or <FeedPath>\<id>.<version>.nupkg.
            Sha256 is the nupkg's own SHA-256 (null offline from a folder).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Management.Automation.PSObject] $Package,

        [Parameter(Mandatory = $false)]
        [System.String] $FeedPath,

        [Parameter(Mandatory = $false)]
        [System.String] $CachePath
    )

    $utf8 = [System.Text.UTF8Encoding]::new($false)
    $id = [System.String]$Package.Id
    $version = [System.String]$Package.Version

    if ($FeedPath) {
        $folder = Join-Path -Path $FeedPath -ChildPath $version
        if (Test-Path -LiteralPath $folder -PathType Container) {
            $root = (Resolve-Path -LiteralPath $folder).ProviderPath.TrimEnd('\') + '\'
            $entries = @{}
            foreach ($f in @(Get-ChildItem -LiteralPath $folder -Recurse -File)) {
                $entries[$f.FullName.Substring($root.Length).Replace('\', '/')] = $f.FullName
            }
            $read = { param($rel) [System.IO.File]::ReadAllText($entries[$rel], $utf8) }.GetNewClosure()
            return (ConvertTo-AlwaysBlueChocolateyContent -Names @($entries.Keys) -Reader $read -Sha256 $null)
        }
        $nupkg = Join-Path -Path $FeedPath -ChildPath "$id.$version.nupkg"
        if (-not (Test-Path -LiteralPath $nupkg -PathType Leaf)) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "$id $version is not in $FeedPath (no $version folder and no $id.$version.nupkg)" -Category "ObjectNotFound")
        }
        $bytes = [System.IO.File]::ReadAllBytes($nupkg)
    }
    else {
        $cacheFile = $null
        if ($CachePath) {
            $cacheFile = Join-Path -Path (Join-Path -Path $CachePath -ChildPath $id.ToLowerInvariant()) -ChildPath "$version.json"
            if (Test-Path -LiteralPath $cacheFile -PathType Leaf) {
                try {
                    $cached = [System.IO.File]::ReadAllText($cacheFile, $utf8) | ConvertFrom-Json
                    if ($cached.PackageHash -eq $Package.PackageHash -and $cached.Content) {
                        Write-Verbose -Message "$id ${version}: read from the cache"
                        $c = $cached.Content
                        return [PSCustomObject]@{
                            Files         = @($c.Files)
                            InstallScript = $c.InstallScript
                            Verification  = $c.Verification
                            Dependencies  = @($c.Dependencies | Where-Object { $_ })
                            Sha256        = $c.Sha256
                        }
                    }
                }
                catch { Write-Verbose -Message "${cacheFile}: unreadable, read again ($($_.Exception.Message))" }
            }
        }
        if (-not $Package.ContentUrl) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2003" -Message "The feed gives no download link for $id $version" -Category "InvalidResult")
        }
        $response = Invoke-AlwaysBlueChocolateyRequest -Uri $Package.ContentUrl -Binary
        if ($response.Status -eq 404 -or $null -eq $response.Bytes) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2001" -Message "The package file of $id $version is gone from the feed ($($Package.ContentUrl))" -Category "ObjectNotFound")
        }
        $bytes = [System.Byte[]]$response.Bytes
        if ($Package.PackageHash -and $Package.PackageHashAlgorithm -eq "SHA512") {
            $sha512 = [System.Security.Cryptography.SHA512]::Create()
            try { $actual = [System.Convert]::ToBase64String($sha512.ComputeHash($bytes)) } finally { $sha512.Dispose() }
            if ($actual -ne $Package.PackageHash) {
                throw (New-AlwaysBlueErrorRecord -Code "AB3002" -Message "The package file of $id $version does not match the feed's SHA-512; it was not read" -Category "SecurityError")
            }
        }
    }

    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try { $nupkgSha = ([System.BitConverter]::ToString($sha256.ComputeHash($bytes))).Replace("-", "").ToLowerInvariant() } finally { $sha256.Dispose() }

    Add-Type -AssemblyName "System.IO.Compression"
    $stream = [System.IO.MemoryStream]::new($bytes)
    try {
        $zip = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Read)
    }
    catch {
        $stream.Dispose()
        throw (New-AlwaysBlueErrorRecord -Code "AB2003" -Message "The package file of $id $version is not a readable nupkg: $($_.Exception.Message)" -Category "InvalidResult")
    }
    try {
        $byName = @{}
        foreach ($z in $zip.Entries) { if ($z.FullName -and -not $z.FullName.EndsWith('/')) { $byName[[System.Uri]::UnescapeDataString($z.FullName)] = $z } }
        $read = {
            param($rel)
            $reader = [System.IO.StreamReader]::new($byName[$rel].Open(), $utf8)
            try { $reader.ReadToEnd() } finally { $reader.Dispose() }
        }.GetNewClosure()
        $content = ConvertTo-AlwaysBlueChocolateyContent -Names @($byName.Keys) -Reader $read -Sha256 $nupkgSha
    }
    finally {
        $zip.Dispose()
        $stream.Dispose()
    }

    if (-not $FeedPath -and $cacheFile) {
        try {
            $dir = Split-Path -Path $cacheFile -Parent
            if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            $json = [PSCustomObject]@{ PackageHash = $Package.PackageHash; Content = $content } | ConvertTo-Json -Depth 5
            [System.IO.File]::WriteAllText($cacheFile, $json, $utf8)
        }
        catch { Write-Verbose -Message "${cacheFile}: not cached ($($_.Exception.Message))" }
    }
    $content
}
