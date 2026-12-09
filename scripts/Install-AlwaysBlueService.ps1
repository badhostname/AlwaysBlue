<#
    .SYNOPSIS
        Sets up (or repairs, or removes) the AlwaysBlue Windows service: `AlwaysBlueService.exe serve`, which looks for due
        apps every Scheduling.TickEvery (a minute by default) and runs them.

    .DESCRIPTION
        Run from an elevated Windows PowerShell, from the install folder's scripts folder
        (%LOCALAPPDATA%\AlwaysBlueApp\current\scripts). One run does everything; running it again repairs it (after an
        update, or when a path moved) and changes only what differs. Runbook: docs\runbooks\install-the-service.md.

          1. The machine folder (-MachineFolder, C:\ProgramData\AlwaysBlue) with data\, data\Evergreen\ and catalog\. Its
             access list is its own: SYSTEM and Administrators Full control, the installing user (and -ServiceAccount)
             Modify, so the GUI the technician runs shares the state, catalog and config with the service. Nothing is
             inherited from C:\ProgramData, which lets every user create files: a policy can hold a script the service
             runs as LocalSystem.
          2. alwaysblue.json in the machine folder: -ConfigPath's file (the machine's old one is kept as .bak), else the
             one already there, else the shipped alwaysblue.example.json. Paths.DataRoot, CatalogPath and
             EvergreenAppsPath are pointed at the machine folder, Paths.WrappPackagerModulePath (and the Appease and PSADT
             scaffolds beside it) at the Wrapp found; every other setting is kept.
             Wrapp is looked for in: -WrappPath; %LOCALAPPDATA%\WrappApp\current\Modules\Wrapp.Packager (the installing
             user's per-user install); C:\Program Files\WrappApp\current\Modules\Wrapp.Packager;
             C:\Program Files\WrappApp\Modules\Wrapp.Packager.
          3. The catalog: when the machine catalog holds no policy, -CatalogSource's .json files (a technician's catalog,
             with its _media folder), else the shipped catalog-seed (_template.json, _icons.json). Never overwrites a file.
          4. The service AlwaysBlue: "<BinaryPath>" serve --config "<machine>\alwaysblue.json", automatic start,
             LocalSystem unless -ServiceAccount, restarted after a crash. The installing user may start, stop and query
             it without elevation (the GUI stops it before an in-app update and starts it after). An existing service is
             updated, never removed.
          5. The Event Log AlwaysBlue (Applications and Services Logs > AlwaysBlue) and its source.

        -WhatIf shows every change and makes none (no elevation needed for it).

        The service runs AlwaysBlueService.exe and the modules from the install folder, which is in the installing
        user's profile: that user can change what runs as LocalSystem, and can edit policies whose scripts the service
        runs. Only set it up for a technician who is trusted as an administrator of this machine.

    .PARAMETER BinaryPath
        AlwaysBlueService.exe. Default: the one in the folder above this script (the install folder).

    .PARAMETER MachineFolder
        Where the service keeps alwaysblue.json, data\ and catalog\. Default: C:\ProgramData\AlwaysBlue.

    .PARAMETER ConfigPath
        An alwaysblue.json to start from (a technician's own). Copied into the machine folder, its Paths then changed.

    .PARAMETER CatalogSource
        A catalog folder to copy when the machine catalog has no policy yet (a technician's catalog). Default: the
        install folder's catalog-seed.

    .PARAMETER WrappPath
        Where Wrapp is: its Wrapp.Packager folder, its Modules folder or its install folder. Default: searched.

    .PARAMETER ServiceAccount
        DOMAIN\gmsa$ (no password), DOMAIN\user (prompts for the password), or empty for LocalSystem.

    .PARAMETER GrantUser
        The account that gets Modify on the machine folder and the right to start and stop the service. Default: the
        account running this script.

    .PARAMETER Start
        Start the service at the end (restart it when it was running).

    .EXAMPLE
        .\Install-AlwaysBlueService.ps1 -WhatIf

    .EXAMPLE
        .\Install-AlwaysBlueService.ps1 -CatalogSource C:\Users\me\AlwaysBlue\catalog -Start

    .EXAMPLE
        .\Install-AlwaysBlueService.ps1 -Uninstall
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSAvoidUsingWriteHost", "", Justification = "An interactive setup script: its report is for the technician's console.")]
[CmdletBinding(SupportsShouldProcess = $true, DefaultParameterSetName = "Install")]
param (
    [Parameter(Mandatory = $false, ParameterSetName = "Install")]
    [System.String] $BinaryPath,

    [Parameter(Mandatory = $false, ParameterSetName = "Install")]
    [System.String] $MachineFolder,

    [Parameter(Mandatory = $false, ParameterSetName = "Install")]
    [System.String] $ConfigPath,

    [Parameter(Mandatory = $false, ParameterSetName = "Install")]
    [System.String] $CatalogSource,

    [Parameter(Mandatory = $false, ParameterSetName = "Install")]
    [System.String] $WrappPath,

    [Parameter(Mandatory = $false, ParameterSetName = "Install")]
    [System.String] $ServiceAccount,

    [Parameter(Mandatory = $false, ParameterSetName = "Install")]
    [System.String] $GrantUser,

    [Parameter(Mandatory = $false, ParameterSetName = "Install")]
    [System.Management.Automation.SwitchParameter] $Start,

    [Parameter(Mandatory = $true, ParameterSetName = "Uninstall")]
    [System.Management.Automation.SwitchParameter] $Uninstall,

    [Parameter(Mandatory = $false)]
    [System.String] $Name = "AlwaysBlue"
)

$ErrorActionPreference = "Stop"
Import-Module -Name (Join-Path -Path $PSScriptRoot -ChildPath "AlwaysBlueServiceSetup.psm1") -Force
$installFolder = Split-Path -Path $PSScriptRoot -Parent
$isAdmin = ([System.Security.Principal.WindowsPrincipal][System.Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin -and -not $WhatIfPreference) { throw "Run this from an elevated PowerShell (Run as administrator), or with -WhatIf to see what it would do." }

if ($Uninstall) {
    $svc = Get-Service -Name $Name -ErrorAction "SilentlyContinue"
    if ($null -eq $svc) { Write-Host "No service named $Name."; return }
    if ($PSCmdlet.ShouldProcess($Name, "Stop and remove the service")) {
        if ($svc.Status -ne "Stopped") { Stop-Service -Name $Name -Force }
        & sc.exe delete $Name | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "sc.exe delete $Name failed (exit code $LASTEXITCODE)." }
        Write-Host "Removed $Name. The machine folder (config, catalog, data, logs) and the event log are left in place."
    }
    return
}

# ---------------------------------------------------------------------------------------------------------------------
# What to set up
# ---------------------------------------------------------------------------------------------------------------------
if ([System.String]::IsNullOrWhiteSpace($BinaryPath)) { $BinaryPath = Join-Path -Path $installFolder -ChildPath "AlwaysBlueService.exe" }
$BinaryPath = [System.IO.Path]::GetFullPath($BinaryPath)
if (-not (Test-Path -LiteralPath $BinaryPath -PathType "Leaf")) {
    $text = "AlwaysBlueService.exe not found at $BinaryPath. Run the script from the install folder's scripts folder, or give -BinaryPath."
    if ($WhatIfPreference) { Write-Warning $text } else { throw $text }
}
if ([System.String]::IsNullOrWhiteSpace($MachineFolder)) { $MachineFolder = Join-Path -Path $env:ProgramData -ChildPath "AlwaysBlue" }
$MachineFolder = [System.IO.Path]::GetFullPath($MachineFolder).TrimEnd("\")
$protected = @($env:SystemRoot, $env:ProgramData, $env:ProgramFiles, ${env:ProgramFiles(x86)}, (Split-Path -Path $env:USERPROFILE -Parent))
$folderIssues = @(Test-AlwaysBlueMachineFolder -Path $MachineFolder -Protected $protected)
if ($folderIssues.Count -gt 0) { throw ("-MachineFolder cannot be used: " + ($folderIssues -join "; ")) }
$dataFolder = Join-Path -Path $MachineFolder -ChildPath "data"
$catalogFolder = Join-Path -Path $MachineFolder -ChildPath "catalog"
$evergreenFolder = Join-Path -Path $dataFolder -ChildPath "Evergreen"
$machineConfig = Join-Path -Path $MachineFolder -ChildPath "alwaysblue.json"
$profilesRoot = Split-Path -Path $env:USERPROFILE -Parent
$utf8 = [System.Text.UTF8Encoding]::new($false)

# Who gets Modify on the folder and may start and stop the service.
if ([System.String]::IsNullOrWhiteSpace($GrantUser)) {
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $userName = $identity.Name
    $userSid = $identity.User.Value
}
else {
    $userName = $GrantUser
    $userSid = ([System.Security.Principal.NTAccount]::new($GrantUser)).Translate([System.Security.Principal.SecurityIdentifier]).Value
}
$isLocalSystem = [System.String]::IsNullOrWhiteSpace($ServiceAccount) -or $ServiceAccount -in @("LocalSystem", ".\LocalSystem", "NT AUTHORITY\SYSTEM")
$serviceAccountName = if ($isLocalSystem) { "LocalSystem" } else { $ServiceAccount }

Write-Host "AlwaysBlue service setup$(if ($WhatIfPreference) { ' (WhatIf: nothing is changed)' })"
Write-Host "  Service binary : $BinaryPath"
Write-Host "  Machine folder : $MachineFolder"
Write-Host "  Runs as        : $serviceAccountName"
Write-Host "  Granted to     : $userName ($userSid)"
Write-Host ""

# ---------------------------------------------------------------------------------------------------------------------
# 1. The machine folder and its access list
# ---------------------------------------------------------------------------------------------------------------------
foreach ($folder in @($MachineFolder, $dataFolder, $evergreenFolder, $catalogFolder)) {
    if (-not (Test-Path -LiteralPath $folder -PathType "Container") -and $PSCmdlet.ShouldProcess($folder, "Create folder")) {
        New-Item -ItemType "Directory" -Path $folder -Force | Out-Null
    }
}
$modify = @($userSid)
if (-not $isLocalSystem) { $modify += $ServiceAccount }
$aclArguments = @(Get-AlwaysBlueFolderAclArgument -Path $MachineFolder -Modify $modify)
if ($PSCmdlet.ShouldProcess($MachineFolder, "Set the access list: SYSTEM and Administrators Full control, $(($modify | ForEach-Object { if ($_ -eq $userSid) { $userName } else { $_ } }) -join ', ') Modify; nothing inherited (icacls $($aclArguments -join ' '))")) {
    & icacls.exe @aclArguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls failed on $MachineFolder (exit code $LASTEXITCODE)." }
}

# ---------------------------------------------------------------------------------------------------------------------
# 2. alwaysblue.json
# ---------------------------------------------------------------------------------------------------------------------
$example = Join-Path -Path $installFolder -ChildPath "alwaysblue.example.json"
$configSource = $null
if (-not [System.String]::IsNullOrWhiteSpace($ConfigPath)) {
    if (-not (Test-Path -LiteralPath $ConfigPath -PathType "Leaf")) { throw "-ConfigPath: no file at $ConfigPath." }
    $configSource = [System.IO.Path]::GetFullPath($ConfigPath)
}
elseif (Test-Path -LiteralPath $machineConfig -PathType "Leaf") { $configSource = $machineConfig }
elseif (Test-Path -LiteralPath $example -PathType "Leaf") { $configSource = $example }
else { throw "No alwaysblue.json to start from: give -ConfigPath, or put alwaysblue.example.json in $installFolder." }

if ($configSource -ine $machineConfig -and (Test-Path -LiteralPath $machineConfig -PathType "Leaf")) {
    $backup = "$machineConfig.$((Get-Date).ToString('yyyyMMdd-HHmmss')).bak"
    if ($PSCmdlet.ShouldProcess($machineConfig, "Keep the current file as $backup before replacing it with $configSource")) {
        Copy-Item -LiteralPath $machineConfig -Destination $backup
    }
}

$wrappCandidates = @($WrappPath,
    (Join-Path -Path $env:LOCALAPPDATA -ChildPath "WrappApp\current\Modules\Wrapp.Packager"),
    (Join-Path -Path $env:ProgramFiles -ChildPath "WrappApp\current\Modules\Wrapp.Packager"),
    (Join-Path -Path $env:ProgramFiles -ChildPath "WrappApp\Modules\Wrapp.Packager"))
if (-not [System.String]::IsNullOrWhiteSpace($WrappPath) -and $null -eq (Find-AlwaysBlueWrapp -Candidate @($WrappPath))) {
    Write-Warning "-WrappPath: no Wrapp.Packager.psd1 in $WrappPath, its Wrapp.Packager or Modules\Wrapp.Packager folder; looking in the usual places instead."
}
$wrapp = Find-AlwaysBlueWrapp -Candidate $wrappCandidates

$configText = [System.IO.File]::ReadAllText($configSource)
$config = $configText | ConvertFrom-Json
$config = Merge-AlwaysBlueServiceConfig -Config $config -MachineFolder $MachineFolder -Wrapp $wrapp
$newText = Format-AlwaysBlueJson -Json ($config | ConvertTo-Json -Depth 32)
$currentText = if (Test-Path -LiteralPath $machineConfig -PathType "Leaf") { [System.IO.File]::ReadAllText($machineConfig) } else { $null }
if ($newText -cne $currentText) {
    if ($PSCmdlet.ShouldProcess($machineConfig, "Write alwaysblue.json from $configSource with the machine's Paths")) {
        [System.IO.File]::WriteAllText($machineConfig, $newText, $utf8)
    }
}
else { Write-Host "alwaysblue.json is already up to date." }
Write-Host "Paths in $machineConfig$(if ($WhatIfPreference) { ' (as they would be)' }):"
foreach ($p in $config.Paths.PSObject.Properties) { if ($null -ne $p.Value) { Write-Host ("  {0,-24} {1}" -f $p.Name, $p.Value) } }
foreach ($issue in @(Get-AlwaysBlueServicePathIssue -Paths $config.Paths)) { Write-Warning "$issue. Use a full path the service can reach." }
if ($null -ne $config.Features -and $config.Features.Publish -eq $true) {
    Write-Warning "Features.Publish is on in $machineConfig. The service publishes unattended: every tenant must sign in with ClientCert, ClientSecret or ManagedIdentity (AlwaysBlueService health says which cannot)."
}

# ---------------------------------------------------------------------------------------------------------------------
# 3. The catalog
# ---------------------------------------------------------------------------------------------------------------------
if ([System.String]::IsNullOrWhiteSpace($CatalogSource)) { $CatalogSource = Join-Path -Path $installFolder -ChildPath "catalog-seed" }
$targetFiles = @(if (Test-Path -LiteralPath $catalogFolder) { Get-ChildItem -LiteralPath $catalogFolder -Filter "*.json" -File | ForEach-Object { $_.Name } })
if (Test-Path -LiteralPath $CatalogSource -PathType "Container") {
    $sourceFiles = @(Get-ChildItem -LiteralPath $CatalogSource -Filter "*.json" -File | ForEach-Object { $_.Name })
    $plan = @(Get-AlwaysBlueCatalogCopyPlan -SourceFile $sourceFiles -TargetFile $targetFiles)
    $targetPolicies = @($targetFiles | Where-Object { -not $_.StartsWith("_") })
    if ($targetPolicies.Count -gt 0) { Write-Host "The catalog already has $($targetPolicies.Count) policies; nothing copied into it." }
    if ($plan.Count -gt 0 -and $PSCmdlet.ShouldProcess($catalogFolder, "Copy $($plan.Count) file(s) from $CatalogSource ($(($plan | Select-Object -First 6) -join ', ')$(if ($plan.Count -gt 6) { ', ...' }))")) {
        foreach ($file in $plan) { Copy-Item -LiteralPath (Join-Path -Path $CatalogSource -ChildPath $file) -Destination (Join-Path -Path $catalogFolder -ChildPath $file) }
    }
    # Icons set by hand (_metadata.json names files under _media): copied with the policies, never over a file.
    $media = Join-Path -Path $CatalogSource -ChildPath "_media"
    if ($plan.Count -gt 0 -and (Test-Path -LiteralPath $media -PathType "Container")) {
        $mediaTarget = Join-Path -Path $catalogFolder -ChildPath "_media"
        $mediaFiles = @(Get-ChildItem -LiteralPath $media -File | Where-Object { -not (Test-Path -LiteralPath (Join-Path -Path $mediaTarget -ChildPath $_.Name)) })
        if ($mediaFiles.Count -gt 0 -and $PSCmdlet.ShouldProcess($mediaTarget, "Copy $($mediaFiles.Count) icon file(s) from $media")) {
            if (-not (Test-Path -LiteralPath $mediaTarget)) { New-Item -ItemType "Directory" -Path $mediaTarget | Out-Null }
            foreach ($f in $mediaFiles) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path -Path $mediaTarget -ChildPath $f.Name) }
        }
    }
}
elseif ($targetFiles.Count -eq 0) {
    Write-Warning "No catalog to copy from ($CatalogSource is not a folder). Add policies in the GUI's Apps view, or copy a catalog into $catalogFolder."
}

# ---------------------------------------------------------------------------------------------------------------------
# 4. The service
# ---------------------------------------------------------------------------------------------------------------------
$commandLine = Get-AlwaysBlueServiceCommandLine -BinaryPath $BinaryPath -ConfigPath $machineConfig
$description = "Checks for new software versions on each app's schedule, downloads, verifies, packages and (when allowed) publishes them to Intune."
# A user account (not LocalSystem, not a gMSA ending in $) needs its password whenever the account is set.
$needsPassword = -not $isLocalSystem -and -not $ServiceAccount.EndsWith('$')
$credential = $null
$existing = Get-Service -Name $Name -ErrorAction "SilentlyContinue"
$wasRunning = $null -ne $existing -and $existing.Status -eq "Running"
if ($null -eq $existing) {
    if ($PSCmdlet.ShouldProcess($Name, "Create the service: $commandLine, automatic start, $serviceAccountName")) {
        if ($needsPassword) { $credential = Get-Credential -UserName $ServiceAccount -Message "Password for the AlwaysBlue service account" }
        $params = @{ Name = $Name; BinaryPathName = $commandLine; DisplayName = "AlwaysBlue"; StartupType = "Automatic"; Description = $description }
        if ($null -ne $credential) { $params["Credential"] = $credential }
        New-Service @params | Out-Null
        if (-not $isLocalSystem -and $null -eq $credential) {
            & sc.exe config $Name obj= $ServiceAccount | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "sc.exe config $Name obj= $ServiceAccount failed (exit code $LASTEXITCODE)." }
        }
    }
}
else {
    # Win32_Service.Change takes the command line as one value: no native-argument quoting to get wrong.
    $wmi = Get-CimInstance -ClassName "Win32_Service" -Filter "Name='$Name'"
    $change = @{}
    if ($wmi.PathName -cne $commandLine) { $change["PathName"] = $commandLine }
    if ($wmi.StartMode -ne "Auto") { $change["StartMode"] = "Automatic" }
    $currentAccount = ([System.String]$wmi.StartName) -replace "^\.\\", ""
    if ($currentAccount -ine $serviceAccountName) { $change["StartName"] = $serviceAccountName }
    if ($change.Count -eq 0) { Write-Host "The service $Name is already set up as $commandLine." }
    elseif ($PSCmdlet.ShouldProcess($Name, "Update the service: $(($change.Keys | ForEach-Object { "$_ = $($change[$_])" }) -join '; ')")) {
        if ($change.ContainsKey("StartName")) {
            if ($needsPassword) { $credential = Get-Credential -UserName $ServiceAccount -Message "Password for the AlwaysBlue service account" }
            $change["StartPassword"] = if ($null -ne $credential) { $credential.GetNetworkCredential().Password } else { "" }
        }
        $result = Invoke-CimMethod -InputObject $wmi -MethodName "Change" -Arguments $change
        if ($result.ReturnValue -ne 0) { throw "Win32_Service.Change on $Name returned $($result.ReturnValue)." }
    }
}

