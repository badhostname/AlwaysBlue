function Invoke-AlwaysBluePrepareStepScript {
    <#
        .SYNOPSIS
            Prepare verb Script: runs Inline PowerShell, or File (relative to the bundle, then to the catalog folder), in the bundle folder
            with $AlwaysBlue holding the context (Installer, Staging, Bundle, Binaries, Previous, Version, DotVersion, Name, Company, Sha256).
            The escape hatch for what the other verbs do not say.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    $inline = Get-AlwaysBlueStepValue -Step $Step -Name "Inline"
    $body = $null
    if (-not [System.String]::IsNullOrWhiteSpace($inline)) { $body = $inline }
    else {
        $fileText = Get-AlwaysBlueStepValue -Step $Step -Name "File"
        $candidates = @((Resolve-AlwaysBluePreparePath -Path $fileText -Root $Context["Bundle"] -Values $Values))
        if (-not [System.String]::IsNullOrWhiteSpace([System.String]$Context["CatalogDir"])) { $candidates += (Join-Path -Path $Context["CatalogDir"] -ChildPath $fileText) }
        $file = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType "Leaf" } | Select-Object -First 1
        if ($null -eq $file) { throw [System.IO.FileNotFoundException]::new("Script not found in the bundle or the catalog folder: $fileText") }
        $body = Get-Content -LiteralPath $file -Raw
    }

    $AlwaysBlue = @{}
    foreach ($k in $Context.Keys) { $AlwaysBlue[[System.String]$k] = $Context[$k] }
    $block = [scriptblock]::Create("param(`$AlwaysBlue)`n`$ErrorActionPreference = 'Stop'`n" + $body)
    Push-Location -LiteralPath $Context["Bundle"]
    try {
        $output = & $block $AlwaysBlue
        foreach ($o in @($output)) { if ($null -ne $o) { Write-AlwaysBlueLog -Message "Prepare ${Label}: $o" } }
    }
    finally { Pop-Location }
}
