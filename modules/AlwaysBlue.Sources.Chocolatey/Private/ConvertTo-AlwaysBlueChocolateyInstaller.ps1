function ConvertTo-AlwaysBlueChocolateyInstaller {
    <#
        .SYNOPSIS
            Turns one package version (feed entry and contents) into one object per installer, shaped like Evergreen's
            output so Select-AlwaysBlueCandidate filters it the same way.

        .DESCRIPTION
            In order of preference:
            - Script: the vendor URLs the install script downloads (url / url64bit), with their checksums.
            - Verification: for a package that embeds its installer, the vendor URLs and checksums its
              VERIFICATION.txt lists.
            - Package: neither could be read but the nupkg holds an installer, so the nupkg itself is the download
              (Type nupkg, FileName <id>.<version>.nupkg, Sha256 of the nupkg, which the feed's SHA-512 vouched
              for), with EmbeddedFile naming the installer inside it. A Prepare step expands it.
            When none of these works (the script computes its URL at install time and nothing is embedded), nothing
            is returned and -Reason says why.
            InstallerSource says which; Heuristic is true for the first two, which come from a script or a text
            written by hand. Sha256 is set only when the checksum is a SHA-256.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Management.Automation.PSObject] $Package,

        [Parameter(Mandatory = $true)]
        [System.Management.Automation.PSObject] $Content,

        # Set to why nothing was returned, when nothing was.
        [Parameter(Mandatory = $false)]
        [ref] $Reason
    )

    $knownTypes = @("msi", "exe", "msix", "msixbundle", "appx", "appxbundle", "zip", "7z")
    $installerFiles = @($Content.Files | Where-Object { $_ -match '(?i)^tools/.+\.(exe|msi|msix|msixbundle|appx|appxbundle)$' })

    $script = $null
    if ($Content.InstallScript) {
        $script = ConvertFrom-AlwaysBlueChocolateyScript -Script $Content.InstallScript -Version $Package.Version -PackageId $Package.Id
    }
    $downloads = @()
    $source = $null
    if ($script -and @($script.Downloads).Count -gt 0) { $downloads = @($script.Downloads); $source = "Script" }
    elseif ($Content.Verification -and $installerFiles.Count -gt 0) {
        $downloads = @(ConvertFrom-AlwaysBlueChocolateyVerification -Text $Content.Verification)
        if ($downloads.Count -gt 0) { $source = "Verification" }
    }

    $common = [ordered]@{
        PackageIdentifier = $Package.Id
        PackageName       = $Package.Title
        Publisher         = $Package.Authors
        SilentArgs        = if ($script) { $script.SilentArgs } else { $null }
        SoftwareName      = if ($script) { $script.SoftwareName } else { $null }
        ManifestUrl       = $Package.GalleryUrl
        PackageSourceUrl  = $Package.PackageSourceUrl
        ProjectUrl        = $Package.ProjectUrl
    }

    foreach ($d in $downloads) {
        $leaf = $null
        $ext = $null
        try {
            $leaf = [System.IO.Path]::GetFileName(([System.Uri]$d.Url).AbsolutePath)
            $ext = [System.IO.Path]::GetExtension($leaf).TrimStart(".").ToLowerInvariant()
        }
        catch { $leaf = $null }
        $type = if ($knownTypes -contains $ext) { $ext } elseif ($script -and $script.FileType) { $script.FileType } else { $null }
        if ($source -eq "Verification" -and -not $type) { continue }
        $type = if ($type) { ([System.String]$type).ToLowerInvariant() } else { $null }
        $sum = [System.String]$d.Checksum
        $sumType = if ($d.ChecksumType) { ([System.String]$d.ChecksumType).ToLowerInvariant() } elseif ($sum.Length -eq 64) { "sha256" } else { $null }
        $o = [ordered]@{
            PSTypeName      = "AlwaysBlue.ChocolateyInstaller"
            Version         = $Package.Version
            Architecture    = $d.Architecture
            Type            = $type
            InstallerType   = $type
            Date            = $Package.Published
            Sha256          = if ($sumType -eq "sha256" -and $sum -match '^[0-9a-fA-F]{64}$') { $sum.ToLowerInvariant() } else { $null }
            URI             = $d.Url
            InstallerSource = $source
            Heuristic       = $true
            Checksum        = if ($sum) { $sum } else { $null }
            ChecksumType    = $sumType
            EmbeddedFile    = $null
            FileName        = if ($leaf -and $ext -and $knownTypes -contains $ext) { $null } else { "$($Package.Id)-$($Package.Version)-$($d.Architecture).$type" }
        }
        foreach ($k in $common.Keys) { $o[$k] = $common[$k] }
        $o["Source"] = "Chocolatey"
        [PSCustomObject]$o
    }
    if ($downloads.Count -gt 0) { return }

    # The nupkg itself: one object per embedded installer, or one for the package.
    $embedded = @()
    if ($script -and @($script.EmbeddedFiles).Count -gt 0) {
        foreach ($e in $script.EmbeddedFiles) {
            $path = $installerFiles | Where-Object { ($_ -split '/')[-1] -eq $e.Name } | Select-Object -First 1
            if ($path) { $embedded += [PSCustomObject]@{ Architecture = $e.Architecture; Path = $path } }
        }
    }
    if ($embedded.Count -eq 0) {
        foreach ($f in $installerFiles) {
            $embedded += [PSCustomObject]@{ Architecture = (Get-AlwaysBlueChocolateyArchitecture -Text (($f -split '/')[-1])); Path = $f }
        }
    }
    if ($embedded.Count -eq 0) {
        # Nothing to package: the script works out its download when it runs, and the nupkg holds no installer.
        $why = if (-not $Content.InstallScript) { "it has no install script" }
        elseif ($script -and @($script.Unresolved).Count -gt 0) { "its install script works out $(@($script.Unresolved) -join ', ') when it runs" }
        else { "its install script names no download AlwaysBlue can read" }
        if ($null -ne $Reason) { $Reason.Value = "$why, and the package holds no installer" }
        return
    }
    foreach ($e in $embedded) {
        $innerType = if ($e.Path) { [System.IO.Path]::GetExtension($e.Path).TrimStart(".").ToLowerInvariant() } else { $null }
        $o = [ordered]@{
            PSTypeName      = "AlwaysBlue.ChocolateyInstaller"
            Version         = $Package.Version
            Architecture    = $e.Architecture
            Type            = "nupkg"
            InstallerType   = $innerType
            Date            = $Package.Published
            Sha256          = $Content.Sha256
            URI             = $Package.ContentUrl
            InstallerSource = "Package"
            Heuristic       = $false
            Checksum        = $Package.PackageHash
            ChecksumType    = if ($Package.PackageHashAlgorithm) { $Package.PackageHashAlgorithm.ToLowerInvariant() } else { $null }
            EmbeddedFile    = $e.Path
            FileName        = "$($Package.Id).$($Package.Version).nupkg"
        }
        foreach ($k in $common.Keys) { $o[$k] = $common[$k] }
        $o["Source"] = "Chocolatey"
        [PSCustomObject]$o
    }
}
