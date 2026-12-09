function Invoke-AlwaysBlueWinGetRequest {
    <#
        .SYNOPSIS
            One HTTP GET for the winget source: returns Status, Content (UTF-8 text) and ETag.

        .DESCRIPTION
            200 and 304 (with -ETag) return normally, and so does 404, because a missing manifest file tells the
            caller a folder is not a version. A GitHub API call (-GitHubApi) carries GITHUB_TOKEN when it is set;
            raw file downloads never do. An exhausted rate limit throws AB2002, a server or network failure AB1001,
            anything else AB2003.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Uri,

        [Parameter(Mandatory = $false)]
        [System.String] $ETag,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $GitHubApi,

        [Parameter(Mandatory = $false)]
        [System.Int32] $TimeoutSeconds = 60
    )

    if ($null -eq $script:WinGetHttpClient) {
        Add-Type -AssemblyName "System.Net.Http"
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12
        $handler = [System.Net.Http.HttpClientHandler]::new()
        $handler.AutomaticDecompression = [System.Net.DecompressionMethods]::GZip -bor [System.Net.DecompressionMethods]::Deflate
        $script:WinGetHttpClient = [System.Net.Http.HttpClient]::new($handler)
        $script:WinGetHttpClient.Timeout = [System.TimeSpan]::FromSeconds($TimeoutSeconds)
    }

    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $Uri)
    [void]$request.Headers.TryAddWithoutValidation("User-Agent", "AlwaysBlue (+https://github.com/microsoft/winget-pkgs reader)")
    if ($GitHubApi) {
        [void]$request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json")
        [void]$request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28")
        if (-not [System.String]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
            [void]$request.Headers.TryAddWithoutValidation("Authorization", "Bearer $env:GITHUB_TOKEN")
        }
    }
    if (-not [System.String]::IsNullOrWhiteSpace($ETag)) { [void]$request.Headers.TryAddWithoutValidation("If-None-Match", $ETag) }

    try {
        $response = $script:WinGetHttpClient.SendAsync($request).GetAwaiter().GetResult()
    }
    catch {
        $inner = $_.Exception
        while ($null -ne $inner.InnerException) { $inner = $inner.InnerException }
        throw (New-AlwaysBlueErrorRecord -Code "AB1001" -Message "GET $Uri failed: $($inner.Message)" -Category "ConnectionError")
    }
    try {
        $status = [System.Int32]$response.StatusCode
        $etagOut = if ($null -ne $response.Headers.ETag) { $response.Headers.ETag.ToString() } else { $null }
        if ($status -eq 304) { return [PSCustomObject]@{ Status = 304; Content = $null; ETag = $etagOut } }
        if ($status -eq 404) { return [PSCustomObject]@{ Status = 404; Content = $null; ETag = $null } }
        $bytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        $text = [System.Text.Encoding]::UTF8.GetString($bytes).TrimStart([System.Char]0xFEFF)
        if ($status -ge 200 -and $status -lt 300) { return [PSCustomObject]@{ Status = $status; Content = $text; ETag = $etagOut } }

        $remaining = $null
        $values = $null
        if ($response.Headers.TryGetValues("X-RateLimit-Remaining", [ref]$values)) { $remaining = @($values)[0] }
        if (($status -eq 403 -or $status -eq 429) -and ($remaining -eq "0" -or $status -eq 429)) {
            throw (New-AlwaysBlueErrorRecord -Code "AB2002" -Message "The GitHub API rate limit is exhausted reading $Uri (set GitHubToken)" -Category "ResourceUnavailable")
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
