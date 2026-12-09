function Invoke-AlwaysBluePrepareStep {
    <#
        .SYNOPSIS
            Runs one Prepare step by its verb: Expand, Copy, Move, Delete, Rename, SetJson, ReplaceText, SetIcon or Script.

        .DESCRIPTION
            Each verb is a function Invoke-AlwaysBluePrepareStep<Verb> under Private\Steps (one file per verb; add a file to add a verb).
            Context is a hashtable with Installer, Staging, Bundle, Binaries, Previous, Version, DotVersion, Name, Company, Sha256, CatalogDir, Icon.
            Paths in the step expand placeholders against Values (the context keys are placeholders too); a relative Source is under Staging,
            a relative To, Path or File under Bundle. A step whose source matches nothing fails with AB4004 unless Required is false.

        .EXAMPLE
            Invoke-AlwaysBluePrepareStep -Step ([PSCustomObject]@{ Do = 'Copy'; Source = '{{Staging}}/**/*.msi'; To = '{{Binaries}}' }) -Context $ctx
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Object] $Step,

        [Parameter(Mandatory = $true)]
        [System.Collections.IDictionary] $Context,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Values
    )

    $verb = Get-AlwaysBlueStepValue -Step $Step -Name "Do"
    if ([System.String]::IsNullOrWhiteSpace($verb)) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4004" -Message "A Prepare step has no Do verb" -Category "InvalidData"))
    }
    $function = "Invoke-AlwaysBluePrepareStep$verb"
    if (-not (Get-Command -Name $function -ErrorAction "SilentlyContinue")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Unknown Prepare verb '$verb' (no $function)" -Category "InvalidData"))
    }

    if ($null -eq $Values) {
        $Values = @{}
        foreach ($k in $Context.Keys) { $Values[[System.String]$k] = [System.String]$Context[$k] }
    }
    $comment = Get-AlwaysBlueStepValue -Step $Step -Name "Comment"
    $label = if ([System.String]::IsNullOrWhiteSpace($comment)) { $verb } else { "$verb ($comment)" }

    try {
        & $function -Step $Step -Context $Context -Values $Values -Label $label
    }
    catch {
        if ($_.FullyQualifiedErrorId -like "AB*") { throw }
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Prepare step $label failed: $($_.Exception.Message)" -InnerException $_.Exception))
    }
}
