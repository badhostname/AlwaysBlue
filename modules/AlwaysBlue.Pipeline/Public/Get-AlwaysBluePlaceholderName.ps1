function Get-AlwaysBluePlaceholderName {
    <#
        .SYNOPSIS
            Lists the placeholder names: Wrapp's twelve built-ins (always replaced) and AlwaysBlue's additions (replaced when valued).

        .EXAMPLE
            Get-AlwaysBluePlaceholderName | Where-Object Kind -eq BuiltIn
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ()

    foreach ($n in $script:WrappBuiltInNames) { [PSCustomObject]@{ Name = $n; Kind = "BuiltIn"; Token = "{{$n}}" } }
    foreach ($n in $script:AlwaysBlueNames) { [PSCustomObject]@{ Name = $n; Kind = "AlwaysBlue"; Token = "{{$n}}" } }
}
