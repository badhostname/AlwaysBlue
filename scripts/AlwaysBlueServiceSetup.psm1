<#
    The pure parts of Install-AlwaysBlueService.ps1: where Wrapp is, what alwaysblue.json becomes, which catalog files to
    copy, the folder's access list and the service's security descriptor. Nothing here changes the machine; the script
    does that, each change behind ShouldProcess. Tested by tests\AlwaysBlue.Pipeline.Tests\ServiceSetup.Tests.ps1.
#>

# Well-known SIDs: LocalSystem and the local Administrators group.
$script:SystemSid = "S-1-5-18"
$script:AdministratorsSid = "S-1-5-32-544"

# The service rights the installing user gets, so the GUI can stop the service before an in-app update and start it
# after, without elevation. An ACE in a service's security descriptor uses the generic SDDL right letters, which map onto
# the service-specific access bits:
#   CC  SERVICE_QUERY_CONFIG          (0x0001) read the start type and account (Get-Service, the GUI's status)
#   LC  SERVICE_QUERY_STATUS          (0x0004) running, stopped, pending
#   SW  SERVICE_ENUMERATE_DEPENDENTS  (0x0008) .NET's ServiceController.Stop and Stop-Service list dependents first
#   RP  SERVICE_START                 (0x0010)
#   WP  SERVICE_STOP                  (0x0020)
#   LO  SERVICE_INTERROGATE           (0x0080) ask the service for its current status
#   RC  READ_CONTROL                  read the security descriptor itself
# Not granted: DC (change the configuration), SD (delete), WD/WO (change the permissions or the owner), DT (pause).
$script:ServiceControlRights = "CCLCSWRPWPLORC"

function Find-AlwaysBlueWrapp {
    <#
        .SYNOPSIS
            Returns the first Wrapp.Packager module folder found among the candidates, with Wrapp's Appease and PSADT
            scaffolds when they sit beside it; $null when none holds Wrapp.Packager.psd1.

        .DESCRIPTION
            A candidate may name the Wrapp.Packager folder, its .psd1, the Modules folder, or the install root (the folder
            holding Modules, as %LOCALAPPDATA%\WrappApp\current does). The scaffolds are found the way AlwaysBlue's config
            resolves them (PathsConfig.Resolve): appease-template in the Modules folder or its parent, psadt-template beside
            appease-template or in the Modules folder.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyCollection()]
        [AllowEmptyString()]
        [System.String[]] $Candidate
    )

    foreach ($c in $Candidate) {
        if ([System.String]::IsNullOrWhiteSpace($c)) { continue }
        $path = [System.Environment]::ExpandEnvironmentVariables($c.Trim()).TrimEnd("\", "/")
        if ($path -like "*.psd1") { $path = Split-Path -Path $path -Parent }
        $module = $null
        foreach ($try in @($path, (Join-Path -Path $path -ChildPath "Wrapp.Packager"), (Join-Path -Path (Join-Path -Path $path -ChildPath "Modules") -ChildPath "Wrapp.Packager"))) {
            if (Test-Path -LiteralPath (Join-Path -Path $try -ChildPath "Wrapp.Packager.psd1") -PathType "Leaf") { $module = $try; break }
        }
        if ($null -eq $module) { continue }

        $modulesDir = Split-Path -Path $module -Parent
        $framework = $null
        foreach ($try in @((Join-Path -Path $modulesDir -ChildPath "appease-template"), (Join-Path -Path (Split-Path -Path $modulesDir -Parent) -ChildPath "appease-template"))) {
            if (Test-Path -LiteralPath $try -PathType "Container") { $framework = $try; break }
        }
        $psadt = $null
        $psadtCandidates = @()
        if ($null -ne $framework) { $psadtCandidates += Join-Path -Path (Split-Path -Path $framework -Parent) -ChildPath "psadt-template" }
        $psadtCandidates += Join-Path -Path $modulesDir -ChildPath "psadt-template"
        foreach ($try in $psadtCandidates) {
            if (Test-Path -LiteralPath $try -PathType "Container") { $psadt = $try; break }
        }
        return [PSCustomObject]@{
            ModulePath         = $module
            FrameworkPath      = $framework
            PsadtFrameworkPath = $psadt
        }
    }
    return $null
}

