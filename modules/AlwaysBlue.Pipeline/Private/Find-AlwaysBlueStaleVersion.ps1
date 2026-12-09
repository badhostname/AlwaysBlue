function Find-AlwaysBlueStaleVersion {
    <#
        .SYNOPSIS
            Names and tags in a bundle's Config.json that carry a version other than the bundle's own.

        .DESCRIPTION
            The upgrade replaces the bundle's current version (App.DotVersion and App.Version) wherever it appears.
            A name that still carries an older version (an earlier upgrade made by hand that missed it) is never
            touched, so every later release would keep that old name. This lists those fields so a technician can
            fix them once. A field that holds the current version, or a {{Version}} or {{DotVersion}} placeholder, is fine.

        .EXAMPLE
            Find-AlwaysBlueStaleVersion -Config (Get-AlwaysBlueBundleConfig -Bundle D:\Bundles\Chrome\139_0_7258_128)
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowNull()]
        [System.Object] $Config
    )

    if ($null -eq $Config) { return }
    $dot = [System.String]$Config.App.DotVersion
    $underscore = [System.String]$Config.App.Version
    $versionLike = '(?<![\d._])\d+(?:[._]\d+){1,3}(?![\d._])'

    function Get-Items ($Object, $Name) {
        if ($null -eq $Object) { return @() }
        $p = $Object.PSObject.Properties[$Name]
        if ($null -eq $p -or $null -eq $p.Value) { return @() }
        return @($p.Value)
    }
    function Test-Field ($Object, $Name, $Path) {
        if ($null -eq $Object) { return }
        $p = $Object.PSObject.Properties[$Name]
        if ($null -eq $p -or $p.Value -isnot [System.String] -or [System.String]::IsNullOrWhiteSpace($p.Value)) { return }
        $text = $p.Value
        if ($text -match '\{\{(Version|DotVersion)\}\}') { return }
        if (($dot -and $text.Contains($dot)) -or ($underscore -and $text.Contains($underscore))) { return }
        $m = [regex]::Match($text, $versionLike)
        if ($m.Success) { [PSCustomObject]@{ Field = $Path; Value = $text; Found = $m.Value } }
    }

    $script = $Config.Script
    $intune = if ($null -ne $script) { $script.IntunePackager } else { $null }
    $sccm = if ($null -ne $script) { $script.SCCMPackager } else { $null }
    $i = 0
    foreach ($pkg in (Get-Items $intune "Packages")) {
        Test-Field $pkg "AppName" "Script.IntunePackager.Packages[$i].AppName"
        $j = 0
        foreach ($a in (Get-Items $pkg "Assignments")) { Test-Field $a "AppName" "Script.IntunePackager.Packages[$i].Assignments[$j].AppName"; $j++ }
        $i++
    }
    $i = 0
    foreach ($pkg in (Get-Items $sccm "Packages")) {
        Test-Field $pkg "AppName" "Script.SCCMPackager.Packages[$i].AppName"
        $j = 0
        foreach ($d in (Get-Items $pkg "Deployments")) { Test-Field $d "AppName" "Script.SCCMPackager.Packages[$i].Deployments[$j].AppName"; $j++ }
        $i++
    }
    Test-Field $intune "Tag" "Script.IntunePackager.Tag"
    Test-Field $sccm "Tag" "Script.SCCMPackager.Tag"
    if ($null -ne $script) {
        Test-Field $script.Install "Tag" "Script.Install.Tag"
        Test-Field $script.Uninstall "Tag" "Script.Uninstall.Tag"
    }
    if ($null -ne $Config.IntuneTenant) {
        foreach ($tp in $Config.IntuneTenant.PSObject.Properties) {
            if ($tp.Value -isnot [System.Management.Automation.PSCustomObject]) { continue }
            $j = 0
            foreach ($a in (Get-Items $tp.Value "Assignments")) { Test-Field $a "AppName" "IntuneTenant.<tenant>.Assignments[$j].AppName"; $j++ }
        }
    }
    if ($null -ne $Config.SCCMSite) {
        foreach ($sp in $Config.SCCMSite.PSObject.Properties) {
            if ($sp.Value -isnot [System.Management.Automation.PSCustomObject]) { continue }
            $j = 0
            foreach ($d in (Get-Items $sp.Value "Deployments")) { Test-Field $d "AppName" "SCCMSite.$($sp.Name).Deployments[$j].AppName"; $j++ }
        }
    }
}
