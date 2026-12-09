function Resolve-AlwaysBlueGroupId {
    <#
        .SYNOPSIS
            The Entra group id(s) a value names: a GUID is returned as is, a display name is looked up (exact match) in the
            signed-in tenant. Empty when the name matches nothing.
    #>
    [OutputType([System.String[]])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Group
    )

    $value = $Group.Trim()
    if ($value -match '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$') { return @($value) }
    $escaped = $value.Replace("'", "''")
    $found = @(Invoke-AlwaysBlueGraphGet -Resource "groups?`$filter=displayName eq '$escaped'&`$select=id,displayName" -ApiVersion "v1.0")
    return @($found | Where-Object { $null -ne $_ -and $_.id } | ForEach-Object { [System.String]$_.id })
}
