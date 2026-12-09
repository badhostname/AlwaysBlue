function New-AlwaysBlueApp {
    <#
        .SYNOPSIS
            Generates a working app function (Apps\Get-<Name>.ps1) and manifest (Manifests\<Name>.json) from a pattern template.
            Templates live in the module's Templates folder (<Pattern>.ps1.template and <Pattern>.json.template); the tokens
            {{Name}}, {{Application}}, {{Source}}, {{Repository}}, {{RepositoryEncoded}}, {{Uri}}, {{MatchFileTypes}},
            {{MatchVersion}}, {{Fragile}} and {{Date}} are replaced by simple string replacement.
            The generated function is parsed and the catalog is checked with Find-AlwaysBlueApp before returning.

        .EXAMPLE
            New-AlwaysBlueApp -Name "PowerShellGitHub" -Pattern "GitHubRelease" -Application "PowerShell" -Repository "PowerShell/PowerShell" -MatchFileTypes "\.msi$"

        .EXAMPLE
            New-AlwaysBlueApp -Name "HRApp" -Pattern "FileDrop" -Application "HR App" -Uri "\\server\drop\HRApp" -MatchFileTypes "\.msi$"

        .EXAMPLE
            Get-AlwaysBlueAppPattern | Format-Table -Property Pattern, Description, Required
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $true)]
    param (
        [Parameter(Mandatory = $true, Position = 0, HelpMessage = "Name of the app function: Get-<Name> and Manifests\<Name>.json.")]
        [ValidateNotNullOrEmpty()]
        [System.String] $Name,

        [Parameter(Mandatory = $true, Position = 1, HelpMessage = "Pattern to generate from. List them with Get-AlwaysBlueAppPattern.")]
        [ValidateSet("GitHubRelease", "GitLabRelease", "SourceForge", "StaticUrl", "StaticUrlStamped", "UpdateApi", "FileDrop")]
        [System.String] $Pattern,

        [Parameter(Mandatory = $true, Position = 2, HelpMessage = "Display name of the application, written to the manifest's Name.")]
        [ValidateNotNullOrEmpty()]
        [System.String] $Application,

        [Parameter(Mandatory = $false, HelpMessage = "Vendor URL written to the manifest's Source. Derived from Repository or Uri when omitted.")]
        [System.String] $Source,

        [Parameter(Mandatory = $false, HelpMessage = "GitHubRelease: owner/name. GitLabRelease: group/project or project ID. SourceForge: project name.")]
        [System.String] $Repository,

        [Parameter(Mandatory = $false, HelpMessage = "StaticUrl: the evergreen download link. UpdateApi: the JSON/XML feed URL. FileDrop: the folder to scan.")]
        [System.String] $Uri,

        [Parameter(Mandatory = $false, HelpMessage = "Regex that selects the files to return, e.g. '\.msi$'.")]
        [System.String] $MatchFileTypes,

        [Parameter(Mandatory = $false, HelpMessage = "Regex with one capture group that extracts the version, e.g. '(\d+(\.\d+){1,4}).*'.")]
        [System.String] $MatchVersion,

        [Parameter(Mandatory = $false, HelpMessage = "Folder that holds the Apps and Manifests folders. Defaults to Get-AlwaysBlueAppsPath.")]
        [ValidateNotNullOrEmpty()]
        [System.String] $Path = (Get-AlwaysBlueAppsPath),

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Fragile,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Force
    )

    #region Validate the name and the pattern-specific parameters
    if ($Name -notmatch "^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$") {
        throw [System.ArgumentException]::New("Name '$Name' is invalid. Use letters, digits, '.', '_' or '-', start with a letter or digit, and 128 characters at most.")
    }
    if ($Application -match "#>") {
        throw [System.ArgumentException]::New("Application must not contain '#>'.")
    }

    $Definition = Get-AlwaysBlueAppPattern -Pattern $Pattern
    foreach ($Required in @("Repository", "Uri")) {
        if ($Definition.Required -contains $Required -and [System.String]::IsNullOrWhiteSpace((Get-Variable -Name $Required -ValueOnly))) {
            $Help = $Definition."$($Required)Help"
            throw [System.ArgumentException]::New("Pattern '$Pattern' requires -$Required. $Help")
        }
    }

    $RepositoryEncoded = ""
    switch ($Pattern) {
        "GitHubRelease" {
            if ($Repository -notmatch "^[A-Za-z0-9][A-Za-z0-9._-]*/[A-Za-z0-9][A-Za-z0-9._-]*$") {
                throw [System.ArgumentException]::New("Repository '$Repository' is invalid. $($Definition.RepositoryHelp)")
            }
            $DefaultSource = "https://github.com/$Repository"
        }
        "GitLabRelease" {
            if ($Repository -notmatch "^(\d+|[A-Za-z0-9][A-Za-z0-9._-]*(/[A-Za-z0-9][A-Za-z0-9._-]*)+)$") {
                throw [System.ArgumentException]::New("Repository '$Repository' is invalid. $($Definition.RepositoryHelp)")
            }
            # The GitLab API takes the numeric project ID or the URL-encoded project path
            $RepositoryEncoded = if ($Repository -match "^\d+$") { $Repository } else { [System.Uri]::EscapeDataString($Repository) }
            $DefaultSource = if ($Repository -match "^\d+$") { "https://gitlab.com/projects/$Repository" } else { "https://gitlab.com/$Repository" }
        }
        "SourceForge" {
            if ($Repository -notmatch "^[A-Za-z0-9][A-Za-z0-9._-]*$") {
                throw [System.ArgumentException]::New("Repository '$Repository' is invalid. $($Definition.RepositoryHelp)")
            }
            $DefaultSource = "https://sourceforge.net/projects/$Repository/"
        }
        "FileDrop" {
            $DefaultSource = "file:///"
        }
        default {
            # StaticUrl and UpdateApi: the vendor site is the scheme and host of the URL
            $Parsed = $null
            if (-not [System.Uri]::TryCreate($Uri, [System.UriKind]::Absolute, [ref]$Parsed) -or $Parsed.Scheme -notmatch "^https?$") {
                throw [System.ArgumentException]::New("Uri '$Uri' is not an absolute http(s) URL. $($Definition.UriHelp)")
            }
            $DefaultSource = "$($Parsed.Scheme)://$($Parsed.Host)/"
        }
    }

    if ([System.String]::IsNullOrWhiteSpace($Source)) {
        $Source = $DefaultSource
    }
    if ([System.String]::IsNullOrWhiteSpace($MatchFileTypes)) {
        $MatchFileTypes = $Definition.DefaultMatchFileTypes
    }
    if ([System.String]::IsNullOrWhiteSpace($MatchVersion)) {
        $MatchVersion = $Definition.DefaultMatchVersion
    }
    foreach ($Regex in @($MatchFileTypes, $MatchVersion)) {
        if (-not [System.String]::IsNullOrWhiteSpace($Regex)) {
            try {
                $null = [RegEx]::New($Regex)
            }
            catch {
                throw [System.ArgumentException]::New("'$Regex' is not a valid regular expression: $($_.Exception.Message)")
            }
        }
    }
    #endregion

    #region Resolve paths: the apps path, the target files and the templates
    if (-not (Test-Path -Path $Path -PathType "Container")) {
        throw [System.IO.DirectoryNotFoundException]::New("Path not found: $Path.")
    }
    $Path = (Resolve-Path -Path $Path).Path
    $AppsFolder = Join-Path -Path $Path -ChildPath "Apps"
    $ManifestsFolder = Join-Path -Path $Path -ChildPath "Manifests"
    $FunctionPath = Join-Path -Path $AppsFolder -ChildPath "Get-$Name.ps1"
    $ManifestPath = Join-Path -Path $ManifestsFolder -ChildPath "$Name.json"

    $ModuleBase = $MyInvocation.MyCommand.Module.ModuleBase
    if ([System.String]::IsNullOrEmpty($ModuleBase)) {
        $ModuleBase = if ($MyInvocation.MyCommand.Module) { $MyInvocation.MyCommand.Module.ModuleBase } else { Split-Path -Path $PSScriptRoot -Parent }
    }
    $TemplateFolder = Join-Path -Path $ModuleBase -ChildPath "Templates"
    $FunctionTemplate = Join-Path -Path $TemplateFolder -ChildPath "$Pattern.ps1.template"
    $ManifestTemplate = Join-Path -Path $TemplateFolder -ChildPath "$Pattern.json.template"
    foreach ($Template in @($FunctionTemplate, $ManifestTemplate)) {
        if (-not (Test-Path -Path $Template -PathType "Leaf")) {
            throw [System.IO.FileNotFoundException]::New("Template not found: $Template.")
        }
    }
    Write-Verbose -Message "$($MyInvocation.MyCommand): templates: $FunctionTemplate, $ManifestTemplate."
    #endregion

    #region Refuse to clobber an existing function unless -Force
    $Conflicts = @()
    $Existing = Get-Command -Name "Get-$Name" -ErrorAction "SilentlyContinue" | Select-Object -First 1
    if ($null -ne $Existing) {
        $File = $null
        if ($Existing.CommandType -eq "Function") {
            $File = $Existing.ScriptBlock.File
        }
        # The module loads its own files as one script block, so its functions carry no file; app functions
        # (Apps\Get-X.ps1) are dot-sourced from theirs. Loaded file by file (ALWAYSBLUE_MODULE_FILES), the folder tells.
        $OwnFunction = $Existing.CommandType -eq "Function" -and [System.String]::IsNullOrEmpty($File) -and $Existing.ModuleName -eq "AlwaysBlue.Apps"
        foreach ($Folder in @("Public", "Private", "Shared")) {
            if (-not [System.String]::IsNullOrEmpty($File) -and $File.StartsWith((Join-Path -Path $ModuleBase -ChildPath $Folder), [System.StringComparison]::OrdinalIgnoreCase)) {
                $OwnFunction = $true
            }
        }
        if ($OwnFunction) {
            throw [System.InvalidOperationException]::New("'Get-$Name' is a function of the AlwaysBlue.Apps module$(if ($File) { " ($File)" }). Choose another name.")
        }
        $Conflicts += "'Get-$Name' is already a $($Existing.CommandType.ToString().ToLower()) in this session$(if ($File) { " ($File)" })"
    }
    if (Test-Path -Path $FunctionPath -PathType "Leaf") {
        $Conflicts += "'$FunctionPath' exists"
    }
    if (Test-Path -Path $ManifestPath -PathType "Leaf") {
        $Conflicts += "'$ManifestPath' exists"
    }
    if ($Conflicts.Count -gt 0) {
        if ($Force) {
            Write-Verbose -Message "$($MyInvocation.MyCommand): overwriting: $($Conflicts -join '; ')."
        }
        else {
            throw [System.InvalidOperationException]::New("$($Conflicts -join '; '). Use -Force to overwrite.")
        }
    }
    #endregion

    #region Render the templates
    $Tokens = [Ordered] @{
        "{{Name}}"              = $Name
        "{{Application}}"       = $Application
        "{{Source}}"            = $Source
        "{{Repository}}"        = $Repository
        "{{RepositoryEncoded}}" = $RepositoryEncoded
        "{{Uri}}"               = $Uri
        "{{MatchFileTypes}}"    = $MatchFileTypes
        "{{MatchVersion}}"      = $MatchVersion
        "{{Fragile}}"           = $Fragile.IsPresent.ToString().ToLower()
        "{{Date}}"              = (Get-Date).ToString("yyyy-MM-dd")
    }
    $Render = {
        param ($TemplatePath, $Json)
        $Text = [System.IO.File]::ReadAllText($TemplatePath) -replace "`r`n", "`n"
        foreach ($Token in $Tokens.GetEnumerator()) {
            $Value = "$($Token.Value)"
            if ($Json -and $Token.Key -ne "{{Fragile}}") {
                # Escape the value for a JSON string
                $Value = $Value.Replace("\", "\\").Replace('"', '\"')
            }
            $Text = $Text.Replace($Token.Key, $Value)
        }
        $Leftover = [RegEx]::Matches($Text, "\{\{[A-Za-z]+\}\}") | Select-Object -ExpandProperty "Value" -Unique
        if ($null -ne $Leftover) {
            throw "Template '$TemplatePath' has unknown tokens: $($Leftover -join ', ')."
        }
        if (-not $Text.EndsWith("`n")) { $Text += "`n" }
        return $Text
    }
    $FunctionText = & $Render -TemplatePath $FunctionTemplate -Json $false
    $ManifestText = & $Render -TemplatePath $ManifestTemplate -Json $true
    #endregion

    #region Write both files with LF line endings and UTF-8 without BOM
    if (-not $PSCmdlet.ShouldProcess("$FunctionPath, $ManifestPath", "Generate app function and manifest ($Pattern)")) {
        return
    }
    foreach ($Folder in @($AppsFolder, $ManifestsFolder)) {
        if (-not (Test-Path -Path $Folder -PathType "Container")) {
            Write-Verbose -Message "$($MyInvocation.MyCommand): create: $Folder."
            New-Item -Path $Folder -ItemType "Directory" -Force -ErrorAction "Stop" | Out-Null
        }
    }
    $Utf8NoBom = [System.Text.UTF8Encoding]::New($false)
    [System.IO.File]::WriteAllText($FunctionPath, $FunctionText, $Utf8NoBom)
    [System.IO.File]::WriteAllText($ManifestPath, $ManifestText, $Utf8NoBom)
    Write-Verbose -Message "$($MyInvocation.MyCommand): wrote: $FunctionPath."
    Write-Verbose -Message "$($MyInvocation.MyCommand): wrote: $ManifestPath."
    #endregion

    #region Verify: the function parses and defines Get-<Name>, the manifest is JSON, and Find-AlwaysBlueApp lists the app
    try {
        $ParseTokens = $null
        $ParseErrors = $null
        $Ast = [System.Management.Automation.Language.Parser]::ParseFile($FunctionPath, [ref]$ParseTokens, [ref]$ParseErrors)
        if ($null -ne $ParseErrors -and $ParseErrors.Count -gt 0) {
            $Messages = ($ParseErrors | ForEach-Object { "line $($_.Extent.StartLineNumber): $($_.Message)" }) -join "; "
            throw "Generated function '$FunctionPath' does not parse: $Messages"
        }
        $Functions = @($Ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true))
        if ($Functions.Count -ne 1 -or $Functions[0].Name -ne "Get-$Name") {
            throw "Generated function '$FunctionPath' must define exactly one function named 'Get-$Name'."
        }
        $null = Get-Content -Path $ManifestPath -Raw -ErrorAction "Stop" | ConvertFrom-Json -ErrorAction "Stop"

        # Find-AlwaysBlueApp reads the active apps path, so point it at -Path while checking
        $PreviousAppsPath = $env:ALWAYSBLUE_APPS_PATH
        try {
            if ((Get-AlwaysBlueAppsPath) -ne $Path) {
                $env:ALWAYSBLUE_APPS_PATH = $Path
            }
            $Found = @(Find-AlwaysBlueApp -Name "^$([RegEx]::Escape($Name))\.json$" -ErrorAction "Stop" -WarningAction "SilentlyContinue" | Where-Object { $_.Name -eq $Name })
        }
        finally {
            if ($null -ne $PreviousAppsPath) { $env:ALWAYSBLUE_APPS_PATH = $PreviousAppsPath } else { Remove-Item -Path "Env:ALWAYSBLUE_APPS_PATH" -ErrorAction "SilentlyContinue" }
        }
        if ($Found.Count -ne 1) {
            throw "Find-AlwaysBlueApp -Name '$Name' does not list the generated app under: $Path."
        }
    }
    catch {
        Remove-Item -Path $FunctionPath, $ManifestPath -Force -ErrorAction "SilentlyContinue"
        throw $_
    }
    if ((Get-AlwaysBlueAppsPath) -ne $Path) {
        Write-Warning -Message "$($MyInvocation.MyCommand): '$Path' is not the active apps path. Set `$env:ALWAYSBLUE_APPS_PATH = '$Path' to use Get-AlwaysBlueApp -Name '$Name'."
    }
    #endregion

    $PSObject = [PSCustomObject] @{
        Name         = $Name
        FunctionPath = $FunctionPath
        ManifestPath = $ManifestPath
        Pattern      = $Pattern
    }
    Write-Output -InputObject $PSObject
}
