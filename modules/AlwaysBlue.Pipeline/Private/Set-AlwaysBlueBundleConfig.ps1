function Set-AlwaysBlueBundleConfig {
    <#
        .SYNOPSIS
            Writes a bundle's Script\Config.json: UTF-8 without BOM, indented, written to a temp file then swapped in.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true, Position = 1)]
        [System.Object] $Config
    )

    $path = Join-Path -Path (Join-Path -Path $Bundle -ChildPath "Script") -ChildPath "Config.json"
    Write-AlwaysBlueJsonFile -Path $path -InputObject $Config
}
