########################################################################
# UninstallScript - AlwaysBlue built-in template "appease-exe"
#
# Uninstalls through the application's own uninstall entry, found by its
# display name with Appease's Uninstall-App: an MSI-registered product is
# removed by product code, anything else with its QuietUninstallString or
# its UninstallString plus the policy's uninstall arguments.
#
# The name filter is the policy's Placeholders.UninstallMatch (wildcards
# allowed), else "<Name>*". Uninstall arguments come from
# Placeholders.UninstallArgs, else the entry's own quiet uninstall string.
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
"This script uninstalls $($App.Company) $($App.Name)"

$NameFilter = "{{UninstallMatch}}"
if ($NameFilter -like '*{{*' -or [string]::IsNullOrWhiteSpace($NameFilter)) { $NameFilter = "$($App.Name)*" }
$UninstallArgs = "{{UninstallArgs}}"
if ($UninstallArgs -like '*{{*') { $UninstallArgs = "" }

if ([string]::IsNullOrWhiteSpace($UninstallArgs)) { Uninstall-App $NameFilter }
else { Uninstall-App $NameFilter -Args $UninstallArgs }

########################################################################
# End of code specific to uninstall
########################################################################
Report-Wrapup

""
"Uninstall complete."
