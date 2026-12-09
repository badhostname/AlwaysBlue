function Invoke-AlwaysBlueCheckScript {
    <#
        .SYNOPSIS
            Check verb Script: Inline PowerShell, or File (relative to the catalog folder, else its own path), run in the
            download's folder with $AlwaysBlue holding the context (Path, Folder, Staging, Version, DotVersion, Name, Company,
            Source, Sha256, Size, Signer, ProductCode, ProductVersion, InstallerVersion). It passes by returning nothing, fails by throwing,
            and reports a version it found by returning a string or @{ Version = '...' }. The escape hatch for what the
            other verbs cannot say: a vendor page, winget, anything on disk.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Check, $Context)

    $inline = Get-AlwaysBlueStepValue -Step $Check -Name "Inline"
    if (-not [System.String]::IsNullOrWhiteSpace($inline)) { $body = $inline }
    else {
        $fileText = Get-AlwaysBlueStepValue -Step $Check -Name "File"
        if ([System.String]::IsNullOrWhiteSpace($fileText)) { throw "a Script check needs Inline or File" }
        $candidates = @()
        if (-not [System.String]::IsNullOrWhiteSpace([System.String]$Context["CatalogDir"])) { $candidates += (Join-Path -Path ([System.String]$Context["CatalogDir"]) -ChildPath $fileText) }
        $candidates += $fileText
        $file = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType "Leaf" } | Select-Object -First 1
        if ($null -eq $file) { throw "script not found beside the catalog or at its path: $fileText" }
        $body = Get-Content -LiteralPath $file -Raw
    }

    $AlwaysBlue = @{}
    foreach ($k in $Context.Keys) { if ($k -ne "Extracted") { $AlwaysBlue[[System.String]$k] = $Context[$k] } }
    $block = [scriptblock]::Create("param(`$AlwaysBlue)`n`$ErrorActionPreference = 'Stop'`n" + $body)
    Push-Location -LiteralPath ([System.String]$Context["Folder"])
    try { $output = @(& $block $AlwaysBlue | Where-Object { $null -ne $_ }) }
    finally { Pop-Location }
    if ($output.Count -eq 0) { return $null }
    $last = $output[-1]
    if ($last -is [System.Collections.IDictionary]) { return [System.String]$last["Version"] }
    if ($null -ne $last.PSObject.Properties["Version"]) { return [System.String]$last.Version }
    return [System.String]$last
}
