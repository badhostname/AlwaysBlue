function Invoke-AlwaysBluePrepareStepCopy {
    <#
        .SYNOPSIS
            Prepare verb Copy: copies the file(s) matching Source to the folder To (or to the file To when Source names exactly one file).
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    Copy-AlwaysBluePrepareFiles -Step $Step -Context $Context -Values $Values -Label $Label -Move:$false
}
