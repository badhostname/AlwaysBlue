function Invoke-AlwaysBlueDiscoverScript {
    <#
        .SYNOPSIS
            Runs a policy's Source.AfterDiscover script over what the source returned, before the filter picks a candidate:
            drop a build, fix a version string from a vendor page, add a property to filter on, or look a version up
            with winget. The script gets $Candidates (the objects, Evergreen-shaped) and $AlwaysBlue (Name, Source,
            SourceApp, CatalogDir) and returns the objects to select from; returning nothing keeps them all.

        .DESCRIPTION
            Inline PowerShell, or File relative to the catalog folder (else its own path). Runs under
            $ErrorActionPreference = 'Stop'; a script that throws fails discovery with AB2003 (a provider error, so the
            app goes Degraded after three), never silently. Objects the script returns need at least Version and URI.

        .EXAMPLE
            $all = Get-AlwaysBlueApp -Name VendorTool
            $all = Invoke-AlwaysBlueDiscoverScript -Candidates $all -Inline '$Candidates | Where-Object { $_.Type -eq "msi" }' -Name VendorTool
    #>
    [OutputType([System.Object[]])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [AllowEmptyCollection()] [AllowNull()] [System.Object[]] $Candidates,
        [Parameter(Mandatory = $false)] [System.String] $Inline,
        [Parameter(Mandatory = $false)] [System.String] $File,
        [Parameter(Mandatory = $false)] [System.String] $CatalogDir,
        [Parameter(Mandatory = $false)] [System.String] $Name,
        [Parameter(Mandatory = $false)] [System.String] $Source,
        [Parameter(Mandatory = $false)] [System.String] $SourceApp
    )

    $items = @($Candidates | Where-Object { $null -ne $_ })
    if ([System.String]::IsNullOrWhiteSpace($Inline) -and [System.String]::IsNullOrWhiteSpace($File)) { return [System.Object[]]$items }
    if (-not [System.String]::IsNullOrWhiteSpace($Inline)) { $body = $Inline }
    else {
        $candidatesPaths = @()
        if (-not [System.String]::IsNullOrWhiteSpace($CatalogDir)) { $candidatesPaths += (Join-Path -Path $CatalogDir -ChildPath $File) }
        $candidatesPaths += $File
        $path = $candidatesPaths | Where-Object { Test-Path -LiteralPath $_ -PathType "Leaf" } | Select-Object -First 1
        if ($null -eq $path) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4001" -Message "Source.AfterDiscover script not found beside the catalog or at its path: $File" -Category "ObjectNotFound"))
        }
        $body = Get-Content -LiteralPath $path -Raw
    }

    $AlwaysBlue = @{ Name = $Name; Source = $Source; SourceApp = $SourceApp; CatalogDir = $CatalogDir }
    $block = [scriptblock]::Create("param(`$Candidates, `$AlwaysBlue)`n`$ErrorActionPreference = 'Stop'`n" + $body)
    try { $output = @(& $block $items $AlwaysBlue | Where-Object { $null -ne $_ }) }
    catch {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2003" -Message "Source.AfterDiscover script failed: $($_.Exception.Message)" -Category "InvalidResult"))
    }
    if ($output.Count -eq 0) { return [System.Object[]]$items }
    foreach ($o in $output) {
        if ($null -eq $o.PSObject.Properties["Version"] -or $null -eq $o.PSObject.Properties["URI"]) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2003" -Message "Source.AfterDiscover script returned an object without Version and URI" -Category "InvalidResult"))
        }
    }
    Write-AlwaysBlueLog -Message "AfterDiscover script: $($items.Count) candidate(s) in, $($output.Count) out"
    return [System.Object[]]$output
}
