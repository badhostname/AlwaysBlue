function New-AlwaysBlueErrorRecord {
    <#
        .SYNOPSIS
            An ErrorRecord carrying an AlwaysBlue error code as its ErrorId, so the host reads it from FullyQualifiedErrorId.
            The message starts with "[ABnnnn] " as a second carrier of the code.

        .NOTES
            Codes: AB1xxx transient, AB2xxx provider, AB3xxx integrity, AB4xxx validation, AB5xxx publish, AB9xxx fatal.
    #>
    [OutputType([System.Management.Automation.ErrorRecord])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [ValidatePattern("^AB\d{4}$")]
        [System.String] $Code,

        [Parameter(Mandatory = $true)]
        [System.String] $Message,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.ErrorCategory] $Category = [System.Management.Automation.ErrorCategory]::InvalidOperation,

        [Parameter(Mandatory = $false)]
        [System.Object] $TargetObject,

        [Parameter(Mandatory = $false)]
        [System.Exception] $InnerException
    )

    $text = "[$Code] $Message"
    $exception = if ($null -ne $InnerException) {
        [System.InvalidOperationException]::new($text, $InnerException)
    }
    else {
        [System.InvalidOperationException]::new($text)
    }
    [System.Management.Automation.ErrorRecord]::new($exception, $Code, $Category, $TargetObject)
}
