function Invoke-AlwaysBluePrepareStepMove {
    <#
        .SYNOPSIS
            Prepare verb Move: like Copy, but the source is removed.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    Copy-AlwaysBluePrepareFiles -Step $Step -Context $Context -Values $Values -Label $Label -Move:$true
}
