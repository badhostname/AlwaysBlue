# AlwaysBlue: the Content-Disposition parsing of the HoC UpdaterCore.ps1 Resolve-Uri function, on its own so it is tested offline.
function Get-AlwaysBlueContentDispositionFileName {
    <#
        .SYNOPSIS
            The file name a Content-Disposition header carries: filename*= (RFC 5987, percent-encoded) first, then
            filename= (quoted or bare). Any folder part is dropped and characters Windows forbids in a file name become
            spaces. Nothing when the header names no file.

        .EXAMPLE
            Get-AlwaysBlueContentDispositionFileName -Header 'attachment; filename="Tool Setup.msi"'
            Tool Setup.msi
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, Position = 0)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $Header
    )

    if ([System.String]::IsNullOrWhiteSpace($Header)) { return }
    $Options = [System.Text.RegularExpressions.RegexOptions]::IgnoreCase
    $Value = $null

    # filename*=UTF-8''Tool%20Setup.msi
    $Star = [System.Text.RegularExpressions.Regex]::Match($Header, "filename\*\s*=\s*(?:[\w-]+)?'[^']*'([^;]+)", $Options)
    if ($Star.Success) {
        $Value = $Star.Groups[1].Value.Trim().Trim('"')
    }
    else {
        # filename="Tool Setup.msi" or filename=tool.msi
        $Plain = [System.Text.RegularExpressions.Regex]::Match($Header, 'filename\s*=\s*(?:"([^"]*)"|([^;]+))', $Options)
        if ($Plain.Success) {
            if ($Plain.Groups[1].Success) { $Value = $Plain.Groups[1].Value } else { $Value = $Plain.Groups[2].Value }
            $Value = $Value.Trim()
        }
    }
    if ([System.String]::IsNullOrWhiteSpace($Value)) { return }

    try { $Value = [System.Uri]::UnescapeDataString($Value) } catch { Write-Verbose -Message "$($MyInvocation.MyCommand): '$Value' is not percent-encoded." }
    $Name = ($Value -split "[\\/]")[-1]
    foreach ($Char in [System.IO.Path]::GetInvalidFileNameChars()) { $Name = $Name.Replace($Char, " ") }
    $Name = $Name.Trim()
    if (-not [System.String]::IsNullOrWhiteSpace($Name)) { Write-Output -InputObject $Name }
}
