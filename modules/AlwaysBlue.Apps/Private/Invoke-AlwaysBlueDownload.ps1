function Invoke-AlwaysBlueDownload {
    <#
        .SYNOPSIS
            Downloads a URI to a file, in 1 MB chunks, reporting progress on the information stream (tag
            AlwaysBlue.Progress) every 5% and at least once a second, with the speed and the time left.
            http, https and file URIs. Returns the number of bytes written.
            The caller downloads to a temporary name and moves the file into place once it is complete.
    #>
    [OutputType([System.Int64])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [System.String] $Uri,
        [Parameter(Mandatory = $true)] [System.String] $OutFile,
        [Parameter(Mandatory = $false)] [System.String] $UserAgent,
        [Parameter(Mandatory = $false)] [System.String] $Proxy,
        [Parameter(Mandatory = $false)] [System.Management.Automation.PSCredential] $ProxyCredential = [System.Management.Automation.PSCredential]::Empty,
        [Parameter(Mandatory = $false)] [System.String] $DisplayName
    )

    if ([System.String]::IsNullOrWhiteSpace($DisplayName)) { $DisplayName = [System.IO.Path]::GetFileName($OutFile) }
    $request = [System.Net.WebRequest]::Create($Uri)
    if ($request -is [System.Net.HttpWebRequest]) {
        if ($UserAgent) { $request.UserAgent = $UserAgent }
        $request.AllowAutoRedirect = $true
        $request.MaximumAutomaticRedirections = 10
        $request.AutomaticDecompression = [System.Net.DecompressionMethods]::None
        # A stalled connection fails instead of waiting forever (an unattended run must move on): a minute to answer,
        # two minutes without a byte. Both are transient errors, so a scheduled slot retries them.
        $request.Timeout = 60000
        $request.ReadWriteTimeout = 120000
    }
    if (-not [System.String]::IsNullOrWhiteSpace($Proxy)) {
        $webProxy = New-Object -TypeName System.Net.WebProxy -ArgumentList $Proxy, $true
        if ($ProxyCredential -ne [System.Management.Automation.PSCredential]::Empty) { $webProxy.Credentials = $ProxyCredential.GetNetworkCredential() }
        $request.Proxy = $webProxy
    }

    $response = $null; $stream = $null; $file = $null
    try {
        $response = $request.GetResponse()
        $total = $response.ContentLength
        $stream = $response.GetResponseStream()
        $file = [System.IO.File]::Create($OutFile)
        $buffer = New-Object -TypeName System.Byte[] -ArgumentList (1024 * 1024)
        [System.Int64] $done = 0
        $nextReport = 0
        # Speed as UniGetUI measures it: bytes over time, sampled at least half a second apart and smoothed
        # (each sample weighs 0.3), so one fast or slow chunk does not swing it.
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        [System.Int64] $sampleBytes = 0
        $sampleAt = 0.0
        $rate = -1.0
        $lastReportAt = 0.0
        Write-Information -MessageData (Format-AlwaysBlueDownloadProgress -Name $DisplayName -Bytes 0 -Total $total) -Tags "AlwaysBlue.Progress"
        while (($read = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $file.Write($buffer, 0, $read)
            $done += $read
            $now = $clock.Elapsed.TotalSeconds
            if ($now - $sampleAt -ge 0.5) {
                $sample = ($done - $sampleBytes) / ($now - $sampleAt)
                if ($rate -lt 0) { $rate = $sample } else { $rate = 0.3 * $sample + 0.7 * $rate }
                $sampleBytes = $done
                $sampleAt = $now
            }
            # A line every 5% (every 5 MB when the size is not known), and at least once a second so the speed stays current.
            $percent = if ($total -gt 0) { 100.0 * $done / $total } else { 0 }
            $step = ($total -gt 0 -and $percent -ge $nextReport) -or ($total -le 0 -and $done -ge $nextReport * 1MB)
            if ($step -or $now - $lastReportAt -ge 1.0) {
                Write-Information -MessageData (Format-AlwaysBlueDownloadProgress -Name $DisplayName -Bytes $done -Total $total -BytesPerSecond $rate) -Tags "AlwaysBlue.Progress"
                $lastReportAt = $now
                while ($step) {
                    $nextReport += 5
                    $step = ($total -gt 0 -and $percent -ge $nextReport) -or ($total -le 0 -and $done -ge $nextReport * 1MB)
                }
            }
        }
        Write-Information -MessageData (Format-AlwaysBlueDownloadProgress -Name $DisplayName -Bytes $done -Total ([System.Math]::Max($total, $done))) -Tags "AlwaysBlue.Progress"
        return $done
    }
    finally {
        if ($null -ne $file) { $file.Dispose() }
        if ($null -ne $stream) { $stream.Dispose() }
        if ($null -ne $response) { $response.Dispose() }
    }
}
