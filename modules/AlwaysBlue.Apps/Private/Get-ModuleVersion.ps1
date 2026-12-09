# Vendored from Evergreen (MIT, Aaron Parker) - Evergreen/Private/Get-ModuleVersion.ps1
function Get-ModuleVersion {
    try {
        $ErrorActionPreference = "Stop"
        $module = (Get-Module -Name "AlwaysBlue.Apps" -All)[0]
        if ($null -ne $module) {
            return $module.Version
        }
        else {
            return $(Get-Date -Format "yyMM.9999")
        }
    }
    catch {
        return $(Get-Date -Format "yyMM.9999")
    }
}
