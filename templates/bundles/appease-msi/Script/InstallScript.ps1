########################################################################
# InstallScript - AlwaysBlue built-in template "appease-msi"
#
# Installs the MSI named in Config.json (App.MSIFile, in the B folder)
# silently, on Wrapp's Appease framework. AlwaysBlue swaps the MSI and
# the version for every release; edit anything else in the Wrapp GUI and
# it carries forward to the next version.
#
# Exit codes: msiexec's own. 0, 3010 (restart needed) and 1641 (restart
# started) are success; Intune's "based on return code" restart handling
# reads 3010 and 1641. Anything else fails the install.
########################################################################
param ([string]$PackageOption = "Default") # The calling package or shortcut can pass an option the code below may respond to.

# Script details
$ScriptType = "Install"
$ScriptVersion = "1.0"

$CallScriptPath = $script:MyInvocation.MyCommand.Path # The script path need to be passed to Appease
$CallScriptArguments = [System.Environment]::GetCommandLineArgs() # The arguments need to be passed to Appease
$CallScriptParams = $psboundparameters # The parameters need to be passed to Appease

$Global:Abort = $False # This variable is needed to tell the calling program that an Exit is required

# Run Appease to create operational environment
. $PSScriptRoot\Appease.ps1 # This "dot source" syntax runs all the commands within Appease as if they were contained within this main script.
if ($Global:Abort) {Exit $Global:StatusError} # If Appease code triggered an exit, we need to perform that exit again from this calling script.

trap { Trap-Status "Unexpected error occurred: " $_ } # Trap errors

""
"--------Application-specific code commencing----------"
""
"This script installs $($App.Company) $($App.Name) $($App.DotVersion)"
"Package Option: $PackageOption"

# Extra msiexec properties from the AlwaysBlue policy (Packaging.InstallArgs); none when it is left empty.
$ExtraArgs = "{{InstallArgs}}"
if ($ExtraArgs -like '*{{*') { $ExtraArgs = "" }

$InstallerPath = Join-Path -Path $PackagePath -ChildPath "B\$($App.MSIFile)"
if (-not (Test-Path -LiteralPath $InstallerPath)) { Trap-Status "Installer not found: $InstallerPath" 1603 }

$LogFile = Join-Path -Path $env:TEMP -ChildPath "$($Script.Tag)_msiexec.log"
$Arguments = "/i `"$InstallerPath`" /qn /norestart ALLUSERS=1 /l*v `"$LogFile`" $ExtraArgs".Trim()
"msiexec.exe $Arguments"
$Process = Start-Process -FilePath "msiexec.exe" -ArgumentList $Arguments -Wait -PassThru
$ExitCode = $Process.ExitCode
"msiexec exit code: $ExitCode (log: $LogFile)"
if (@(0, 3010, 1641) -notcontains $ExitCode) { Trap-Status "msiexec failed with exit code $ExitCode; see $LogFile" $ExitCode }

########################################################################
# End of code specific to install
########################################################################
Report-Wrapup

""
"Install complete."
Exit $ExitCode
