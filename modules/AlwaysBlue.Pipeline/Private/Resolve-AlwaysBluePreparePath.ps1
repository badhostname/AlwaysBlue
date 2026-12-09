function Resolve-AlwaysBluePreparePath {
    <#
        .SYNOPSIS
            Expands placeholders in a step's path and resolves it: absolute paths stand, relative ones go under Root.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $Path,

        [Parameter(Mandatory = $true)]
        [System.String] $Root,

        [Parameter(Mandatory = $true)]
        [System.Collections.IDictionary] $Values
    )

    $expanded = (Expand-AlwaysBluePlaceholder -InputObject ([System.String]$Path) -Values $Values).Replace("/", "\")
    $combined = if ([System.IO.Path]::IsPathRooted($expanded)) { $expanded } else { Join-Path -Path $Root -ChildPath $expanded }
    # Windows PowerShell's GetFullPath rejects wildcards; a glob is handed on as is for Resolve-AlwaysBlueGlob.
    if ($combined.IndexOfAny([char[]]@("*", "?")) -ge 0) { return $combined }
    return [System.IO.Path]::GetFullPath($combined)
}
