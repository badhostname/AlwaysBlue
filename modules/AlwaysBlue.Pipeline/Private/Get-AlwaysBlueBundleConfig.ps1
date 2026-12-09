function Get-AlwaysBlueBundleConfig {
    <#
        .SYNOPSIS
            Reads a Wrapp bundle's Script\Config.json as a PSCustomObject (property order preserved).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Bundle
    )

    $path = Join-Path -Path (Join-Path -Path $Bundle -ChildPath "Script") -ChildPath "Config.json"
    if (-not (Test-Path -LiteralPath $path -PathType "Leaf")) {
        throw [System.IO.FileNotFoundException]::new("Not a Wrapp bundle (no Script\Config.json): $Bundle", $path)
    }
    Get-Content -LiteralPath $path -Raw -Encoding "UTF8" | ConvertFrom-Json
}
