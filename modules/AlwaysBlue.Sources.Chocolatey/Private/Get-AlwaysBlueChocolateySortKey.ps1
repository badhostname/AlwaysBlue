function Get-AlwaysBlueChocolateySortKey {
    <#
        .SYNOPSIS
            A string that sorts package versions in version order: 26.10.0 after 26.9.0, a release after its pre-release.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $Version
    )

    $main, $pre = $Version -split '-', 2
    $parts = foreach ($p in ($main -split '\.')) {
        $n = 0L
        if ([System.Int64]::TryParse($p, [ref]$n)) { $n.ToString("D12") } else { $p.ToLowerInvariant().PadLeft(12, '0') }
    }
    $key = ($parts + @("000000000000") * [System.Math]::Max(0, 4 - @($parts).Count)) -join "."
    # A release (.1) sorts after any pre-release (.0<label>). Digits, because Sort-Object compares by culture,
    # which skips punctuation such as - and ~.
    if ($pre) { "$key.0$($pre.ToLowerInvariant())" } else { "$key.1" }
}
