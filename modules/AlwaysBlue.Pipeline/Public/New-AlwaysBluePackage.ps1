function New-AlwaysBluePackage {
    <#
        .SYNOPSIS
            Validates a Wrapp bundle (Test-WrappConfig) and wraps it into an .intunewin (New-IntuneWin32Package), the calls Invoke-WrappIntune itself makes.

        .DESCRIPTION
            Needs the Wrapp.Packager module (and its IntuneWin32App) imported by the caller; without them AB9004. The package is named
            <App.Name with spaces as underscores>_<App.Version>.intunewin unless PackageName is given; a stale file is deleted first.
            With -Validate nothing is wrapped: the result says validated only. Invalid Config.json is AB4003, a missing output AB4006.

        .EXAMPLE
            New-AlwaysBluePackage -Bundle D:\Bundles\Chrome\156_0_8078_48 -OutputPath D:\Output\Chrome
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true)]
        [System.String] $OutputPath,

        [Parameter(Mandatory = $false)]
        [System.String] $PackageName,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Validate
    )

    foreach ($cmd in @("Test-WrappConfig", "New-IntuneWin32Package")) {
        if (-not (Get-Command -Name $cmd -ErrorAction "SilentlyContinue")) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9004" -Message "$cmd is not available: import Wrapp.Packager (and IntuneWin32App) first" -Category "NotInstalled"))
        }
    }

    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $validation = Test-WrappConfig -Config $config -ScriptType "IntunePackager"
    $warnings = [System.String[]]@($validation.Warnings | ForEach-Object { [System.String]$_ })
    foreach ($w in $warnings) { Write-AlwaysBlueLog -Message "Wrapp config warning: $w" -Level "Warn" }
    if (-not $validation.IsValid) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4003" -Message "Config.json fails Wrapp validation: $(@($validation.Errors) -join ' | ')" -Category "InvalidData" -TargetObject $Bundle))
    }

    # IntuneWinAppUtil is a .NET Framework tool without long-path support: a file path of 260 characters or more makes the wrap
    # fail deep inside with "access denied" (0x80070005). Find the longest path first and say which file it is. The \\?\ prefix
    # lets Windows PowerShell 5.1 list such paths at all (Get-ChildItem would skip them).
    $limit = 259
    $longest = $null
    try {
        $full = [System.IO.Path]::GetFullPath($Bundle).TrimEnd("\")
        foreach ($f in [System.IO.Directory]::EnumerateFiles("\\?\$full", "*", [System.IO.SearchOption]::AllDirectories)) {
            $p = $f.Substring(4)
            if ($null -eq $longest -or $p.Length -gt $longest.Length) { $longest = $p }
        }
    }
    catch [System.IO.PathTooLongException] { $longest = "(a path under $Bundle longer than Windows allows)" + (" " * $limit) }
    if ($null -ne $longest -and $longest.Length -gt $limit) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4006" -Message "Path too long for IntuneWinAppUtil ($($longest.Length) characters; the limit is $limit): $($longest.TrimEnd()). Move Paths.DataRoot or Packaging.BundleRoot to a shorter folder, or take deep folders (bundled modules) out of the bundle." -Category "LimitsExceeded" -TargetObject $Bundle))
    }

    $appName = [System.String]$config.App.Name
    $appVersion = [System.String]$config.App.Version
    if ([System.String]::IsNullOrWhiteSpace($PackageName)) { $PackageName = "$($appName.Replace(' ', '_'))_$appVersion.intunewin" }
    if (-not (Test-Path -LiteralPath $OutputPath)) { New-Item -ItemType "Directory" -Path $OutputPath -Force | Out-Null }
    $expected = Join-Path -Path $OutputPath -ChildPath $PackageName
    if (-not $Validate -and (Test-Path -LiteralPath $expected)) { Remove-Item -LiteralPath $expected -Force }

    # The setup file IntuneWinAppUtil records: the Appease install script, or a PSADT bundle's Invoke-AppDeployToolkit.exe (what Wrapp's
    # install command runs), falling back to the .ps1 when a scaffold without the exe was used.
    $setupFile = "Script\InstallScript.ps1"
    if ((Get-AlwaysBlueBinaryFolder -Config $config) -eq "Files") {
        $setupFile = if (Test-Path -LiteralPath (Join-Path -Path $Bundle -ChildPath "Invoke-AppDeployToolkit.exe") -PathType "Leaf") { "Invoke-AppDeployToolkit.exe" } else { "Invoke-AppDeployToolkit.ps1" }
    }
    $params = @{ SourcePath = $Bundle; SetupFile = $setupFile; OutputPath = $OutputPath; PackageName = $PackageName }
    if ($Validate) { $params["Validate"] = $true }
    # New-IntuneWin32Package interleaves Write-WrappStep progress objects with its result; the progress becomes log lines
    # so this cmdlet emits exactly one object.
    $final = $null
    New-IntuneWin32Package @params | ForEach-Object {
        if ($null -ne $_ -and $null -ne $_.PSObject.Properties["_Type"] -and $_._Type -eq "WrappStep") {
            Write-AlwaysBlueLog -Message ("Wrapping {0}{1}" -f $_.Kind, $(if ($_.Detail) { ": $($_.Detail)" } else { "" }))
        }
        elseif ($null -ne $_) { $final = $_ }
    }

    if ($Validate) {
        return (New-AlwaysBlueResult -Status "Succeeded" -Detail "validated; wrap skipped (Validate) -> $expected" -Properties @{ IntunewinPath = $expected; PackageName = $PackageName; SizeBytes = 0L; Warnings = $warnings })
    }
    $produced = if ($null -ne $final -and $null -ne $final.PSObject.Properties["Path"] -and -not [System.String]::IsNullOrWhiteSpace([System.String]$final.Path)) { [System.String]$final.Path } else { $expected }
    if (-not (Test-Path -LiteralPath $produced -PathType "Leaf")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4006" -Message "No .intunewin at $produced" -Category "ObjectNotFound"))
    }
    $size = (Get-Item -LiteralPath $produced).Length
    New-AlwaysBlueResult -Status "Succeeded" -Detail "$PackageName ($size bytes)" -Properties @{ IntunewinPath = $produced; PackageName = $PackageName; SizeBytes = $size; Warnings = $warnings }
}
