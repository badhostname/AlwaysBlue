# Vendored from Evergreen (MIT, Aaron Parker) - Evergreen/Private/Remove-ProxyEnv.ps1
function Remove-ProxyEnv {
    <#
        .SYNOPSIS
            Remove proxy server and credentials information from environment variables
    #>
    [CmdletBinding(SupportsShouldProcess = $true)]
    param ()

    begin {}
    process {
        try {
            Remove-Variable -Name "AlwaysBlueProxy" -Scope "Script" -Force -ErrorAction "SilentlyContinue"
            Remove-Variable -Name "AlwaysBlueProxyCreds" -Scope "Script" -Force -ErrorAction "SilentlyContinue"
        }
        catch [System.Exception] {
            Write-Warning -Message "$($MyInvocation.MyCommand): Failed to remove proxy variables."
        }
    }
}
