########################################################################
# UninstallScript - AlwaysBlue built-in template "appease-msi"
#
# Uninstalls exactly the product this bundle installs: msiexec /x on the
# bundle's own MSI (App.MSIFile), so another version or edition of the
# same application is left alone.
#
# Exit codes: msiexec's own. 0, 3010, 1641 and 1605 (not installed) are
# success; anything else fails the uninstall.
########################################################################
param ([string]$PackageOption = "Default")

# Script details
$ScriptType = "Uninstall"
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
"This script uninstalls $($App.Company) $($App.Name) $($App.DotVersion)"

$InstallerPath = Join-Path -Path $PackagePath -ChildPath "B\$($App.MSIFile)"
if (-not (Test-Path -LiteralPath $InstallerPath)) { Trap-Status "Installer not found: $InstallerPath" 1603 }

$LogFile = Join-Path -Path $env:TEMP -ChildPath "$($Script.Tag)_msiexec.log"
$Arguments = "/x `"$InstallerPath`" /qn /norestart /l*v `"$LogFile`""
"msiexec.exe $Arguments"
$Process = Start-Process -FilePath "msiexec.exe" -ArgumentList $Arguments -Wait -PassThru
$ExitCode = $Process.ExitCode
"msiexec exit code: $ExitCode (log: $LogFile)"
if ($ExitCode -eq 1605) { "The product was not installed."; $ExitCode = 0 }
if (@(0, 3010, 1641) -notcontains $ExitCode) { Trap-Status "msiexec failed with exit code $ExitCode; see $LogFile" $ExitCode }

########################################################################
# End of code specific to uninstall
########################################################################
Report-Wrapup

""
"Uninstall complete."
Exit $ExitCode
