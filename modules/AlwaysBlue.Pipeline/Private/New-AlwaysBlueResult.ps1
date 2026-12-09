function New-AlwaysBlueResult {
    <#
        .SYNOPSIS
            Builds the one result object every stage cmdlet emits: Status, Detail, ErrorCode plus cmdlet-specific properties.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [ValidateSet("Succeeded", "Skipped", "Failed")]
        [System.String] $Status,

        [Parameter(Mandatory = $false)]
        [System.String] $Detail = "",

        [Parameter(Mandatory = $false)]
        [System.String] $ErrorCode,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Properties
    )

    $result = [PSCustomObject]@{
        PSTypeName = "AlwaysBlue.Result"
        Status     = $Status
        Detail     = $Detail
        ErrorCode  = if ([System.String]::IsNullOrEmpty($ErrorCode)) { $null } else { $ErrorCode }
    }
    if ($null -ne $Properties) {
        foreach ($key in $Properties.Keys) {
            $result | Add-Member -MemberType "NoteProperty" -Name $key -Value $Properties[$key] -Force
        }
    }
    Write-Output -InputObject $result
}
