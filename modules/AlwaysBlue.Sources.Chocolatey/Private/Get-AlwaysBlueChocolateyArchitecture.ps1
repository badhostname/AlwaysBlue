function Get-AlwaysBlueChocolateyArchitecture {
    <#
        .SYNOPSIS
            The architecture a file name or a label names (x64, arm64, x86), or the given default when it names none.

        .EXAMPLE
            Get-AlwaysBlueChocolateyArchitecture -Text "npp.8.9.8.1.Installer.x64.exe"   # x64
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $Text,

        [Parameter(Mandatory = $false)]
        [System.String] $Default = "neutral"
    )

    $t = $Text.ToLowerInvariant()
    if ($t -match '(^|[^a-z0-9])(arm64|aarch64)([^a-z0-9]|$)') { return "arm64" }
    if ($t -match '(x64|x86_64|amd64|win64|64-?bit|_64([^0-9]|$))') { return "x64" }
    if ($t -match '(x86|x32|win32|i386|i686|32-?bit|_32([^0-9]|$))') { return "x86" }
    return $Default
}
