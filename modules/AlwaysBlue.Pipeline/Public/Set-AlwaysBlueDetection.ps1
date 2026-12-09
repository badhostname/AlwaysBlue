function Set-AlwaysBlueDetection {
    <#
        .SYNOPSIS
            Rewrites a Wrapp bundle's detection for the version it now holds: Script.Detect (what Appease, ConfigMgr and Intune's
            detection script evaluate) and every Intune package's DetectionRules.

        .DESCRIPTION
            Mode (the catalog's Packaging.Detection.Mode):
            - FromTemplate: nothing changes. The version fill has already moved the template's own tests to the new version.
            - Msi: the installer's ProductCode proves the install, so a new version is never mistaken for the old one. Intune gets a
              native MSI rule on that code. Script.Detect checks the product's uninstall key in the 64- and 32-bit views: (A -or B).
              The code is -ProductCode, else read from App.MSIFile in the bundle's binary folder (the MSI actually packaged, even when
              Prepare extracted it from an archive).
            - FileVersion: the file at -Path must report at least the new version. Script.Detect gets one test, and Intune uses
              Wrapp's generated detection script (DetectionRules empty), the way Wrapp-authored bundles detect.
            - RegistryDisplayVersion: the uninstall entry whose DisplayName matches -DisplayNamePattern (either registry view) must
              report at least the new version. Script.Detect gets a Command test; Intune uses the generated script.

            Every other Expression_<option> is removed, since it named the old tests. No value contains a single quote: Wrapp embeds
            Script.Detect in its generated detection script inside single quotes, and one quote breaks it. %VAR% in -Path becomes
            $(${Env:VAR}), the form Wrapp's DetectScript expands.

            Returns one AlwaysBlue.Result: Mode, Tests, IntuneRules, ProductCode. A missing ProductCode, Path or pattern is AB4008.

        .EXAMPLE
            Set-AlwaysBlueDetection -Bundle D:\Bundles\7-Zip\25_01 -Mode Msi -DotVersion 25.01

        .EXAMPLE
            Set-AlwaysBlueDetection -Bundle $b -Mode FileVersion -DotVersion 141.0.7390.66 -Path '%ProgramFiles%\Google\Chrome\Application\chrome.exe'
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true)]
        [ValidateSet("FromTemplate", "Msi", "RegistryDisplayVersion", "FileVersion")]
        [System.String] $Mode,

        [Parameter(Mandatory = $true)]
        [System.String] $DotVersion,

        [Parameter(Mandatory = $false)]
        [System.String] $ProductCode,

        [Parameter(Mandatory = $false)]
        [System.String] $DisplayNamePattern,

        [Parameter(Mandatory = $false)]
        [System.String] $Path
    )

    if ($Mode -eq "FromTemplate") {
        return (New-AlwaysBlueResult -Status "Skipped" -Detail "detection kept from the template" -Properties @{ Mode = $Mode; Tests = 0; IntuneRules = 0; ProductCode = $null })
    }

    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $uninstall64 = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
    $uninstall32 = "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    function New-Test ([System.String] $Symbol, [System.String] $TestPath, [System.String] $Command, [System.String] $Property, [System.String] $Operator, [System.String] $Value) {
        [PSCustomObject][ordered]@{ Name = $Symbol; Symbol = $Symbol; Path = $TestPath; Command = $Command; Property = $Property; Operator = $Operator; Value = $Value }
    }
    function Stop-Detection ([System.String] $Message) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4008" -Message $Message -Category "InvalidData" -TargetObject $Bundle))
    }

    $intuneRules = @()
    switch ($Mode) {
        "Msi" {
            if ([System.String]::IsNullOrWhiteSpace($ProductCode)) {
                $msiFile = [System.String]$config.App.MSIFile
                if ([System.String]::IsNullOrWhiteSpace($msiFile)) { Stop-Detection "Detection Msi needs an MSI: App.MSIFile is empty (an EXE installer? use RegistryDisplayVersion or FileVersion)" }
                $msiPath = Join-Path -Path (Join-Path -Path $Bundle -ChildPath (Get-AlwaysBlueBinaryFolder $config)) -ChildPath $msiFile
                if (-not (Test-Path -LiteralPath $msiPath -PathType "Leaf")) { Stop-Detection "Detection Msi: $msiPath does not exist" }
                try { $ProductCode = (Get-AlwaysBlueMsiProperty -Path $msiPath -Name "ProductCode")["ProductCode"] }
                catch { Stop-Detection "Detection Msi: the ProductCode of $msiFile could not be read ($($_.Exception.Message))" }
            }
            if ($ProductCode -notmatch '^\{?[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}?$') { Stop-Detection "Detection Msi: '$ProductCode' is not an MSI ProductCode" }
            $code = "{" + $ProductCode.Trim("{", "}").ToUpperInvariant() + "}"
            $ProductCode = $code
            $tests = @(
                (New-Test "A" "$uninstall64\$code" "" "Exists" "-eq" "True"),
                (New-Test "B" "$uninstall32\$code" "" "Exists" "-eq" "True")
            )
            $expression = "(A -or B)"
            $intuneRules = @([PSCustomObject][ordered]@{ Type = "MSI"; ProductCode = $code; ProductVersionOperator = "notConfigured"; ProductVersion = "" })
        }
        "FileVersion" {
            if ([System.String]::IsNullOrWhiteSpace($Path)) { Stop-Detection "Detection FileVersion needs Packaging.Detection.Path (the file whose version proves the install)" }
            $p = [System.Text.RegularExpressions.Regex]::Replace($Path.Trim(), '%([^%]+)%', { param($m) '$(${Env:' + $m.Groups[1].Value + '})' })
            if ($p.Contains("'")) { Stop-Detection "Detection FileVersion: Path must not contain a single quote ($Path)" }
            $tests = @(New-Test "Base" $p "" "VersionInfo.FileVersion" "-ge" $DotVersion)
            $expression = "(Base)"
        }
        "RegistryDisplayVersion" {
            if ([System.String]::IsNullOrWhiteSpace($DisplayNamePattern)) { Stop-Detection "Detection RegistryDisplayVersion needs Packaging.Detection.DisplayNamePattern (a regex on the uninstall entry's DisplayName)" }
            # Inside a double-quoted PowerShell string: escape the characters that would end or expand it; a single quote becomes
            # "." (any character), since it cannot appear at all.
            $pattern = $DisplayNamePattern.Replace('`', '``').Replace('"', '`"').Replace('$', '`$').Replace("'", ".")
            if ($pattern -ne $DisplayNamePattern.Replace('`', '``').Replace('"', '`"').Replace('$', '`$')) {
                Write-AlwaysBlueLog -Message "Detection: a single quote in DisplayNamePattern became '.' (Wrapp's detection script cannot carry quotes)" -Level "Warn"
            }
            $command = "Get-ItemProperty -Path ""$uninstall64\*"", ""$uninstall32\*"" -ErrorAction SilentlyContinue | Where-Object { `$_.DisplayName -match ""$pattern"" } | Select-Object -First 1"
            $tests = @(New-Test "Base" "" $command "DisplayVersion" "-ge" $DotVersion)
            $expression = "(Base)"
        }
    }

    # Script.Detect: the new tests, one default expression (the old per-option expressions named the old tests).
    $detect = [PSCustomObject][ordered]@{ Expression_Default = $expression; Tests = $tests }
    $config.Script | Add-Member -NotePropertyName "Detect" -NotePropertyValue $detect -Force

    $packages = 0
    $intune = $config.Script.PSObject.Properties["IntunePackager"]
    if ($null -ne $intune -and $null -ne $intune.Value) {
        foreach ($pkg in @($intune.Value.Packages)) {
            if ($null -eq $pkg) { continue }
            $pkg | Add-Member -NotePropertyName "DetectionRules" -NotePropertyValue @($intuneRules) -Force
            $packages++
        }
    }

    Set-AlwaysBlueBundleConfig -Bundle $Bundle -Config $config
    $how = if ($intuneRules.Count -gt 0) { "native $($intuneRules[0].Type) rule" } else { "generated detection script" }
    $detail = "detection $Mode for $DotVersion$(if ($ProductCode) { " ($ProductCode)" }): $($tests.Count) test(s); Intune ($packages package(s)): $how"
    Write-AlwaysBlueLog -Message "Detection: $detail"
    New-AlwaysBlueResult -Status "Succeeded" -Detail $detail -Properties @{ Mode = $Mode; Tests = $tests.Count; IntuneRules = $intuneRules.Count; ProductCode = $(if ($ProductCode) { $ProductCode } else { $null }) }
}
