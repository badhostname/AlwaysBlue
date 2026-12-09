function Test-AlwaysBlueStepMissing {
    <#
        .SYNOPSIS
            A step's source matched nothing: throws AB4004 when the step is Required (the default), otherwise warns and returns $true (skip).
    #>
    [OutputType([System.Boolean])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Object] $Step,

        [Parameter(Mandatory = $true)]
        [System.String] $Label,

        [Parameter(Mandatory = $false)]
        [AllowEmptyString()]
        [System.String] $What
    )

    $required = $true
    if ($null -ne $Step.PSObject.Properties["Required"] -and $null -ne $Step.Required) { $required = [System.Boolean]$Step.Required }
    if ($required) {
        throw (New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Prepare $Label failed: nothing matched $What" -Category "ObjectNotFound")
    }
    Write-AlwaysBlueLog -Message "Prepare ${Label}: nothing matched $What; skipped (Required = false)" -Level "Warn"
    return $true
}
