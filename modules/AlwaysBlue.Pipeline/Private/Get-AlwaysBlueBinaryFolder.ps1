function Get-AlwaysBlueBinaryFolder {
    <#
        .SYNOPSIS
            The bundle's binary folder name from Config.json's App.ScriptFramework: "Files" for PSADT, else "B" (Appease).
            Mirrors Wrapp's ScriptFrameworkProvider.GetBinaryFolderName.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, Position = 0)]
        [System.Object] $Config
    )

    $framework = $null
    if ($null -ne $Config -and $null -ne $Config.App) { $framework = $Config.App.ScriptFramework }
    if ([System.String]::Equals([System.String]$framework, "PSADT", [System.StringComparison]::OrdinalIgnoreCase)) { return "Files" }
    return "B"
}
