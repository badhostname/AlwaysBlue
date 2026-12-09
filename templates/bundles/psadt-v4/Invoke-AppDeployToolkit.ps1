<#

.SYNOPSIS
PSAppDeployToolkit - AlwaysBlue built-in template "psadt-v4": installs, uninstalls or repairs the one installer AlwaysBlue places in Files\.

.DESCRIPTION
- Install runs the MSI (Start-ADTMsiProcess) or the EXE (Start-ADTProcess) named in Config.json, with the AlwaysBlue policy's
  install arguments (Packaging.InstallArgs: msiexec properties, or the EXE's silent switch).
- Uninstall removes exactly what this bundle installs: the bundle's own MSI, or the EXE's uninstall entry found by name.
- Repair re-runs the MSI in repair mode or the EXE installer.
- Exit codes are the installer's own, passed back by the toolkit: 0 is success, 1641 and 3010 ask for a restart (Intune's
  "based on return code"), 1605 on uninstall means not installed. Anything else fails the deployment with that code.

AlwaysBlue swaps the installer and the version for every release (the double-brace placeholders below, filled the way
the Wrapp GUI fills them); edit anything else in the Wrapp GUI's Scripts tab and it carries forward to the next version.

.PARAMETER DeploymentType
The type of deployment to perform.

