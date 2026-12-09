function New-AlwaysBlueCatalogEntry {
    <#
        .SYNOPSIS
            Writes catalog\<Name>.json from the template with a new AlwaysBlueId, so onboarding an app is one line.

        .DESCRIPTION
            Name must match ^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$ and equals the file name. App defaults to Name; for -Provider WinGet
            it is the case-sensitive Package ID, and Integrity.Sha256 becomes Required because winget lists a hash for every
            installer. For -Provider Chocolatey it is the Package ID (googlechrome, 7zip.install); the download is read from the
            package's install script, so keep Signature check Required. For -Provider Store it is the Store product ID (9WZDNCRFJ3PZ):
            packaging is turned off, since Intune installs a Store app from the Store. Existing files are kept unless -Force. Everything else (schedule, integrity, Prepare steps, publish targets) keeps the template's defaults
            and is edited afterwards, in the GUI or by hand.

        .EXAMPLE
            New-AlwaysBlueCatalogEntry -Name GoogleChrome -DisplayName "Google Chrome" -Company Google -Select @{ Channel='Extended'; Architecture='x64'; Type='zip' } -CatalogPath .\catalog

        .EXAMPLE
            New-AlwaysBlueCatalogEntry -Name 7zip -Provider WinGet -App 7zip.7zip -Company "Igor Pavlov" -Select @{ Architecture='x64'; Type='msi' } -CatalogPath .\catalog
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [ValidatePattern("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")]
        [System.String] $Name,

        [Parameter(Mandatory = $true)]
        [System.String] $CatalogPath,

        [Parameter(Mandatory = $false)]
        [System.String] $DisplayName,

        [Parameter(Mandatory = $false)]
        [System.String] $Company = "",

        [Parameter(Mandatory = $false)]
        [ValidateSet("Evergreen", "AlwaysBlue", "WinGet", "Chocolatey", "Store")]
        [System.String] $Provider = "Evergreen",

        [Parameter(Mandatory = $false)]
        [System.String] $App,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Select,

        # Conditions beyond Select's "is" (Property, Op, Value or Values), as Select-AlwaysBlueCandidate -Where reads them.
        [Parameter(Mandatory = $false)]
        [System.Object[]] $Where,

        [Parameter(Mandatory = $false)]
        [System.String] $TemplateBundle,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Enabled,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Force
    )

    $templatePath = Join-Path -Path (Join-Path -Path $script:ModuleRoot -ChildPath "Templates") -ChildPath "CatalogEntry.json"
    $entry = Get-Content -LiteralPath $templatePath -Raw -Encoding "UTF8" | ConvertFrom-Json
    if (-not (Test-Path -LiteralPath $CatalogPath)) { New-Item -ItemType "Directory" -Path $CatalogPath -Force | Out-Null }
    $target = Join-Path -Path $CatalogPath -ChildPath "$Name.json"
    if ((Test-Path -LiteralPath $target) -and -not $Force) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4001" -Message "Catalog entry already exists: $target (use -Force)" -Category "ResourceExists"))
    }

    $entry.Name = $Name
    $entry.DisplayName = if ([System.String]::IsNullOrWhiteSpace($DisplayName)) { $Name } else { $DisplayName }
    $entry.Company = $Company
    $entry.AlwaysBlueId = [System.Guid]::NewGuid().ToString()
    $entry.Enabled = [System.Boolean]$Enabled
    $entry.Comment = ""
    $entry.Source.Provider = $Provider
    $entry.Source.App = if ([System.String]::IsNullOrWhiteSpace($App)) { $Name } else { $App }
    if ($Provider -eq "WinGet") { $entry.Integrity.Sha256 = "Required" }
    if ($Provider -eq "Store") {
        # One app, one object: no download to choose, so no filter, and nothing to package.
        $entry.Packaging.Enabled = $false
        $entry.Source.App = $entry.Source.App.ToUpperInvariant()
        $entry.Source.Select = [PSCustomObject]@{}
    }
    if ($null -ne $Select) {
        $sel = [PSCustomObject]@{}
        foreach ($k in $Select.Keys) { $sel | Add-Member -MemberType "NoteProperty" -Name ([System.String]$k) -Value $Select[$k] }
        $entry.Source.Select = $sel
    }
    $conditions = @($Where | Where-Object { $null -ne $_ } | ForEach-Object {
            $c = [ordered]@{ Property = [System.String](Get-AlwaysBlueConditionField $_ "Property"); Op = [System.String](Get-AlwaysBlueConditionField $_ "Op") }
            $value = Get-AlwaysBlueConditionField $_ "Value"
            if ($null -ne $value) { $c.Value = [System.String]$value }
            $values = @(Get-AlwaysBlueConditionField $_ "Values" | Where-Object { $null -ne $_ } | ForEach-Object { [System.String]$_ })
            if ($values.Count -gt 0) { $c.Values = $values }
            [PSCustomObject]$c
        })
    if ($conditions.Count -gt 0) { $entry.Source | Add-Member -MemberType "NoteProperty" -Name "Where" -Value $conditions -Force }
    # No bundle yet: discover and download only. Packaging switches on once a
    # template bundle is named (the editor or -TemplateBundle).
    if ([System.String]::IsNullOrWhiteSpace($TemplateBundle)) { $entry.Packaging.Enabled = $false }
    else { $entry.Packaging.TemplateBundle = $TemplateBundle }
    $entry.Packaging.Prepare.Steps = @()
    # A schedule set now never fires a Daily or Weekly slot that already passed today.
    $configured = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", [System.Globalization.CultureInfo]::InvariantCulture)
    if ($entry.Schedule.PSObject.Properties["ConfiguredAt"]) { $entry.Schedule.ConfiguredAt = $configured }
    else { $entry.Schedule | Add-Member -MemberType "NoteProperty" -Name "ConfiguredAt" -Value $configured }
    Write-AlwaysBlueJsonFile -Path $target -InputObject $entry
    Write-AlwaysBlueLog -Message "Catalog entry written: $target"
    $target
}
