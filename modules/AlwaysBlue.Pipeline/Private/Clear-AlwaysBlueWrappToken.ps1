function Clear-AlwaysBlueWrappToken {
    <#
        .SYNOPSIS
            Removes the promoted per-tenant token globals (what Wrapp's Clear-WrappTenantToken removes). With -TenantIds, also
            drops those tenants' entries from $Global:WrappTokenMap and the map itself once it is empty; other entries (the Wrapp
            GUI's) are left alone.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [System.String[]] $TenantIds
    )

    Remove-Variable -Scope "Global" -Name "AccessToken", "AuthenticationHeader", "AccessTokenTenantID", "WrappMsalRefreshHandle" -ErrorAction "SilentlyContinue"
    if ($TenantIds -and $TenantIds.Count -gt 0) {
        $map = Get-Variable -Scope "Global" -Name "WrappTokenMap" -ValueOnly -ErrorAction "SilentlyContinue"
        if ($map -is [System.Collections.IDictionary]) {
            foreach ($t in $TenantIds) { if ($map.Contains($t)) { $map.Remove($t) } }
            if ($map.Count -eq 0) { Remove-Variable -Scope "Global" -Name "WrappTokenMap" -ErrorAction "SilentlyContinue" }
        }
    }
}
