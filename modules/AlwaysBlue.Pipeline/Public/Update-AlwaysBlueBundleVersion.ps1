function Update-AlwaysBlueBundleVersion {
    <#
        .SYNOPSIS
            Applies a new version to a bundle with Wrapp's upgrade rules, then fills placeholders still literal in Config.json and the scripts.

        .DESCRIPTION
            App.DotVersion takes the dots, App.Version the underscores; EXEFile or MSIFile is set from the SetupFile's extension (.msi/.msp = MSIFile).
            The old version strings are replaced (dots first, then underscores) in Intune package AppName, AppVersion, assignment AppName,
            detection and requirement rule values, SCCM package AppName, SoftwareVersion, deployment AppName, the four Tags, Script.Detect tests,
            and the older layout's IntuneTenant.<id>.Assignments and SCCMSite.<code>.Deployments. Placeholders then expand with
            Expand-AlwaysBluePlaceholder: Wrapp's built-ins come from the App section unless Placeholders overrides them.

        .EXAMPLE
            Update-AlwaysBlueBundleVersion -Bundle D:\Bundles\7-Zip\25_01 -DotVersion 25.01 -SetupFile 7z2501-x64.msi -Placeholders @{ InstallArgs = '/qn' }
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true)]
        [System.String] $DotVersion,

        [Parameter(Mandatory = $false)]
        [System.String] $SetupFile,

        [Parameter(Mandatory = $false)]
        [System.String] $OldDotVersion,

        [Parameter(Mandatory = $false)]
        [System.String] $OldVersion,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Placeholders = @{}
    )

    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $app = $config.App
    if ($null -eq $app) { throw [System.IO.InvalidDataException]::new("Config.json has no App section") }
    $newDot = $DotVersion.Trim()
    $newUnderscore = ConvertTo-AlwaysBlueWrappVersion -DotVersion $newDot
    $oldDot = if ($PSBoundParameters.ContainsKey("OldDotVersion")) { $OldDotVersion } else { [System.String]$app.DotVersion }
    $oldUnderscore = if ($PSBoundParameters.ContainsKey("OldVersion")) { $OldVersion } else { [System.String]$app.Version }

    function Set-Prop ($Object, $Name, $Value) {
        if ($null -eq $Object) { return }
        $p = $Object.PSObject.Properties[$Name]
        if ($null -eq $p) { $Object | Add-Member -MemberType "NoteProperty" -Name $Name -Value $Value } else { $p.Value = $Value }
    }
    function Get-Items ($Object, $Name) {
        if ($null -eq $Object) { return @() }
        $p = $Object.PSObject.Properties[$Name]
        if ($null -eq $p -or $null -eq $p.Value) { return @() }
        return @($p.Value)
    }

    Set-Prop $app "DotVersion" $newDot
    Set-Prop $app "Version" $newUnderscore
    if (-not [System.String]::IsNullOrWhiteSpace($SetupFile)) {
        $ext = [System.IO.Path]::GetExtension($SetupFile).ToLowerInvariant()
        if ($ext -eq ".msi" -or $ext -eq ".msp") { Set-Prop $app "MSIFile" $SetupFile; Set-Prop $app "EXEFile" "" }
        else { Set-Prop $app "EXEFile" $SetupFile; Set-Prop $app "MSIFile" "" }
    }

    $script:__abReplacedCount = 0
    function Set-Versioned ($Object, $Name) {
        if ($null -eq $Object) { return }
        $p = $Object.PSObject.Properties[$Name]
        if ($null -eq $p -or $p.Value -isnot [System.String]) { return }
        $n = Update-AlwaysBlueVersionString -Text $p.Value -OldDot $oldDot -NewDot $newDot -OldUnderscore $oldUnderscore -NewUnderscore $newUnderscore
        if ($n -ne $p.Value) { $p.Value = $n; $script:__abReplacedCount++ }
    }

    $scriptSection = $config.Script
    $intune = if ($null -ne $scriptSection) { $scriptSection.IntunePackager } else { $null }
    $sccm = if ($null -ne $scriptSection) { $scriptSection.SCCMPackager } else { $null }
    foreach ($pkg in (Get-Items $intune "Packages")) {
        Set-Versioned $pkg "AppName"
        if ($null -ne $pkg.PSObject.Properties["AppVersion"]) { Set-Prop $pkg "AppVersion" $newDot; $script:__abReplacedCount++ }
        foreach ($a in (Get-Items $pkg "Assignments")) { Set-Versioned $a "AppName" }
        foreach ($key in @("DetectionRules", "AdditionalRequirementRules")) {
            foreach ($rule in (Get-Items $pkg $key)) { foreach ($field in @("Value", "VersionValue", "ProductVersion")) { Set-Versioned $rule $field } }
        }
    }
    foreach ($pkg in (Get-Items $sccm "Packages")) {
        Set-Versioned $pkg "AppName"
        if ($null -ne $pkg.PSObject.Properties["SoftwareVersion"]) { Set-Prop $pkg "SoftwareVersion" $newDot; $script:__abReplacedCount++ }
        foreach ($d in (Get-Items $pkg "Deployments")) { Set-Versioned $d "AppName" }
    }
    Set-Versioned $intune "Tag"
    Set-Versioned $sccm "Tag"
    if ($null -ne $scriptSection) {
        Set-Versioned $scriptSection.Install "Tag"
        Set-Versioned $scriptSection.Uninstall "Tag"
        if ($null -ne $scriptSection.Detect) { foreach ($t in (Get-Items $scriptSection.Detect "Tests")) { Set-Versioned $t "Value" } }
    }
    if ($null -ne $config.IntuneTenant) {
        foreach ($tp in $config.IntuneTenant.PSObject.Properties) {
            if ($tp.Value -is [System.Management.Automation.PSCustomObject]) { foreach ($a in (Get-Items $tp.Value "Assignments")) { Set-Versioned $a "AppName" } }
        }
    }
    if ($null -ne $config.SCCMSite) {
        foreach ($sp in $config.SCCMSite.PSObject.Properties) {
            if ($sp.Value -is [System.Management.Automation.PSCustomObject]) { foreach ($d in (Get-Items $sp.Value "Deployments")) { Set-Versioned $d "AppName" } }
        }
    }
    $replaced = $script:__abReplacedCount

    # Placeholder values: Wrapp's built-ins from the App section, overridden by the caller's values.
    $values = @{}
    foreach ($n in @("Company", "Name", "Language", "GUID", "EXEFile", "MSIFile")) { $values[$n] = [System.String]$app.$n }
    $values["Version"] = $newUnderscore
    $values["DotVersion"] = $newDot
    if (-not [System.String]::IsNullOrWhiteSpace($SetupFile)) { $values["SetupFile"] = $SetupFile }
    if ($null -ne $Placeholders) { foreach ($k in $Placeholders.Keys) { $values[[System.String]$k] = $Placeholders[$k] } }

    $script:__abFilled = 0
    $script:__abUnknown = [System.Collections.Generic.List[System.String]]::new()
    function Expand-Node ($Node) {
        if ($Node -is [System.Management.Automation.PSCustomObject]) {
            foreach ($p in $Node.PSObject.Properties) {
                if ($p.Value -is [System.String]) {
                    if ($p.Value -notmatch $script:PlaceholderPattern) { continue }
                    $r = Expand-AlwaysBluePlaceholder -InputObject $p.Value -Values $values -Report
                    if ($r.Replaced -gt 0) { $p.Value = $r.Text; $script:__abFilled += $r.Replaced }
                    foreach ($u in $r.LeftUnknown) { if (-not ($script:__abUnknown -contains $u)) { $script:__abUnknown.Add($u) } }
                }
                elseif ($p.Value -is [System.Array] -or $p.Value -is [System.Management.Automation.PSCustomObject]) { Expand-Node $p.Value }
            }
        }
        elseif ($Node -is [System.Array]) {
            for ($i = 0; $i -lt $Node.Length; $i++) {
                if ($Node[$i] -is [System.String]) {
                    if ($Node[$i] -notmatch $script:PlaceholderPattern) { continue }
                    $r = Expand-AlwaysBluePlaceholder -InputObject $Node[$i] -Values $values -Report
                    if ($r.Replaced -gt 0) { $Node[$i] = $r.Text; $script:__abFilled += $r.Replaced }
                    foreach ($u in $r.LeftUnknown) { if (-not ($script:__abUnknown -contains $u)) { $script:__abUnknown.Add($u) } }
                }
                else { Expand-Node $Node[$i] }
            }
        }
    }
    Expand-Node $config
    Set-AlwaysBlueBundleConfig -Bundle $Bundle -Config $config

    $scriptDir = Join-Path -Path $Bundle -ChildPath "Script"
    $textFiles = @(Get-ChildItem -LiteralPath $scriptDir -Filter "*.ps1" -File | Select-Object -ExpandProperty "FullName")
    $psadt = Join-Path -Path $Bundle -ChildPath "Invoke-AppDeployToolkit.ps1"
    if (Test-Path -LiteralPath $psadt -PathType "Leaf") { $textFiles += $psadt }
    foreach ($file in $textFiles) {
        $text = Get-Content -LiteralPath $file -Raw
        if ($null -eq $text -or $text -notmatch $script:PlaceholderPattern) { continue }
        $r = Expand-AlwaysBluePlaceholder -InputObject $text -Values $values -Report
        if ($r.Replaced -gt 0) {
            [System.IO.File]::WriteAllText($file, $r.Text, [System.Text.UTF8Encoding]::new($false))
            $script:__abFilled += $r.Replaced
        }
        if ($r.LeftUnknown.Count -gt 0) {
            Write-AlwaysBlueLog -Message "Bundle: $([System.IO.Path]::GetFileName($file)) keeps unknown placeholders $($r.LeftUnknown -join ', ')" -Level "Warn"
            foreach ($u in $r.LeftUnknown) { if (-not ($script:__abUnknown -contains $u)) { $script:__abUnknown.Add($u) } }
        }
    }

    $from = if ([System.String]::IsNullOrEmpty($oldDot)) { "" } else { "$oldDot -> " }
    Write-AlwaysBlueLog -Message "Bundle: version $from$newDot ($newUnderscore); $replaced version field(s) replicated, $($script:__abFilled) placeholder(s) filled"
    New-AlwaysBlueResult -Status "Succeeded" -Detail "version $newDot applied" -Properties @{
        Replaced    = $replaced
        Filled      = $script:__abFilled
        LeftUnknown = [System.String[]]$script:__abUnknown.ToArray()
    }
}
