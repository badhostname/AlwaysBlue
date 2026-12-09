function Get-AlwaysBlueRelativePath {
    <#
        .SYNOPSIS
            The path of a file relative to a root folder (Windows PowerShell 5.1 has no [IO.Path]::GetRelativePath).
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Root,

        [Parameter(Mandatory = $true)]
        [System.String] $Path
    )

    $rootFull = [System.IO.Path]::GetFullPath($Root).TrimEnd("\", "/")
    $pathFull = [System.IO.Path]::GetFullPath($Path)
    if ($pathFull.StartsWith($rootFull + "\", [System.StringComparison]::OrdinalIgnoreCase)) {
        return $pathFull.Substring($rootFull.Length + 1)
    }
    return $pathFull
}
