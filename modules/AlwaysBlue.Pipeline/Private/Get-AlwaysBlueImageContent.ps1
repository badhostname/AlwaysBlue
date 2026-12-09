function Get-AlwaysBlueImageContent {
    <#
        .SYNOPSIS
            Downloads an app icon for Intune's largeIcon: returns Type (image/png, image/jpeg) and Value (base64), or $null
            when it cannot be had (an icon never stops a publish). Only https, and at most 2 MB.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $Url
    )

    if ([System.String]::IsNullOrWhiteSpace($Url) -or $Url -notmatch '^https://') { return $null }
    try {
        $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 30 -ErrorAction "Stop" -Verbose:$false
        $bytes = [System.Byte[]]$response.Content
        if ($bytes.Length -eq 0 -or $bytes.Length -gt 2MB) { return $null }
        $type = [System.String]$response.Headers["Content-Type"]
        if ($type -notmatch '^image/(png|jpeg|jpg|gif|bmp)') {
            # The Store's CDN sometimes answers octet-stream: tell PNG and JPEG apart by their first bytes.
            $type = if ($bytes.Length -gt 3 -and $bytes[0] -eq 0x89 -and $bytes[1] -eq 0x50) { "image/png" }
            elseif ($bytes.Length -gt 3 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xD8) { "image/jpeg" }
            else { return $null }
        }
        [PSCustomObject]@{ Type = ($type -split ';')[0].Trim(); Value = [System.Convert]::ToBase64String($bytes) }
    }
    catch {
        Write-AlwaysBlueLog -Message "The icon at $Url could not be downloaded; the app is published without one ($($_.Exception.Message))" -Level "Warn"
        $null
    }
}
