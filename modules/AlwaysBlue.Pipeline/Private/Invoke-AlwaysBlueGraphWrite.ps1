function Invoke-AlwaysBlueGraphWrite {
    <#
        .SYNOPSIS
            One write (POST or PATCH) to Microsoft Graph with the signed-in session ($Global:AuthenticationHeader), backing
            off on 429/503. Returns what Graph answers (the created object for a POST).

        .DESCRIPTION
            The IntuneWin32App cmdlets do every Win32 write; this is for what they do not cover: the Microsoft Store app
            type (winGetApp) and its assignments. A Graph error is AB5001 with Graph's own message.
    #>
    [OutputType([System.Object])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [ValidateSet("Post", "Patch")]
        [System.String] $Method,

        [Parameter(Mandatory = $true)]
        [System.String] $Resource,

        [Parameter(Mandatory = $true)]
        [System.Collections.IDictionary] $Body,

        [Parameter(Mandatory = $false)]
        [ValidateSet("beta", "v1.0")]
        [System.String] $ApiVersion = "beta"
    )

    $header = Get-Variable -Scope "Global" -Name "AuthenticationHeader" -ValueOnly -ErrorAction "SilentlyContinue"
    if ($null -eq $header) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9006" -Message "no Graph session: sign in (Connect-WrappIntune) or inject a token before writing to Intune" -Category "AuthenticationError"))
    }
    $uri = "https://graph.microsoft.com/$ApiVersion/$($Resource.TrimStart('/'))"
    $json = $Body | ConvertTo-Json -Depth 10 -Compress
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
    $delays = @(5, 10, 20)
    $attempt = 0
    while ($true) {
        try {
            return (Invoke-RestMethod -Uri $uri -Headers $header -Method $Method -Body $bytes -ContentType "application/json; charset=utf-8" -ErrorAction "Stop" -Verbose:$false)
        }
        catch {
            $status = 0
            try { $status = [System.Int32]$_.Exception.Response.StatusCode } catch { $status = 0 }
            if ($status -in @(429, 503) -and $attempt -lt $delays.Count) {
                Write-AlwaysBlueLog -Message "Graph answered $status for $Method $uri; retrying in $($delays[$attempt]) s" -Level "Warn"
                Start-Sleep -Seconds $delays[$attempt]
                $attempt++
                continue
            }
            $detail = $_.Exception.Message
            if ($_.ErrorDetails -and $_.ErrorDetails.Message) {
                try { $detail = [System.String](($_.ErrorDetails.Message | ConvertFrom-Json).error.message) } catch { $detail = $_.ErrorDetails.Message }
            }
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5001" -Message "Graph refused $Method $Resource ($status): $detail" -Category "InvalidOperation" -InnerException $_.Exception))
        }
    }
}
