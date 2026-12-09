# AlwaysBlue: adapted from the HoC UpdaterCore.ps1 Resolve-Uri function (Nik Brideau, Gordon Martin).
function Resolve-AlwaysBlueDownloadUri {
    <#
        .SYNOPSIS
            Resolves a download link without downloading it: follows the redirects to the final address and reads the
            response headers. One GET whose body is never read, so a link that answers GET only (AWS Wickr's "latest"
            link hangs on HEAD) resolves too, and a 300 MB installer costs a few bytes. Returns the final address, the
            file name (the Content-Disposition header first, then the address), the size and the Last-Modified date.
            Each user agent is tried in turn: some vendors refuse a script's agent and answer a browser's.

        .EXAMPLE
            Resolve-AlwaysBlueDownloadUri -Uri "https://pro-download.wickr.com/api/pro/windows/latest"
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true)]
        [ValidatePattern("^https?://")]
        [System.String] $Uri,

        # The module's own agent first, then the browser and crawler agents from AlwaysBlue.Apps.json
        [Parameter(Mandatory = $false)]
        [System.String[]] $UserAgent,

        [Parameter(Mandatory = $false)]
        [System.Collections.Hashtable] $Headers,

        [Parameter(Mandatory = $false)]
        [ValidateRange(1, 600)]
        [System.Int32] $TimeoutSeconds = 60
    )

    begin {
        if (-not (Test-PSCore)) { Add-Type -AssemblyName "System.Net.Http" }
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor 3072

        $Handler = New-Object -TypeName "System.Net.Http.HttpClientHandler"
        $Handler.AllowAutoRedirect = $true
        $Handler.MaxAutomaticRedirections = 10
        if (Test-ProxyEnv) {
            $Proxy = New-Object -TypeName "System.Net.WebProxy" -ArgumentList $script:AlwaysBlueProxy, $true
            if (Test-ProxyEnv -Creds) { $Proxy.Credentials = $script:AlwaysBlueProxyCreds.GetNetworkCredential() } else { $Proxy.UseDefaultCredentials = $true }
            $Handler.Proxy = $Proxy
            $Handler.UseProxy = $true
        }
        $Client = New-Object -TypeName "System.Net.Http.HttpClient" -ArgumentList $Handler
        $Client.Timeout = [System.TimeSpan]::FromSeconds($TimeoutSeconds)

        if ($PSBoundParameters.ContainsKey("UserAgent")) { $Agents = @($UserAgent) }
        else { $Agents = @((Get-AlwaysBlueUserAgent)) + @($script:resourceStrings.UserAgent.Download) }
    }

    process {
        $Response = $null
        $Agent = $null
        $LastStatus = "no response"
        try {
            foreach ($Agent in $Agents) {
                $Request = New-Object -TypeName "System.Net.Http.HttpRequestMessage" -ArgumentList ([System.Net.Http.HttpMethod]::Get), $Uri
                # accept */* persuades some servers (FileZilla's) to serve the download rather than a page
                [void] $Request.Headers.TryAddWithoutValidation("Accept", "*/*")
                if ($PSBoundParameters.ContainsKey("Headers")) {
                    foreach ($Item in $Headers.GetEnumerator()) { [void] $Request.Headers.TryAddWithoutValidation([System.String] $Item.Key, [System.String] $Item.Value) }
                }
                if (-not [System.String]::IsNullOrEmpty($Agent)) { [void] $Request.Headers.TryAddWithoutValidation("User-Agent", $Agent) }
                Write-Verbose -Message "$($MyInvocation.MyCommand): GET $Uri as '$Agent'."
                $Response = $Client.SendAsync($Request, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                if ($Response.IsSuccessStatusCode) { break }
                $LastStatus = "$([System.Int32] $Response.StatusCode) $($Response.ReasonPhrase)"
                Write-Verbose -Message "$($MyInvocation.MyCommand): $LastStatus."
                $Response.Dispose()
                $Response = $null
            }
            if ($null -eq $Response) {
                throw "[AB2003] $Uri could not be resolved: $LastStatus."
            }

            $Final = $Response.RequestMessage.RequestUri
            if ($Final.AbsoluteUri -ne $Uri) { Write-Verbose -Message "$($MyInvocation.MyCommand): resolved to $($Final.AbsoluteUri)." }

            $Disposition = $null
            $Values = $null
            if ($Response.Content.Headers.TryGetValues("Content-Disposition", [ref] $Values)) { $Disposition = @($Values)[0] }
            $Filename = Get-AlwaysBlueContentDispositionFileName -Header $Disposition
            if ([System.String]::IsNullOrWhiteSpace($Filename)) { $Filename = Get-AlwaysBlueUriFileName -Uri $Final.AbsoluteUri }

            # PowerShell unwraps a Nullable<T> to the value or $null, so HasValue is never there to ask
            $Length = $null
            $RawLength = $Response.Content.Headers.ContentLength
            if ($null -ne $RawLength) { $Length = [System.Int64] $RawLength }
            $Modified = $null
            $RawModified = $Response.Content.Headers.LastModified
            if ($null -ne $RawModified) { $Modified = ([System.DateTimeOffset] $RawModified).LocalDateTime }
            $ContentType = $null
            if ($null -ne $Response.Content.Headers.ContentType) { $ContentType = $Response.Content.Headers.ContentType.MediaType }

            $PSObject = [PSCustomObject] @{
                Uri           = $Uri
                ResponseUri   = $Final
                Filename      = $Filename
                ContentLength = $Length
                ContentType   = $ContentType
                LastModified  = $Modified
                StatusCode    = [System.Int32] $Response.StatusCode
                UserAgent     = $Agent
            }
            Write-Output -InputObject $PSObject
        }
        catch [System.AggregateException] {
            throw "[AB2003] $Uri could not be resolved: $($_.Exception.InnerException.Message)"
        }
        finally {
            if ($null -ne $Response) { $Response.Dispose() }
        }
    }

    end {
        $Client.Dispose()
        $Handler.Dispose()
    }
}
