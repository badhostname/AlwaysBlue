########################################################################
# InstallScript - AlwaysBlue built-in template "appease-exe"
#
# Runs the EXE installer named in Config.json (App.EXEFile, in the B
# folder) with the AlwaysBlue policy's install arguments - its silent
# switch, e.g. /S or /quiet /norestart. AlwaysBlue swaps the EXE and the
# version for every release; edit anything else in the Wrapp GUI and it
# carries forward to the next version.
#
# Exit codes: the installer's own. 0, 3010 (restart needed) and 1641
# (restart started) are success; anything else fails the install.
########################################################################
param ([string]$PackageOption = "Default")

# Script details
$ScriptType = "Install"
$ScriptVersion = "1.0"

$CallScriptPath = $script:MyInvocation.MyCommand.Path
$CallScriptArguments = [System.Environment]::GetCommandLineArgs()
$CallScriptParams = $psboundparameters

$Global:Abort = $False

. $PSScriptRoot\Appease.ps1
if ($Global:Abort) {Exit $Global:StatusError}

trap { Trap-Status "Unexpected error occurred: " $_ }

""
"--------Application-specific code commencing----------"
""
"This script installs $($App.Company) $($App.Name) $($App.DotVersion)"
"Package Option: $PackageOption"

# The silent switch comes from the AlwaysBlue policy (Packaging.InstallArgs). An EXE run without one may wait for a click.
$InstallArgs = "{{InstallArgs}}"
if ($InstallArgs -like '*{{*') { $InstallArgs = "" }
if ([string]::IsNullOrWhiteSpace($InstallArgs)) { "Warning: no install arguments; the installer may not run silently." }

$InstallerPath = Join-Path -Path $PackagePath -ChildPath "B\$($App.EXEFile)"
if (-not (Test-Path -LiteralPath $InstallerPath)) { Trap-Status "Installer not found: $InstallerPath" 1 }

"`"$InstallerPath`" $InstallArgs"
$Process = if ([string]::IsNullOrWhiteSpace($InstallArgs)) {
    Start-Process -FilePath $InstallerPath -Wait -PassThru
} else {
    Start-Process -FilePath $InstallerPath -ArgumentList $InstallArgs -Wait -PassThru
}
$ExitCode = $Process.ExitCode
"Installer exit code: $ExitCode"
if (@(0, 3010, 1641) -notcontains $ExitCode) { Trap-Status "The installer failed with exit code $ExitCode" $ExitCode }

########################################################################
# End of code specific to install
########################################################################
Report-Wrapup

""
"Install complete."
Exit $ExitCode
