function Get-AlwaysBlueWinGetManifestPath {
    <#
        .SYNOPSIS
            The folder of a package in the winget-pkgs repository: manifests/<first letter>/<id with dots as folders>.

        .EXAMPLE
            Get-AlwaysBlueWinGetManifestPath -PackageIdentifier "Notepad++.Notepad++"   # manifests/n/Notepad++/Notepad++
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true)]
        [ValidatePattern('^[^\s\\/:*?"<>|.][^\s\\/:*?"<>|]*$')]
        [System.String] $PackageIdentifier
    )

    process {
        $first = $PackageIdentifier.Substring(0, 1).ToLowerInvariant()
        return "manifests/$first/$($PackageIdentifier.Replace('.', '/'))"
    }
}
