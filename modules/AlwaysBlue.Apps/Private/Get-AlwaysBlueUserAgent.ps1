# Vendored from Evergreen (MIT, Aaron Parker) - Evergreen/Private/Get-EvergreenUserAgent.ps1
# AlwaysBlue: the OS name is read here on first use from the registry, not by a CIM query at import.
function Get-AlwaysBlueUserAgent {
    [OutputType([System.String])]
    $Version = Get-ModuleVersion
    if (-not $script:OSName) {
        $script:OSName = try {
            $cv = Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion" -ErrorAction "Stop"
            $name = [System.String]$cv.ProductName
            # ProductName still says Windows 10 on Windows 11; the build number tells them apart.
            if ([System.Int32]$cv.CurrentBuildNumber -ge 22000) { $name = $name -replace "Windows 10", "Windows 11" }
            "Microsoft $name"
        }
        catch { "Windows" }
    }
    return "AlwaysBlue.Apps/$Version (PowerShell $($PSVersionTable.PSVersion); $($script:OSName))"
}
