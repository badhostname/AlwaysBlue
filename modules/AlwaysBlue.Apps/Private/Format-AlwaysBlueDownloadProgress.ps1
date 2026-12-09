function Format-AlwaysBlueDownloadProgress {
    <#
        .SYNOPSIS
            The progress line of a download: "Downloading <name>: 4.2 of 12.0 MB (35%)", or the bytes so far when the
            size is not known. With -BytesPerSecond it adds the speed and the time left, as UniGetUI does:
            "Downloading <name>: 4.2 of 12.0 MB, 3.1 MB/s, about 3s left (35%)". The Acquire stage reads the
            percentage for the job's progress bar and drops the speed when no new line arrives for 2 seconds.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [System.String] $Name,
        [Parameter(Mandatory = $true)] [System.Int64] $Bytes,
        [Parameter(Mandatory = $false)] [System.Int64] $Total = -1,
        [Parameter(Mandatory = $false)] [System.Double] $BytesPerSecond = -1
    )
    $culture = [System.Globalization.CultureInfo]::InvariantCulture
    $mb = { param([System.Int64] $b) ([System.Double]$b / 1MB).ToString("0.0", $culture) }
    $rate = ""
    if ($BytesPerSecond -gt 0) {
        if ($BytesPerSecond -ge 1MB) { $rate = ", $(($BytesPerSecond / 1MB).ToString('0.0', $culture)) MB/s" }
        else { $rate = ", $([System.Math]::Max(1, [System.Math]::Round($BytesPerSecond / 1KB)).ToString('0', $culture)) KB/s" }
        if ($Total -gt $Bytes) {
            # Whole seconds, as the job cards show time: 3s, 1m 05s, 1h 02m.
            $left = [System.TimeSpan]::FromSeconds([System.Math]::Ceiling(($Total - $Bytes) / $BytesPerSecond))
            if ($left.TotalHours -ge 1) { $text = "{0}h {1:00}m" -f [System.Math]::Floor($left.TotalHours), $left.Minutes }
            elseif ($left.TotalMinutes -ge 1) { $text = "{0}m {1:00}s" -f [System.Math]::Floor($left.TotalMinutes), $left.Seconds }
            else { $text = "{0}s" -f [System.Math]::Floor($left.TotalSeconds) }
            $rate += ", about $text left"
        }
    }
    if ($Total -gt 0) {
        $percent = [System.Math]::Min(100, [System.Math]::Floor(100.0 * $Bytes / $Total))
        return "Downloading $($Name): $(& $mb $Bytes) of $(& $mb $Total) MB$rate ($percent%)"
    }
    return "Downloading $($Name): $(& $mb $Bytes) MB$rate"
}
