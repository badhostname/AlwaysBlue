function Test-AlwaysBlueBundle {
    <#
        .SYNOPSIS
            Inspects a Wrapp bundle: its framework and binary folder, Config.json, which placeholders are still literal, and AlwaysBlue's marker.

        .DESCRIPTION
            A template bundle authored in the Wrapp GUI must keep at least {{Version}} or {{DotVersion}} literal to be fillable per release;
            IsFillable says so. Text files scanned: Script\*.ps1, Script\Config.json, Invoke-AppDeployToolkit.ps1.
            StaleVersions lists names and tags that carry a version other than the bundle's own: the upgrade never changes them.

        .EXAMPLE
            (Test-AlwaysBlueBundle -Path \\fileserver\bundles\Google\Chrome\template).AllPlaceholders
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Path
    )

    $configPath = Join-Path -Path (Join-Path -Path $Path -ChildPath "Script") -ChildPath "Config.json"
    $isBundle = Test-Path -LiteralPath $configPath -PathType "Leaf"
    $config = $null
    if ($isBundle) { $config = Get-AlwaysBlueBundleConfig -Bundle $Path }
    $binaryFolder = Get-AlwaysBlueBinaryFolder -Config $config
    $framework = if ($binaryFolder -eq "Files") { "PSADT" } else { "Appease" }

    $files = [System.Collections.Generic.List[System.Object]]::new()
    $scriptDir = Join-Path -Path $Path -ChildPath "Script"
    $candidates = @()
    if (Test-Path -LiteralPath $scriptDir -PathType "Container") {
        $candidates += @(Get-ChildItem -LiteralPath $scriptDir -Filter "*.ps1" -File | Select-Object -ExpandProperty "FullName")
        if ($isBundle) { $candidates += $configPath }
    }
    $psadt = Join-Path -Path $Path -ChildPath "Invoke-AppDeployToolkit.ps1"
    if (Test-Path -LiteralPath $psadt -PathType "Leaf") { $candidates += $psadt }

    $all = [System.Collections.Generic.List[System.String]]::new()
    foreach ($file in $candidates) {
        $text = Get-Content -LiteralPath $file -Raw -ErrorAction "SilentlyContinue"
        if ($null -eq $text) { continue }
        $names = [System.Collections.Generic.List[System.String]]::new()
        foreach ($m in [regex]::Matches($text, $script:PlaceholderPattern)) {
            $n = $m.Groups["name"].Value
            if (-not ($names -contains $n)) { $names.Add($n) }
            if (-not ($all -contains $n)) { $all.Add($n) }
        }
        if ($names.Count -gt 0) {
            $files.Add([PSCustomObject]@{ RelativePath = (Get-AlwaysBlueRelativePath -Root $Path -Path $file); Placeholders = [System.String[]]$names.ToArray() })
        }
    }
    $sorted = [System.String[]]@($all | Sort-Object -Unique)
    $hasVersion = ($sorted -contains "Version") -or ($sorted -contains "DotVersion")
    $hasInstaller = ($sorted -contains "EXEFile") -or ($sorted -contains "MSIFile") -or ($sorted -contains "SetupFile")

    $marker = $null
    $markerPath = Join-Path -Path $scriptDir -ChildPath "AlwaysBlue.json"
    if (Test-Path -LiteralPath $markerPath -PathType "Leaf") {
        try { $marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json } catch { $marker = $null }
    }

    [PSCustomObject]@{
        PSTypeName              = "AlwaysBlue.BundleInfo"
        Path                    = $Path
        IsBundle                = $isBundle
        Framework               = $framework
        BinaryFolder            = $binaryFolder
        ConfigPath              = $configPath
        Config                  = $config
        Files                   = [System.Object[]]$files.ToArray()
        AllPlaceholders         = $sorted
        HasVersionPlaceholder   = $hasVersion
        HasInstallerPlaceholder = $hasInstaller
        IsFillable              = ($isBundle -and $files.Count -gt 0 -and $hasVersion)
        StaleVersions           = [System.Object[]]@(Find-AlwaysBlueStaleVersion -Config $config)
        Marker                  = $marker
    }
}
