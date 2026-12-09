# Vendored from Evergreen (MIT, Aaron Parker) - Evergreen/Private/Test-ProxyEnv.ps1
function Test-ProxyEnv {
    <#
        .SYNOPSIS
            Return true if the AlwaysBlueProxy variable is set
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Creds
    )

    begin {}
    process {
        if ($PSBoundParameters.ContainsKey("Creds")) {
            Test-Path -Path "Variable:AlwaysBlueProxyCreds"
        }
        else {
            Test-Path -Path "Variable:AlwaysBlueProxy"
        }
    }
}
