function Set-AlwaysBlueBundleShortcut {
    <#
        .SYNOPSIS
            Writes a bundle's Shortcuts\Install.lnk and Shortcuts\Uninstall.lnk the way the Wrapp GUI does, when they are missing.

        .DESCRIPTION
            Mirrors Wrapp's BundleService.CreateBundleAsync (WriteLnkShortcut) and ScriptFrameworkProvider.GetShortcuts and
            IsSupersededShortcut. The framework comes from Config.json (Get-AlwaysBlueBinaryFolder: Files = PSADT, else Appease).
            Each shortcut runs C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe with an empty WorkingDirectory, so the
            relative path in its arguments resolves against the shortcut's own folder and the bundle stays portable:

            - Appease: -noexit -ExecutionPolicy Bypass -command "&..\Script\InstallScript.ps1" (UninstallScript.ps1 for Uninstall).
            - PSADT: -ExecutionPolicy Bypass -Command "& '..\Invoke-AppDeployToolkit.exe' -DeploymentType Install -DeployMode Silent"
              (-DeploymentType Uninstall for Uninstall).

            A shortcut already there is the author's and is kept, unless it carries exactly the arguments earlier Wrapp versions
            wrote (Appease only: -ExecutionPolicy Bypass -File "..\Script\InstallScript.ps1"), which no longer work and are
            rewritten. Written with WScript.Shell; a shortcut that cannot be written or read is a warning, never a failure.

            Returns one AlwaysBlue.Result: Written and Kept (shortcut file names).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle
    )

    $powerShellPath = 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe'
    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $isPsadt = (Get-AlwaysBlueBinaryFolder $config) -eq "Files"
    $shortcuts = if ($isPsadt) {
        @(
            @{ Name = "Install.lnk"; Arguments = '-ExecutionPolicy Bypass -Command "& ''..\Invoke-AppDeployToolkit.exe'' -DeploymentType Install -DeployMode Silent"' },
            @{ Name = "Uninstall.lnk"; Arguments = '-ExecutionPolicy Bypass -Command "& ''..\Invoke-AppDeployToolkit.exe'' -DeploymentType Uninstall -DeployMode Silent"' }
        )
    }
    else {
        @(
            @{ Name = "Install.lnk"; Arguments = '-noexit -ExecutionPolicy Bypass -command "&..\Script\InstallScript.ps1"' },
            @{ Name = "Uninstall.lnk"; Arguments = '-noexit -ExecutionPolicy Bypass -command "&..\Script\UninstallScript.ps1"' }
        )
    }
    # What earlier Wrapp versions wrote (Appease only): Wrapp's own output, rewritten; any other existing shortcut is the author's.
    $superseded = @{
        "Install.lnk"   = '-ExecutionPolicy Bypass -File "..\Script\InstallScript.ps1"'
        "Uninstall.lnk" = '-ExecutionPolicy Bypass -File "..\Script\UninstallScript.ps1"'
    }

    $written = [System.Collections.Generic.List[System.String]]::new()
    $kept = [System.Collections.Generic.List[System.String]]::new()
    $shell = $null
    try {
        $dir = Join-Path -Path ([System.IO.Path]::GetFullPath($Bundle)) -ChildPath "Shortcuts"
        if (-not (Test-Path -LiteralPath $dir -PathType "Container")) { New-Item -ItemType "Directory" -Path $dir -Force -ErrorAction "Stop" | Out-Null }
        $shell = New-Object -ComObject "WScript.Shell" -ErrorAction "Stop"
        foreach ($s in $shortcuts) {
            $path = Join-Path -Path $dir -ChildPath $s.Name
            if (Test-Path -LiteralPath $path) {
                $existing = $null
                try { $existing = [System.String]$shell.CreateShortcut($path).Arguments }
                catch { Write-AlwaysBlueLog -Message "Bundle: could not read shortcut $path ($($_.Exception.Message)); kept" -Level "Warn" }
                $old = $false
                if (-not $isPsadt -and $null -ne $existing) { $old = [System.String]::Equals($existing, $superseded[$s.Name], [System.StringComparison]::Ordinal) }
                if (-not $old) { $kept.Add($s.Name); continue }
            }
            try {
                $lnk = $shell.CreateShortcut($path)
                $lnk.TargetPath = $powerShellPath
                $lnk.Arguments = $s.Arguments
                # Empty, so the relative path in Arguments resolves against the shortcut's own folder at launch.
                $lnk.WorkingDirectory = ""
                $lnk.Save()
                [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($lnk)
                $written.Add($s.Name)
                Write-AlwaysBlueLog -Message "Bundle: wrote shortcut $($s.Name) to $path"
            }
            catch { Write-AlwaysBlueLog -Message "Bundle: failed to write shortcut $($s.Name) ($($_.Exception.Message))" -Level "Warn" }
        }
    }
    catch { Write-AlwaysBlueLog -Message "Bundle: shortcuts not written ($($_.Exception.Message))" -Level "Warn" }
    finally {
        if ($null -ne $shell) { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    }

    $detail = @()
    if ($written.Count) { $detail += "written: $($written -join ', ')" }
    if ($kept.Count) { $detail += "kept: $($kept -join ', ')" }
    New-AlwaysBlueResult -Status "Succeeded" -Detail $(if ($detail.Count) { $detail -join "; " } else { "no shortcut written" }) -Properties @{
        Written = $written.ToArray()
        Kept    = $kept.ToArray()
    }
}