if ($PSCmdlet.ShouldProcess($Name, "Restart after a crash: after 1 minute, twice, then stay stopped; the count resets daily")) {
    & sc.exe failure $Name reset= 86400 actions= restart/60000/restart/60000// | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sc.exe failure $Name failed (exit code $LASTEXITCODE)." }
}

# Start, stop and query for the installing user, so the GUI can stop the service for an in-app update and start it after.
$currentSddl = $null
if ($null -ne (Get-Service -Name $Name -ErrorAction "SilentlyContinue")) {
    $currentSddl = ((& sc.exe sdshow $Name) | Where-Object { $_.Trim() }) -join ""
    if ($LASTEXITCODE -ne 0) { throw "sc.exe sdshow $Name failed (exit code $LASTEXITCODE)." }
}
if ($null -ne $currentSddl) {
    $newSddl = Add-AlwaysBlueServiceAce -Sddl $currentSddl -Sid $userSid
    if ($newSddl -ceq $currentSddl.Trim()) { Write-Host "$userName may already start, stop and query $Name." }
    elseif ($PSCmdlet.ShouldProcess($Name, "Let $userName start, stop and query the service (sc.exe sdset $Name $newSddl)")) {
        & sc.exe sdset $Name $newSddl | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "sc.exe sdset $Name failed (exit code $LASTEXITCODE)." }
    }
}
else {
    [void]$PSCmdlet.ShouldProcess($Name, "Let $userName start, stop and query the service (an allow ACE for $userSid added to its DACL with sc.exe sdset, once the service exists)")
}

