function New-AlwaysBlueTemplateBundle {
    <#
        .SYNOPSIS
            Builds a Wrapp bundle from one of AlwaysBlue's built-in templates (templates\bundles\<Template>), ready to be filled for a release.

        .DESCRIPTION
            Wrapp has no whole-bundle templates: a new bundle is an empty Config.json plus the framework's scripts, copied from Wrapp's
            appease-template folder (and, for PSADT, its psadt-template scaffold). A built-in template is the same, prepared once: its
            folder holds template.json (what it is), Script\Config.json with {{placeholders}} and its own scripts (Script\InstallScript.ps1
            and UninstallScript.ps1 for Appease, Invoke-AppDeployToolkit.ps1 at the root for PSADT). The framework engine itself is NOT
            copied into AlwaysBlue; it comes from the Wrapp installation every time, so a bundle always carries the framework the Wrapp in use ships.

            template.json: Framework (Appease, the default, or PSADT); FrameworkFiles, the framework's own files the template does not carry:
            for Appease, files copied from -FrameworkPath into Script\ (Appease.ps1, DetectScript.ps1); for PSADT, files and folders copied
            from -PsadtFrameworkPath into the bundle root (Invoke-AppDeployToolkit.exe, PSAppDeployToolkit, Assets, Config, Strings, ...),
            the way the Wrapp GUI lays a PSADT bundle out; ScriptFiles, scripts every framework takes from -FrameworkPath into Script\
            (a PSADT bundle's DetectScript.ps1, which Wrapp shares between the frameworks).

            Creates <Destination>\Script, B (Files for PSADT) and Shortcuts, copies the template's files, then the framework files the
            template does not provide itself. Returns one AlwaysBlue.Result: BundlePath, Template, Framework, Installer, DefaultDetection.
            An unknown template or a missing framework file is AB4005.

        .PARAMETER TemplatesPath
            The folder holding the templates (AlwaysBlue's templates\bundles).

        .PARAMETER FrameworkPath
            Wrapp's Appease framework scaffold (wrapp\modules\appease-template, or <Wrapp install>\appease-template).

        .PARAMETER PsadtFrameworkPath
            Wrapp's PSADT scaffold (wrapp\modules\psadt-template, or <Wrapp install>\psadt-template). Needed for a PSADT template only.

        .EXAMPLE
            New-AlwaysBlueTemplateBundle -Template appease-msi -TemplatesPath .\templates\bundles -FrameworkPath C:\Users\me\wrapp\modules\appease-template -Destination $env:TEMP\seed

        .EXAMPLE
            New-AlwaysBlueTemplateBundle -Template psadt-v4 -TemplatesPath .\templates\bundles -FrameworkPath C:\wrapp\modules\appease-template -PsadtFrameworkPath C:\wrapp\modules\psadt-template -Destination $env:TEMP\seed
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Template,

        [Parameter(Mandatory = $true)]
        [System.String] $TemplatesPath,

        [Parameter(Mandatory = $true)]
        [System.String] $FrameworkPath,

        [Parameter(Mandatory = $false)]
        [System.String] $PsadtFrameworkPath,

        [Parameter(Mandatory = $true)]
        [System.String] $Destination
    )

    function Stop-Template ([System.String] $Message) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4005" -Message $Message -Category "ObjectNotFound" -TargetObject $Template))
    }
    function Get-List ($Object, $Name) {
        if ($null -eq $Object) { return @() }
        $p = $Object.PSObject.Properties[$Name]
        if ($null -eq $p -or $null -eq $p.Value) { return @() }
        return @($p.Value | Where-Object { -not [System.String]::IsNullOrWhiteSpace($_) } | ForEach-Object { [System.String]$_ })
    }

    $root = Join-Path -Path $TemplatesPath -ChildPath $Template
    $manifestPath = Join-Path -Path $root -ChildPath "template.json"
    if (-not (Test-Path -LiteralPath $manifestPath -PathType "Leaf")) {
        $known = @(Get-ChildItem -LiteralPath $TemplatesPath -Directory -ErrorAction "SilentlyContinue" | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName "template.json") } | ForEach-Object { $_.Name })
        Stop-Template "Built-in template '$Template' not found in $TemplatesPath$(if ($known.Count) { " (there are: $($known -join ', '))" })"
    }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding "UTF8" | ConvertFrom-Json
    if (-not (Test-Path -LiteralPath (Join-Path -Path $root -ChildPath "Script\Config.json") -PathType "Leaf")) { Stop-Template "Built-in template '$Template' has no Script\Config.json" }

    $framework = if ($manifest.Framework) { [System.String]$manifest.Framework } else { "Appease" }
    $isPsadt = [System.String]::Equals($framework, "PSADT", [System.StringComparison]::OrdinalIgnoreCase)
    $binary = if ($isPsadt) { "Files" } else { "B" }
    $frameworkFiles = @(Get-List $manifest "FrameworkFiles")
    $scriptFiles = @(Get-List $manifest "ScriptFiles")
    if ($isPsadt -and $frameworkFiles.Count -gt 0) {
        if ([System.String]::IsNullOrWhiteSpace($PsadtFrameworkPath) -or -not (Test-Path -LiteralPath $PsadtFrameworkPath -PathType "Container")) {
            Stop-Template "Built-in template '$Template' needs Wrapp's PSADT scaffold: set Paths.WrappPsadtFrameworkPath to Wrapp's psadt-template folder$(if ($PsadtFrameworkPath) { " ($PsadtFrameworkPath was not found)" })"
        }
    }

    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
    foreach ($dir in @("Script", $binary, "Shortcuts")) { New-Item -ItemType "Directory" -Path (Join-Path -Path $Destination -ChildPath $dir) -Force | Out-Null }

    # The template's own files (everything but its manifest), then the framework files it does not carry itself.
    foreach ($item in Get-ChildItem -LiteralPath $root -Recurse -File) {
        if ($item.FullName -eq (Get-Item -LiteralPath $manifestPath).FullName) { continue }
        $relative = $item.FullName.Substring($root.TrimEnd("\").Length + 1)
        $target = Join-Path -Path $Destination -ChildPath $relative
        New-Item -ItemType "Directory" -Path (Split-Path -Path $target -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $item.FullName -Destination $target -Force
    }
    foreach ($file in $scriptFiles) {
        $target = Join-Path -Path (Join-Path -Path $Destination -ChildPath "Script") -ChildPath $file
        if (Test-Path -LiteralPath $target) { continue }
        $source = Join-Path -Path $FrameworkPath -ChildPath $file
        if (-not (Test-Path -LiteralPath $source -PathType "Leaf")) { Stop-Template "Wrapp framework file $file not found in $FrameworkPath (set Paths.WrappFrameworkPath to Wrapp's appease-template folder)" }
        Copy-Item -LiteralPath $source -Destination $target -Force
    }
    if ($isPsadt) {
        # Wrapp's PSADT layout: the toolkit and its folders sit at the bundle root beside Invoke-AppDeployToolkit.ps1; the template's own file wins.
        foreach ($entry in $frameworkFiles) {
            $target = Join-Path -Path $Destination -ChildPath $entry
            if (Test-Path -LiteralPath $target) { continue }
            $source = Join-Path -Path $PsadtFrameworkPath -ChildPath $entry
            if (Test-Path -LiteralPath $source -PathType "Container") {
                Copy-Item -LiteralPath $source -Destination $target -Recurse -Force
            }
            elseif (Test-Path -LiteralPath $source -PathType "Leaf") {
                Copy-Item -LiteralPath $source -Destination $target -Force
            }
            else { Stop-Template "Wrapp PSADT scaffold item $entry not found in $PsadtFrameworkPath (set Paths.WrappPsadtFrameworkPath to Wrapp's psadt-template folder)" }
        }
    }
    else {
        foreach ($file in $frameworkFiles) {
            $target = Join-Path -Path (Join-Path -Path $Destination -ChildPath "Script") -ChildPath $file
            if (Test-Path -LiteralPath $target) { continue }
            $source = Join-Path -Path $FrameworkPath -ChildPath $file
            if (-not (Test-Path -LiteralPath $source -PathType "Leaf")) { Stop-Template "Wrapp framework file $file not found in $FrameworkPath (set Paths.WrappFrameworkPath to Wrapp's $($framework.ToLowerInvariant())-template folder)" }
            Copy-Item -LiteralPath $source -Destination $target -Force
        }
    }
    Get-ChildItem -LiteralPath $Destination -Recurse -File -Force | ForEach-Object { $_.Attributes = "Normal" }

    Write-AlwaysBlueLog -Message "Template: built '$Template' ($framework) at $Destination"
    New-AlwaysBlueResult -Status "Succeeded" -Detail "built-in template $Template at $Destination" -Properties @{
        BundlePath       = $Destination
        Template         = $Template
        Framework        = $framework
        Installer        = [System.String]$manifest.Installer
        DefaultDetection = $(if ($manifest.DefaultDetection) { [System.String]$manifest.DefaultDetection } else { $null })
    }
}