function Test-AlwaysBlueProfilePath {
    <#
        .SYNOPSIS
            True when the path is inside a user profile (under the folder that holds the profiles, C:\Users by default).
    #>
    [OutputType([System.Boolean])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $Path,

        [Parameter(Mandatory = $true)]
        [System.String] $ProfilesRoot
    )

    if ([System.String]::IsNullOrWhiteSpace($Path)) { return $false }
    $root = $ProfilesRoot.TrimEnd("\") + "\"
    $expanded = [System.Environment]::ExpandEnvironmentVariables($Path)
    return $expanded.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)
}

function Merge-AlwaysBlueServiceConfig {
    <#
        .SYNOPSIS
            Points alwaysblue.json's Paths at the machine folder and at the Wrapp found, keeping every other setting.

        .DESCRIPTION
            Sets Paths.DataRoot (<machine>\data), Paths.CatalogPath (<machine>\catalog), Paths.EvergreenAppsPath
            (<machine>\data\Evergreen) and, when Wrapp was found, Paths.WrappPackagerModulePath and the scaffold folders
            found beside it. A setting Wrapp did not provide keeps the file's value. Properties keep their order; new ones
            are added at the end of Paths. Changes the object it is given and returns it.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [System.Management.Automation.PSObject] $Config,

        [Parameter(Mandatory = $true)]
        [System.String] $MachineFolder,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.PSObject] $Wrapp
    )

    $machine = $MachineFolder.TrimEnd("\")
    $pathsProperty = $Config.PSObject.Properties["Paths"]
    if ($null -eq $pathsProperty -or $null -eq $pathsProperty.Value) {
        $Config | Add-Member -NotePropertyName "Paths" -NotePropertyValue ([PSCustomObject]@{}) -Force
    }
    $paths = $Config.Paths
    $wanted = [ordered]@{
        DataRoot          = "$machine\data"
        CatalogPath       = "$machine\catalog"
        EvergreenAppsPath = "$machine\data\Evergreen"
    }
    if ($null -ne $Wrapp) {
        $wanted["WrappPackagerModulePath"] = [System.String]$Wrapp.ModulePath
        if (-not [System.String]::IsNullOrWhiteSpace($Wrapp.FrameworkPath)) { $wanted["WrappFrameworkPath"] = [System.String]$Wrapp.FrameworkPath }
        if (-not [System.String]::IsNullOrWhiteSpace($Wrapp.PsadtFrameworkPath)) { $wanted["WrappPsadtFrameworkPath"] = [System.String]$Wrapp.PsadtFrameworkPath }
    }
    foreach ($key in $wanted.Keys) {
        if ($null -ne $paths.PSObject.Properties[$key]) { $paths.$key = $wanted[$key] }
        else { $paths | Add-Member -NotePropertyName $key -NotePropertyValue $wanted[$key] }
    }
    return $Config
}

function Get-AlwaysBlueServicePathIssue {
    <#
        .SYNOPSIS
            Paths.* values that would mean another folder to the service: they use a per-user variable
            (%LOCALAPPDATA%, %APPDATA%, %USERPROFILE%, %TEMP%, %TMP%, %HOMEPATH%), which LocalSystem expands to its own profile.
    #>
    [OutputType([System.String[]])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [AllowNull()]
        [System.Management.Automation.PSObject] $Paths
    )

    $issues = @()
    if ($null -eq $Paths) { return $issues }
    foreach ($p in $Paths.PSObject.Properties) {
        $value = [System.String]$p.Value
        if ([System.String]::IsNullOrWhiteSpace($value)) { continue }
        if ($value -match "%(LOCALAPPDATA|APPDATA|USERPROFILE|TEMP|TMP|HOMEPATH)%" -or $value.StartsWith("~")) {
            $issues += "Paths.$($p.Name) is '$value', which the service account expands to a folder of its own"
        }
    }
    return $issues
}

function Get-AlwaysBlueCatalogCopyPlan {
    <#
        .SYNOPSIS
            The catalog files to copy into the machine catalog: none when it already holds a policy; else every .json of the
            source (policies and the _ files: _template.json, _icons.json, _crosswalk.json, _metadata.json) it lacks.

        .DESCRIPTION
            A policy is a .json file whose name does not start with an underscore (CatalogStore skips those). An existing file
            is never overwritten. Returns the file names to copy, sorted.
    #>
    [OutputType([System.String[]])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyCollection()]
        [System.String[]] $SourceFile,

        [Parameter(Mandatory = $true)]
        [AllowEmptyCollection()]
        [System.String[]] $TargetFile
    )

    $targetPolicies = @($TargetFile | Where-Object { $_ -like "*.json" -and -not $_.StartsWith("_") })
    if ($targetPolicies.Count -gt 0) { return @() }
    $plan = [System.Collections.Generic.List[System.String]]::new()
    foreach ($name in $SourceFile) {
        if ($name -notlike "*.json") { continue }
        if (@($TargetFile | Where-Object { $_ -ieq $name }).Count -gt 0) { continue }
        if (@($plan | Where-Object { $_ -ieq $name }).Count -gt 0) { continue }
        $plan.Add($name)
    }
    # Ordinal, so the order is the same on every machine (Sort-Object compares by culture).
    $plan.Sort([System.StringComparer]::OrdinalIgnoreCase)
    return $plan.ToArray()
}

