function Invoke-AlwaysBlueGraphGet {
    <#
        .SYNOPSIS
            One read (GET) against Microsoft Graph with the session IntuneWin32App / Wrapp established ($Global:AuthenticationHeader),
            following @odata.nextLink and backing off on 429/503. Collections come back as their items, anything else as the object.
            Reads only: the IntuneWin32App cmdlets do every write. Used where those cmdlets leave a gap (assignment ids, one
            listing of every Win32 app's notes, a group id by name).
    #>
    [OutputType([System.Object])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Resource,

        [Parameter(Mandatory = $false)]
        [ValidateSet("beta", "v1.0")]
        [System.String] $ApiVersion = "beta"
    )

    $header = Get-Variable -Scope "Global" -Name "AuthenticationHeader" -ValueOnly -ErrorAction "SilentlyContinue"
    if ($null -eq $header) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9006" -Message "no Graph session: sign in (Connect-WrappIntune) or inject a token before reading Intune" -Category "AuthenticationError"))
    }
    $uri = if ($Resource -match '^https://') { $Resource } else { "https://graph.microsoft.com/$ApiVersion/$($Resource.TrimStart('/'))" }
    $items = [System.Collections.Generic.List[System.Object]]::new()
    $delays = @(5, 10, 20)
    while ($uri) {
        $attempt = 0
        $response = $null
        while ($true) {
            try {
                $response = Invoke-RestMethod -Uri $uri -Headers $header -Method "Get" -ErrorAction "Stop" -Verbose:$false
                break
            }
            catch {
                $status = 0
                try { $status = [System.Int32]$_.Exception.Response.StatusCode } catch { $status = 0 }
                if ($status -in @(429, 503) -and $attempt -lt $delays.Count) {
                    Write-AlwaysBlueLog -Message "Graph answered $status for $uri; retrying in $($delays[$attempt]) s" -Level "Warn"
                    Start-Sleep -Seconds $delays[$attempt]
                    $attempt++
                    continue
                }
                throw
            }
        }
        if ($null -ne $response -and $null -ne $response.PSObject.Properties["value"]) {
            foreach ($v in @($response.value)) { if ($null -ne $v) { $items.Add($v) } }
            $uri = if ($null -ne $response.PSObject.Properties["@odata.nextLink"]) { [System.String]$response."@odata.nextLink" } else { $null }
        }
        else {
            return $response
        }
    }
    return $items.ToArray()
}
