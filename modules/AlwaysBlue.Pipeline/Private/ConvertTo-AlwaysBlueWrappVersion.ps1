function ConvertTo-AlwaysBlueWrappVersion {
    <#
        .SYNOPSIS
            Wrapp's App.Version form: dots become underscores ("8.9.8.1" -> "8_9_8_1"). App.DotVersion keeps the dots.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [AllowEmptyString()]
        [System.String] $DotVersion
    )

    $DotVersion.Trim().Replace(".", "_")
}