function Get-AlwaysBlueServiceCommandLine {
    <#
        .SYNOPSIS
            The service's command line: "<exe>" serve --config "<alwaysblue.json>".
    #>
    [OutputType([System.String])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $BinaryPath,

        [Parameter(Mandatory = $true)]
        [System.String] $ConfigPath
    )

    return ('"{0}" serve --config "{1}"' -f $BinaryPath, $ConfigPath)
}

function Get-AlwaysBlueFolderAclArgument {
    <#
        .SYNOPSIS
            icacls arguments that give the machine folder its own access list: inherited entries removed (C:\ProgramData lets
            every user create files, and policies hold scripts the service runs as LocalSystem), SYSTEM and Administrators
            Full control, each trustee Modify; all inherited by subfolders and files (OI)(CI). /grant:r replaces a trustee's
            earlier grant, so running it again changes nothing.

        .PARAMETER Modify
            SIDs (S-1-5-21-...) or account names (DOMAIN\name) to get Modify.
    #>
    [OutputType([System.String[]])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Path,

        [Parameter(Mandatory = $false)]
        [AllowEmptyCollection()]
        [System.String[]] $Modify = @()
    )

    $arguments = @($Path, "/inheritance:r", "/grant:r", ("*{0}:(OI)(CI)F" -f $script:SystemSid), ("*{0}:(OI)(CI)F" -f $script:AdministratorsSid))
    foreach ($trustee in @($Modify | Where-Object { -not [System.String]::IsNullOrWhiteSpace($_) } | Select-Object -Unique)) {
        if ($trustee -in @($script:SystemSid, $script:AdministratorsSid)) { continue }
        $name = if ($trustee -match "^S-1-\d+(-\d+)+$") { "*$trustee" } else { $trustee }
        $arguments += ("{0}:(OI)(CI)M" -f $name)
    }
    $arguments += "/C"
    $arguments += "/Q"
    return $arguments
}

function Add-AlwaysBlueServiceAce {
    <#
        .SYNOPSIS
            Returns the service's SDDL with an allow ACE for the SID (start, stop and query; see $ServiceControlRights)
            added to its DACL. An allow ACE the SID already had is replaced, so the result is the same on every run. The
            owner, group, DACL flags, other ACEs and the SACL (S:) are kept as they were.
    #>
    [OutputType([System.String])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Sddl,

        [Parameter(Mandatory = $true)]
        [ValidatePattern("^S-1-\d+(-\d+)+$")]
        [System.String] $Sid,

        [Parameter(Mandatory = $false)]
        [ValidatePattern("^[A-Z]+$")]
        [System.String] $Rights = $script:ServiceControlRights
    )

    $text = $Sddl.Trim()
    $m = [System.Text.RegularExpressions.Regex]::Match($text, "^(?<pre>.*?)D:(?<flags>(?:P|AI|AR|NO_ACCESS_CONTROL)*)(?<aces>(?:\([^)]*\))*)(?<post>.*)$")
    if (-not $m.Success -or $text.IndexOf("D:", [System.StringComparison]::Ordinal) -lt 0) {
        throw "The service's security descriptor has no DACL (D:): '$text'"
    }
    $kept = @()
    foreach ($ace in [System.Text.RegularExpressions.Regex]::Matches($m.Groups["aces"].Value, "\([^)]*\)")) {
        $fields = $ace.Value.Trim("(", ")").Split(";")
        $isAllowForSid = $fields.Count -ge 6 -and $fields[0] -eq "A" -and $fields[5] -ieq $Sid
        if (-not $isAllowForSid) { $kept += $ace.Value }
    }
    $kept += "(A;;$Rights;;;$Sid)"
    return ($m.Groups["pre"].Value + "D:" + $m.Groups["flags"].Value + ($kept -join "") + $m.Groups["post"].Value)
}