# ---------------------------------------------------------------------------------------------------------------------
# 5. The Event Log
# ---------------------------------------------------------------------------------------------------------------------
# AlwaysBlue's own log (Event Viewer > Applications and Services Logs > AlwaysBlue) when Logging.EventLog is true:
# run boundaries, warnings and errors with one event id per outcome and error class (docs/runbooks/watch-the-event-log.md).
# A source registered earlier in the Application log is moved; the Application log keeps its old entries.
$sourceExists = $false
$sourceLog = $null
try {
    $sourceExists = [System.Diagnostics.EventLog]::SourceExists("AlwaysBlue")
    if ($sourceExists) { $sourceLog = [System.Diagnostics.EventLog]::LogNameFromSourceName("AlwaysBlue", ".") }
}
catch {
    # Without elevation (WhatIf) the Security log cannot be searched: assume it is not there yet.
    $sourceExists = $false
}
if ($sourceExists -and $sourceLog -ne "AlwaysBlue" -and $PSCmdlet.ShouldProcess("AlwaysBlue", "Move the event source from the $sourceLog log to its own")) {
    [System.Diagnostics.EventLog]::DeleteEventSource("AlwaysBlue")
    $sourceExists = $false
}
if (-not $sourceExists -and $PSCmdlet.ShouldProcess("AlwaysBlue", "Register the event log AlwaysBlue and its source")) {
    [System.Diagnostics.EventLog]::CreateEventSource("AlwaysBlue", "AlwaysBlue")
}

