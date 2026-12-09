function Export-AlwaysBlueManifest {
    <#
        .SYNOPSIS
            Returns the application manifest for the specified application as an object.
            Based on Export-EvergreenManifest from the Evergreen module (MIT, Aaron Parker).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [ValidateNotNull()]
        [Alias("ApplicationName")]
        [System.String] $Name
    )

    try {
        $Output = Get-FunctionResource -AppName $Name
    }
    catch {
        Write-Information -MessageData "`nPlease list supported application names with Find-AlwaysBlueApp." -InformationAction "Continue"
        try {
            $List = Find-AlwaysBlueApp -Name $Name -ErrorAction "SilentlyContinue" -WarningAction "SilentlyContinue"
        }
        catch {
            $List = @{
                Name = "No applications match '$Name'"
            }
        }
        Write-Information -MessageData "`n'$Name' not found. AlwaysBlue.Apps supports these similar applications:" -InformationAction "Continue"
        $List | Select-Object -ExpandProperty "Name" | Write-Information -InformationAction "Continue"
        Write-Information -MessageData "" -InformationAction "Continue"
        throw "Failed to retrieve manifest for application: $Name."
    }
    if ($Output) {
        Write-Output -InputObject $Output
    }
}
