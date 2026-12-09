function Get-AlwaysBlueBundleMarker {
    <#
        .SYNOPSIS
            The bundle's Script\AlwaysBlue.json (App, AlwaysBlueId, Version, DotVersion, WrappVersion, Sha256, Installer, Source,
            SourceKind, PreparedUtc, RunId, and Published once something was published from it), or $null when the bundle was not
            prepared by AlwaysBlue.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Bundle
    )

    $path = Join-Path -Path (Join-Path -Path $Bundle -ChildPath "Script") -ChildPath "AlwaysBlue.json"
    if (-not (Test-Path -LiteralPath $path -PathType "Leaf")) { return $null }
    Get-Content -LiteralPath $path -Raw -Encoding "UTF8" | ConvertFrom-Json
}
