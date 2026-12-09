function Get-AlwaysBlueUriFileName {
    <#
        .SYNOPSIS
            The file name a download URL names: the last segment of its path, unescaped, with no query string or
            fragment. winget lists Zoom as .../ZoomInstallerFull.msi?archType=x64 and a '?' cannot be in a Windows
            file name. The same rule as VersionCandidate.EffectiveFilename (C#), so both sides expect one path.
            A plain file path or a bare name comes back as its leaf.
    #>
    [OutputType([System.String])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Uri
    )

    $parsed = $null
    if ([System.Uri]::TryCreate($Uri, [System.UriKind]::Absolute, [ref] $parsed) -and -not $parsed.IsFile -and -not $parsed.IsUnc) {
        # LocalPath is the path part only, unescaped (%20 is a space), as Path.GetFileName(new Uri(uri).LocalPath) reads it.
        $leaf = Split-Path -Path $parsed.LocalPath -Leaf
        if (-not [System.String]::IsNullOrWhiteSpace($leaf)) { return $leaf }
    }
    return (Split-Path -Path $Uri -Leaf)
}
