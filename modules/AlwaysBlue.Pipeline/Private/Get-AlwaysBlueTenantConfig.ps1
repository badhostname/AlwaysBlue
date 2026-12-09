function Get-AlwaysBlueTenantConfig {
    <#
        .SYNOPSIS
            The entry of -Tenants (alwaysblue.json's Tenants: Key, Name, AuthFlow, ClientId, CertThumbprint, ClientSecret reference)
            whose Key is the tenant id, or $null. Entries may be hashtables or objects.
    #>
    [OutputType([System.Object])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [System.Object[]] $Tenants,

        [Parameter(Mandatory = $true)]
        [System.String] $TenantId
    )

    foreach ($t in @($Tenants)) {
        if ($null -eq $t) { continue }
        $key = [System.String]$t.Key
        if (-not [System.String]::IsNullOrWhiteSpace($key) -and $key.Trim() -eq $TenantId.Trim()) { return $t }
    }
    return $null
}
