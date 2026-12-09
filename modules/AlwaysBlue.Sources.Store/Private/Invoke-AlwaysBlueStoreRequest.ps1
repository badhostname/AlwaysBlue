function Invoke-AlwaysBlueStoreRequest {
    <#
        .SYNOPSIS
            One HTTP GET to the Store's catalog (StoreEdge): returns Status and Content (UTF-8 text).

        .DESCRIPTION
            The one place the module touches the network, so tests mock it. 200 returns the body; 404 (no such
            product) returns normally with no body. 429 throws AB2002, a server or network failure AB1001, anything
            else AB2003.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Uri,

        [Parameter(Mandatory = $false)]
        [System.Int32] $TimeoutSeconds = 60
    )

    if ($null -eq $script:StoreHttpClient) {
        Add-Type -AssemblyName "System.Net.Http"
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12
        $handler = [System.Net.Http.HttpClientHandler]::new()
        $handler.AutomaticDecompression = [System.Net.DecompressionMethods]::GZip -bor [System.Net.DecompressionMethods]::Deflate
        $script:StoreHttpClient = [System.Net.Http.HttpClient]::new($handler)
        $script:StoreHttpClient.Timeout = [System.TimeSpan]::FromSeconds($TimeoutSeconds)
    }

    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $Uri)
    [void]$request.Headers.TryAddWithoutValidation("User-Agent", "AlwaysBlue (Microsoft Store catalog reader)")
    [void]$request.Headers.TryAddWithoutValidation("Accept", "application/json")
    try {
        $response = $script:StoreHttpClient.SendAsync($request).GetAwaiter().GetResult()
    }
    catch {
        $inner = $_.Exception
        while ($null -ne $inner.InnerException) { $inner = $inner.InnerException }
        throw (New-AlwaysBlueErrorRecord -Code "AB1001" -Message "GET $Uri failed: $($inner.Message)" -Category "ConnectionError")
    }
    try {
        $status = [System.Int32]$response.StatusCode
        if ($status -eq 404) { return [PSCustomObject]@{ Status = 404; Content = $null } }
        if ($status -ge 200 -and $status -lt 300) {
            $bytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            return [PSCustomObject]@{ Status = $status; Content = [System.Text.Encoding]::UTF8.GetString($bytes).TrimStart([System.Char]0xFEFF) }
        }
        if ($status -eq 429) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2002" -Message "The Store's catalog is rate limiting requests ($Uri); the next check tries again" -Category "ResourceUnavailable")
        }
        if ($status -ge 500) {
            throw (New-AlwaysBlueErrorRecord -Code "AB1001" -Message "GET $Uri returned $status" -Category "ConnectionError")
        }
        throw (New-AlwaysBlueErrorRecord -Code "AB2003" -Message "GET $Uri returned $status" -Category "InvalidResult")
    }
    finally {
        $response.Dispose()
        $request.Dispose()
    }
}
