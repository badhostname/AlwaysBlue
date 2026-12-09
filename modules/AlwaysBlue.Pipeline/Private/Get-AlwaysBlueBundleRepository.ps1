function Get-AlwaysBlueBundleRepository {
    <#
        .SYNOPSIS
            The folder holding a bundle's git repository: Script\ (where the Wrapp GUI keeps it, so only scripts and Config.json are
            tracked, never the installers), else the bundle root (Wrapp's pre-0.6 layout), else $null when the bundle is not a repository.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $Bundle
    )

    if ([System.String]::IsNullOrWhiteSpace($Bundle)) { return $null }
    $scriptDir = Join-Path -Path $Bundle -ChildPath "Script"
    if (Test-Path -LiteralPath (Join-Path -Path $scriptDir -ChildPath ".git")) { return $scriptDir }
    if (Test-Path -LiteralPath (Join-Path -Path $Bundle -ChildPath ".git")) { return $Bundle }
    return $null
}
