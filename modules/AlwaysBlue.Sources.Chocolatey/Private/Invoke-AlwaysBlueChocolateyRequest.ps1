function Invoke-AlwaysBlueChocolateyRequest {
    <#
        .SYNOPSIS
            One HTTP GET for the Chocolatey source: returns Status, Content (UTF-8 text) or Bytes (-Binary).

        .DESCRIPTION
            The one place the module touches the network, so tests mock it. 200 returns the body; 404 returns
            normally with no body. 429 (the community feed's rate limit) throws AB2002, a server or network failure
            AB1001, anything else AB2003.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Uri,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Binary,

        [Parameter(Mandatory = $false)]
        [System.Int32] $TimeoutSeconds = 120
    )

    if ($null -eq $script:ChocolateyHttpClient) {
        Add-Type -AssemblyName "System.Net.Http"
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12
        $handler = [System.Net.Http.HttpClientHandler]::new()
        $handler.AutomaticDecompression = [System.Net.DecompressionMethods]::GZip -bor [System.Net.DecompressionMethods]::Deflate
        $script:ChocolateyHttpClient = [System.Net.Http.HttpClient]::new($handler)
        $script:ChocolateyHttpClient.Timeout = [System.TimeSpan]::FromSeconds($TimeoutSeconds)
    }

    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $Uri)
    [void]$request.Headers.TryAddWithoutValidation("User-Agent", "AlwaysBlue (Chocolatey feed reader)")
    try {
        $response = $script:ChocolateyHttpClient.SendAsync($request).GetAwaiter().GetResult()
    }
    catch {
        $inner = $_.Exception
        while ($null -ne $inner.InnerException) { $inner = $inner.InnerException }
        throw (New-AlwaysBlueErrorRecord -Code "AB1001" -Message "GET $Uri failed: $($inner.Message)" -Category "ConnectionError")
    }
    try {
        $status = [System.Int32]$response.StatusCode
        if ($status -eq 404) { return [PSCustomObject]@{ Status = 404; Content = $null; Bytes = $null } }
        if ($status -ge 200 -and $status -lt 300) {
            $bytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            if ($Binary) { return [PSCustomObject]@{ Status = $status; Content = $null; Bytes = $bytes } }
            $text = [System.Text.Encoding]::UTF8.GetString($bytes).TrimStart([System.Char]0xFEFF)
            return [PSCustomObject]@{ Status = $status; Content = $text; Bytes = $null }
        }
        if ($status -eq 429) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2002" -Message "The Chocolatey feed is rate limiting requests ($Uri); the next check tries again" -Category "ResourceUnavailable")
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