.PARAMETER DeployMode
Specifies whether the installation should be run in Interactive (shows dialogs), Silent (no dialogs), NonInteractive (dialogs without prompts) mode, or Auto (shows dialogs if a user is logged on, device is not in the OOBE, and there's no running apps to close).

.PARAMETER SuppressRebootPassThru
Suppresses the 3010 return code (requires restart) from being passed back to the parent process (e.g. SCCM) if detected from an installation. If 3010 is passed back to SCCM, a reboot prompt will be triggered.

.PARAMETER TerminalServerMode
Changes to "user install mode" and back to "user execute mode" for installing/uninstalling applications for Remote Desktop Session Hosts/Citrix servers.

.PARAMETER DisableLogging
Disables logging to file for the script.

.EXAMPLE
Invoke-AppDeployToolkit.exe -DeploymentType Install -DeployMode Silent

.EXAMPLE
powershell.exe -File Invoke-AppDeployToolkit.ps1 -DeploymentType Uninstall -DeployMode Silent

.NOTES
Toolkit Exit Code Ranges:
- 60000 - 68999: Reserved for built-in exit codes in Invoke-AppDeployToolkit.ps1, and Invoke-AppDeployToolkit.exe
- 69000 - 69999: Recommended for user customized exit codes in Invoke-AppDeployToolkit.ps1
- 70000 - 79999: Recommended for user customized exit codes in PSAppDeployToolkit.Extensions module.

.LINK
https://psappdeploytoolkit.com

#>

[CmdletBinding()]
param
(
    # Default is 'Install'.
    [Parameter(Mandatory = $false)]
    [ValidateSet('Install', 'Uninstall', 'Repair')]
    [System.String]$DeploymentType,

    # Default is 'Auto'. Don't hard-code this unless required.
    [Parameter(Mandatory = $false)]
    [ValidateSet('Auto', 'Interactive', 'NonInteractive', 'Silent')]
    [System.String]$DeployMode,

    [Parameter(Mandatory = $false)]
    [System.Management.Automation.SwitchParameter]$SuppressRebootPassThru,

    [Parameter(Mandatory = $false)]
    [System.Management.Automation.SwitchParameter]$TerminalServerMode,

    [Parameter(Mandatory = $false)]
    [System.Management.Automation.SwitchParameter]$DisableLogging
)


##================================================
## MARK: Variables
##================================================

# AppName is set, so the toolkit's Zero-Config MSI mode stays off: the install below names the installer itself.
$adtSession = @{
    # App variables (AlwaysBlue fills these for every release).
    AppVendor = '{{Company}}'
    AppName = '{{Name}}'
    AppVersion = '{{DotVersion}}'
    AppArch = ''
    AppLang = '{{Language}}'
    AppRevision = '01'
    AppSuccessExitCodes = @(0)
    AppRebootExitCodes = @(1641, 3010)
    AppProcessesToClose = @()  # Example: @('excel', @{ Name = 'winword'; Description = 'Microsoft Word' })
    AppScriptVersion = '1.0.0'
    AppScriptDate = '{{Date}}'
    AppScriptAuthor = 'AlwaysBlue'
    RequireAdmin = $true

    # Install Titles (Only set here to override defaults set by the toolkit).
    InstallName = ''
    InstallTitle = ''

    # Script variables.
    DeployAppScriptFriendlyName = $MyInvocation.MyCommand.Name
    DeployAppScriptParameters = $PSBoundParameters
    DeployAppScriptVersion = '4.1.8'
}

# The installer in Files\ (AlwaysBlue sets one of the two) and the policy's arguments. A value left as a literal
# placeholder (a bundle filled outside AlwaysBlue) counts as empty.
$abMsiFile = '{{MSIFile}}'
$abExeFile = '{{EXEFile}}'
$abInstallArgs = '{{InstallArgs}}'
$abUninstallMatch = '{{UninstallMatch}}'  # Display name (wildcards allowed) of the EXE's uninstall entry; empty = "<AppName>*"
$abUninstallArgs = '{{UninstallArgs}}'    # Arguments for the EXE's uninstaller; empty = its quiet uninstall string as registered
foreach ($abName in @('abMsiFile', 'abExeFile', 'abInstallArgs', 'abUninstallMatch', 'abUninstallArgs'))
{
    if ((Get-Variable -Name $abName -ValueOnly) -like '*{{*') { Set-Variable -Name $abName -Value '' }
}

function Install-ADTDeployment
{
    [CmdletBinding()]
    param
    (
    )

    ##================================================
    ## MARK: Pre-Install
    ##================================================
    $adtSession.InstallPhase = "Pre-$($adtSession.DeploymentType)"

    ## Show Welcome Message, close processes if specified, verify there is enough disk space to complete the install, and persist the prompt.
    $saiwParams = @{
        CheckDiskSpace = $true
        PersistPrompt = $true
    }
    if ($adtSession.AppProcessesToClose.Count -gt 0)
    {
        $saiwParams.Add('CloseProcesses', $adtSession.AppProcessesToClose)
    }
    Show-ADTInstallationWelcome @saiwParams

    ## Show Progress Message (with the default message).
    Show-ADTInstallationProgress

    ## <Perform Pre-Installation tasks here>


    ##================================================
    ## MARK: Install
    ##================================================
    $adtSession.InstallPhase = $adtSession.DeploymentType

    if ($abMsiFile)
    {
        ## The MSI from Files\ (a bare file name resolves there), silently, with the policy's extra msiexec properties.
        $msiParams = @{ Action = 'Install'; FilePath = $abMsiFile }
        if ($abInstallArgs) { $msiParams.Add('AdditionalArgumentList', $abInstallArgs) }
        Start-ADTMsiProcess @msiParams
    }
    elseif ($abExeFile)
    {
        ## The EXE from Files\ with the policy's silent switch (an EXE run without one may wait for a click).
        if (!$abInstallArgs) { Write-ADTLogEntry -Message "No install arguments for $abExeFile; the installer may not run silently." -Severity 2 }
        $exeParams = @{ FilePath = "$($adtSession.DirFiles)\$abExeFile" }
        if ($abInstallArgs) { $exeParams.Add('ArgumentList', $abInstallArgs) }
        Start-ADTProcess @exeParams
    }
    else
    {
        throw "No installer is named in this bundle: AlwaysBlue sets App.MSIFile or App.EXEFile when it fills it."
    }

    ## <Perform Installation tasks here>


    ##================================================
    ## MARK: Post-Install
    ##================================================
    $adtSession.InstallPhase = "Post-$($adtSession.DeploymentType)"

    ## <Perform Post-Installation tasks here>
}

function Uninstall-ADTDeployment
{
    [CmdletBinding()]
    param
    (
    )

    ##================================================
    ## MARK: Pre-Uninstall
    ##================================================
    $adtSession.InstallPhase = "Pre-$($adtSession.DeploymentType)"

    ## If there are processes to close, show Welcome Message with a 60 second countdown before automatically closing.
    if ($adtSession.AppProcessesToClose.Count -gt 0)
    {
        Show-ADTInstallationWelcome -CloseProcesses $adtSession.AppProcessesToClose -CloseProcessesCountdown 60
    }

    ## Show Progress Message (with the default message).
    Show-ADTInstallationProgress

    ## <Perform Pre-Uninstallation tasks here>


    ##================================================
    ## MARK: Uninstall
    ##================================================
    $adtSession.InstallPhase = $adtSession.DeploymentType

    if ($abMsiFile)
    {
        ## Exactly the product this bundle installs (its own MSI); 1605 = not installed, which is fine.
        $msiParams = @{ Action = 'Uninstall'; FilePath = $abMsiFile; SuccessExitCodes = @(0, 1605) }
        if ($abUninstallArgs) { $msiParams.Add('AdditionalArgumentList', $abUninstallArgs) }
        Start-ADTMsiProcess @msiParams
    }
    else
    {
        ## The EXE's uninstall entry, found by display name; nothing registered means nothing to do.
        $abMatch = if ($abUninstallMatch) { $abUninstallMatch } else { "$($adtSession.AppName)*" }
        $uninstallParams = @{ Name = $abMatch; NameMatch = 'Wildcard'; ApplicationType = 'EXE' }
        if ($abUninstallArgs) { $uninstallParams.Add('ArgumentList', $abUninstallArgs) }
        if (Get-ADTApplication -Name $abMatch -NameMatch 'Wildcard' -ApplicationType 'EXE')
        {
            Uninstall-ADTApplication @uninstallParams
        }
        else
        {
            Write-ADTLogEntry -Message "No installed application matches '$abMatch'; nothing to uninstall." -Severity 2
        }
    }

    ## <Perform Uninstallation tasks here>


    ##================================================
    ## MARK: Post-Uninstallation
    ##================================================
    $adtSession.InstallPhase = "Post-$($adtSession.DeploymentType)"

    ## <Perform Post-Uninstallation tasks here>
}

function Repair-ADTDeployment
{
    [CmdletBinding()]
    param
    (
    )

    ##================================================
    ## MARK: Pre-Repair
    ##================================================
    $adtSession.InstallPhase = "Pre-$($adtSession.DeploymentType)"

    ## If there are processes to close, show Welcome Message with a 60 second countdown before automatically closing.
    if ($adtSession.AppProcessesToClose.Count -gt 0)
    {
        Show-ADTInstallationWelcome -CloseProcesses $adtSession.AppProcessesToClose -CloseProcessesCountdown 60
    }

    ## Show Progress Message (with the default message).
    Show-ADTInstallationProgress

    ## <Perform Pre-Repair tasks here>


    ##================================================
    ## MARK: Repair
    ##================================================
    $adtSession.InstallPhase = $adtSession.DeploymentType

    if ($abMsiFile)
    {
        $msiParams = @{ Action = 'Repair'; FilePath = $abMsiFile }
        if ($abInstallArgs) { $msiParams.Add('AdditionalArgumentList', $abInstallArgs) }
        Start-ADTMsiProcess @msiParams
    }
    elseif ($abExeFile)
    {
        ## An EXE has no repair mode of its own: run the installer again.
        $exeParams = @{ FilePath = "$($adtSession.DirFiles)\$abExeFile" }
        if ($abInstallArgs) { $exeParams.Add('ArgumentList', $abInstallArgs) }
        Start-ADTProcess @exeParams
    }

    ## <Perform Repair tasks here>


    ##================================================
    ## MARK: Post-Repair
    ##================================================
    $adtSession.InstallPhase = "Post-$($adtSession.DeploymentType)"

    ## <Perform Post-Repair tasks here>
}


##================================================
## MARK: Initialization
##================================================

# Set strict error handling across entire operation.
$ErrorActionPreference = [System.Management.Automation.ActionPreference]::Stop
$ProgressPreference = [System.Management.Automation.ActionPreference]::SilentlyContinue
Set-StrictMode -Version 1

# Import the module and instantiate a new session.
try
{
    # Import the module locally if available, otherwise try to find it from PSModulePath.
    if (Test-Path -LiteralPath "$PSScriptRoot\PSAppDeployToolkit\PSAppDeployToolkit.psd1" -PathType Leaf)
    {
        Get-ChildItem -LiteralPath "$PSScriptRoot\PSAppDeployToolkit" -Recurse -File | Unblock-File -ErrorAction Ignore
        Import-Module -FullyQualifiedName @{ ModuleName = "$PSScriptRoot\PSAppDeployToolkit\PSAppDeployToolkit.psd1"; Guid = '8c3c366b-8606-4576-9f2d-4051144f7ca2'; ModuleVersion = '4.1.8' } -Force
    }
    else
    {
        Import-Module -FullyQualifiedName @{ ModuleName = 'PSAppDeployToolkit'; Guid = '8c3c366b-8606-4576-9f2d-4051144f7ca2'; ModuleVersion = '4.1.8' } -Force
    }

    # Open a new deployment session, replacing $adtSession with a DeploymentSession.
    $iadtParams = Get-ADTBoundParametersAndDefaultValues -Invocation $MyInvocation
    $adtSession = Remove-ADTHashtableNullOrEmptyValues -Hashtable $adtSession
    $adtSession = Open-ADTSession @adtSession @iadtParams -PassThru
}
catch
{
    $Host.UI.WriteErrorLine((Out-String -InputObject $_ -Width ([System.Int32]::MaxValue)))
    exit 60008
}


##================================================
## MARK: Invocation
##================================================

# Commence the actual deployment operation.
try
{
    # Import any found extensions before proceeding with the deployment.
    Get-ChildItem -LiteralPath $PSScriptRoot -Directory | & {
        process
        {
            if ($_.Name -match 'PSAppDeployToolkit\..+$')
            {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | Unblock-File -ErrorAction Ignore
                Import-Module -Name $_.FullName -Force
            }
        }
    }

    # Invoke the deployment and close out the session.
    & "$($adtSession.DeploymentType)-ADTDeployment"
    Close-ADTSession
}
catch
{
    # An unhandled error has been caught. A failed installer already set its exit code on the session (the toolkit records
    # it before throwing), so Close-ADTSession passes the vendor's code back; 60001 is used only when there is none.
    $mainErrorMessage = "An unhandled error within [$($MyInvocation.MyCommand.Name)] has occurred.`n$(Resolve-ADTErrorRecord -ErrorRecord $_)"
    Write-ADTLogEntry -Message $mainErrorMessage -Severity 3
    Close-ADTSession -ExitCode 60001
}
