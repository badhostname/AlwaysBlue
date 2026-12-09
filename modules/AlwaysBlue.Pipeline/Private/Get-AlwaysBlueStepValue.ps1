function Get-AlwaysBlueStepValue {
    <#
        .SYNOPSIS
            A step's (or check's) property as a string, or $null when it does not carry it. Steps come from ConvertFrom-Json
            (objects that may omit fields) or, from C# and from tests, as hashtables; both are read the same way.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Object] $Step,

        [Parameter(Mandatory = $true)]
        [System.String] $Name
    )

    $value = Get-AlwaysBlueConditionField -Condition $Step -Name $Name
    if ($null -eq $value) { return $null }
    return [System.String]$value
}
