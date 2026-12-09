function ConvertTo-AlwaysBlueWinGetInstaller {
    <#
        .SYNOPSIS
            Turns one version's parsed installer manifest (and the locale manifest, when read) into one object per
            installer, shaped like Evergreen's output so Select-AlwaysBlueCandidate filters it the same way.

        .DESCRIPTION
            Root-level installer fields are the defaults; a field on the installer replaces them, and InstallerSwitches
            merge key by key, as winget does. Installers for other platforms than Windows.Desktop are left out.
            Type is the file type (msi, exe, msix, zip), taken from the URL or, when the URL has none, from InstallerType;
            InstallerType keeps winget's own value (wix, nullsoft, inno, burn...).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Collections.IDictionary] $Installer,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Locale,

        [Parameter(Mandatory = $true)]
        [System.String] $ManifestUrl
    )

    $skip = @("Installers", "ManifestType", "ManifestVersion", "PackageIdentifier", "PackageVersion", "PackageLocale")
    $defaults = [ordered]@{}
    foreach ($k in $Installer.Keys) { if ($skip -notcontains $k) { $defaults[$k] = $Installer[$k] } }

    $typeByInstaller = @{
        msi = "msi"; wix = "msi"; burn = "exe"; nullsoft = "exe"; inno = "exe"; exe = "exe"; portable = "exe"
        msix = "msix"; appx = "appx"; zip = "zip"; pwa = "pwa"; font = "font"
    }
    $knownTypes = @("msi", "exe", "msix", "msixbundle", "appx", "appxbundle", "zip")

    foreach ($i in @($Installer["Installers"])) {
        if ($null -eq $i) { continue }
        $e = [ordered]@{}
        foreach ($k in $defaults.Keys) { $e[$k] = $defaults[$k] }
        foreach ($k in $i.Keys) {
            if ($k -eq "InstallerSwitches" -and $e[$k] -is [System.Collections.IDictionary] -and $i[$k] -is [System.Collections.IDictionary]) {
                $merged = [ordered]@{}
                foreach ($s in $e[$k].Keys) { $merged[$s] = $e[$k][$s] }
                foreach ($s in $i[$k].Keys) { $merged[$s] = $i[$k][$s] }
                $e[$k] = $merged
            }
            else { $e[$k] = $i[$k] }
        }

        $platforms = @($e["Platform"] | Where-Object { $_ })
        if ($platforms.Count -gt 0 -and $platforms -notcontains "Windows.Desktop") { continue }

        $url = [System.String]$e["InstallerUrl"]
        if ([System.String]::IsNullOrWhiteSpace($url)) { continue }
        $installerType = ([System.String]$e["InstallerType"]).ToLowerInvariant()
        $fileType = $null
        try {
            $leaf = [System.IO.Path]::GetFileName(([System.Uri]$url).AbsolutePath)
            $ext = [System.IO.Path]::GetExtension($leaf).TrimStart(".").ToLowerInvariant()
            if ($knownTypes -contains $ext) { $fileType = $ext }
        }
        catch { $leaf = $null }
        if (-not $fileType -and $typeByInstaller.ContainsKey($installerType)) { $fileType = $typeByInstaller[$installerType] }

        $switches = $e["InstallerSwitches"]
        $silent = if ($switches -is [System.Collections.IDictionary]) { $switches["Silent"] } else { $null }
        $custom = if ($switches -is [System.Collections.IDictionary]) { $switches["Custom"] } else { $null }
        $upgradeCode = $null
        foreach ($entry in @($e["AppsAndFeaturesEntries"])) {
            if ($entry -is [System.Collections.IDictionary] -and $entry["UpgradeCode"]) { $upgradeCode = $entry["UpgradeCode"]; break }
        }
        $sha = [System.String]$e["InstallerSha256"]

        [PSCustomObject]@{
            PSTypeName          = "AlwaysBlue.WinGetInstaller"
            Version             = [System.String]$Installer["PackageVersion"]
            Architecture        = ([System.String]$e["Architecture"]).ToLowerInvariant()
            Type                = $fileType
            InstallerType       = $installerType
            NestedInstallerType = [System.String]$e["NestedInstallerType"]
            Scope               = ([System.String]$e["Scope"]).ToLowerInvariant()
            Language            = [System.String]$e["InstallerLocale"]
            Date                = [System.String]$e["ReleaseDate"]
            Sha256              = if ($sha) { $sha.ToLowerInvariant() } else { $null }
            URI                 = $url
            PackageIdentifier   = [System.String]$Installer["PackageIdentifier"]
            PackageName         = if ($Locale) { [System.String]$Locale["PackageName"] } else { $null }
            Publisher           = if ($Locale) { [System.String]$Locale["Publisher"] } else { $null }
            ProductCode         = [System.String]$e["ProductCode"]
            UpgradeCode         = [System.String]$upgradeCode
            SilentArgs          = [System.String]$silent
            CustomArgs          = [System.String]$custom
            UpgradeBehavior     = [System.String]$e["UpgradeBehavior"]
            MinimumOSVersion    = [System.String]$e["MinimumOSVersion"]
            ElevationRequirement = [System.String]$e["ElevationRequirement"]
            ManifestUrl         = $ManifestUrl
            Source              = "WinGet"
        }
    }
}