function Test-AlwaysBlueMachineFolder {
    <#
        .SYNOPSIS
            Reasons the folder must not become AlwaysBlue's machine folder (its access list is replaced): a drive root, or
            a system folder itself (Windows, Program Files, ProgramData, the profiles folder). Empty when it may.
    #>
    [OutputType([System.String[]])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Path,

        [Parameter(Mandatory = $false)]
        [AllowEmptyCollection()]
        [System.String[]] $Protected = @()
    )

    $issues = @()
    # Fully qualified only: "D:" and "D:folder" are rooted but name the current folder on D: (IsPathRooted accepts them).
    if ($Path -notmatch "^[A-Za-z]:\\" -and $Path -notmatch "^\\\\[^\\]+\\[^\\]+") { $issues += "'$Path' is not a full path" ; return $issues }
    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd("\")
    if ($full -match "^[A-Za-z]:$" -or $full -match "^\\\\[^\\]+\\[^\\]+$") { $issues += "'$Path' is the root of a drive or share" }
    foreach ($p in @($Protected | Where-Object { -not [System.String]::IsNullOrWhiteSpace($_) })) {
        if ($full -ieq $p.TrimEnd("\")) { $issues += "'$Path' is a system folder; use a folder of its own inside it" }
    }
    return $issues
}

function Format-AlwaysBlueJson {
    <#
        .SYNOPSIS
            Re-indents JSON text with two spaces and LF line endings (Windows PowerShell's ConvertTo-Json indents
            unevenly), empty objects and arrays as {} and []. Strings are copied as they are, except that the escapes
            Windows PowerShell adds for ' < > & are written as the characters.
    #>
    [OutputType([System.String])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Json
    )

    $sb = [System.Text.StringBuilder]::new()
    $level = 0
    $inString = $false
    $escaped = $false
    $i = 0
    $length = $Json.Length
    while ($i -lt $length) {
        $ch = $Json[$i]
        if ($inString) {
            [void]$sb.Append($ch)
            if ($escaped) { $escaped = $false }
            elseif ($ch -eq [char]"\") { $escaped = $true }
            elseif ($ch -eq [char]'"') { $inString = $false }
            $i++
            continue
        }
        switch ($ch) {
            { $_ -eq [char]'"' } { $inString = $true; [void]$sb.Append($ch); break }
            { $_ -eq [char]"{" -or $_ -eq [char]"[" } {
                $close = if ($ch -eq [char]"{") { [char]"}" } else { [char]"]" }
                $j = $i + 1
                while ($j -lt $length -and [System.Char]::IsWhiteSpace($Json[$j])) { $j++ }
                if ($j -lt $length -and $Json[$j] -eq $close) {
                    [void]$sb.Append($ch).Append($close)
                    $i = $j
                }
                else {
                    $level++
                    [void]$sb.Append($ch).Append("`n").Append("  " * $level)
                }
                break
            }
            { $_ -eq [char]"}" -or $_ -eq [char]"]" } {
                $level--
                [void]$sb.Append("`n").Append("  " * $level).Append($ch)
                break
            }
            { $_ -eq [char]"," } { [void]$sb.Append(",`n").Append("  " * $level); break }
            { $_ -eq [char]":" } { [void]$sb.Append(": "); break }
            { [System.Char]::IsWhiteSpace($_) } { break }
            default { [void]$sb.Append($ch) }
        }
        $i++
    }
    # Windows PowerShell writes ' < > & as ' < > &; they need no escape in JSON. A \u after an escaped
    # backslash (\\u0027) is text, not an escape, so only an odd run of backslashes counts.
    $text = $sb.ToString()
    foreach ($code in @("0027", "003c", "003e", "0026")) {
        $replacement = '${1}' + [System.String][char][System.Convert]::ToInt32($code, 16)
        $text = [System.Text.RegularExpressions.Regex]::Replace($text, "(?<!\\)((?:\\\\)*)\\u$code", $replacement, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    }
    return $text + "`n"
}

Export-ModuleMember -Function "Find-AlwaysBlueWrapp", "Test-AlwaysBlueProfilePath", "Merge-AlwaysBlueServiceConfig", "Get-AlwaysBlueServicePathIssue", `
    "Get-AlwaysBlueCatalogCopyPlan", "Get-AlwaysBlueServiceCommandLine", "Get-AlwaysBlueFolderAclArgument", "Add-AlwaysBlueServiceAce", `
    "Test-AlwaysBlueMachineFolder", "Format-AlwaysBlueJson"