if ($Start) {
    $verb = if ($wasRunning) { "Restart" } else { "Start" }
    if ($PSCmdlet.ShouldProcess($Name, "$verb the service")) {
        if ($wasRunning) { Restart-Service -Name $Name } else { Start-Service -Name $Name }
    }
}

# ---------------------------------------------------------------------------------------------------------------------
# What was set up, and what next
# ---------------------------------------------------------------------------------------------------------------------
Write-Host ""
Write-Host "Config : $machineConfig"
if ($null -eq $wrapp) {
    Write-Warning ("No Wrapp found (looked in: " + (($wrappCandidates | Where-Object { $_ }) -join "; ") + "). " +
        "Discovery and downloads work, but Prepare, Package and Publish need Wrapp: install it (or give -WrappPath) and run this script again.")
}
else {
    Write-Host "Wrapp  : $($wrapp.ModulePath)"
    if ($null -eq $wrapp.FrameworkPath) { Write-Warning "No appease-template beside Wrapp.Packager: built-in templates cannot build bundles until Paths.WrappFrameworkPath names it." }
    if (Test-AlwaysBlueProfilePath -Path $wrapp.ModulePath -ProfilesRoot $profilesRoot) {
        Write-Host "         This is a per-user Wrapp in a profile. The service can read it, and it changes whenever that"
        Write-Host "         technician updates Wrapp. A per-machine Wrapp (C:\Program Files\WrappApp) does not."
    }
}
if (-not $isLocalSystem) {
    Write-Host "Account: $ServiceAccount needs read access to $installFolder$(if ($null -ne $wrapp) { " and $($wrapp.ModulePath)" }), internet access, and for publishing each ClientCert tenant's certificate in LocalMachine\My."
}
Write-Host ""
Write-Host "Next:"
Write-Host "  1. Check it:   & `"$BinaryPath`" health --config `"$machineConfig`""
Write-Host "  2. Start it:   Start-Service $Name"
Write-Host "  3. Watch it:   the GUI's Activity view; logs in $(Join-Path -Path $dataFolder -ChildPath 'Logs');"
Write-Host "                 Event Viewer > Applications and Services Logs > AlwaysBlue (with Logging.EventLog true)."
if ($wasRunning -and -not $Start) { Write-Host "  The service was running: Restart-Service $Name to use the new settings." }
