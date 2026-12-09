function ConvertTo-AlwaysBlueChocolateyContent {
    <#
        .SYNOPSIS
            Picks the files that matter out of a package's file list: the install script, VERIFICATION.txt and
            the nuspec's dependencies. -Reader reads one file by its path in the package (forward slashes).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyCollection()]
        [System.String[]] $Names,

        [Parameter(Mandatory = $true)]
        [System.Management.Automation.ScriptBlock] $Reader,

        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [System.String] $Sha256
    )

    $files = @($Names | Where-Object { $_ -notmatch '^(_rels/|package/|\[Content_Types\])' } | Sort-Object)
    $script = $files | Where-Object { $_ -match '(?i)^tools/chocolateyinstall\.ps1$' } | Select-Object -First 1
    $verification = $files | Where-Object { $_ -match '(?i)^(legal|tools)/verification\.txt$' } | Select-Object -First 1
    $nuspec = $files | Where-Object { $_ -match '(?i)^[^/]+\.nuspec$' } | Select-Object -First 1

    $dependencies = [System.Collections.Generic.List[System.String]]::new()
    if ($nuspec) {
        try {
            $doc = [System.Xml.XmlDocument]::new()
            $doc.LoadXml((& $Reader $nuspec))
            foreach ($d in @($doc.SelectNodes("//*[local-name()='dependency']"))) {
                $depId = $d.GetAttribute("id")
                if ($depId) { $dependencies.Add($depId) }
            }
        }
        catch { Write-Verbose -Message "${nuspec}: unreadable ($($_.Exception.Message))" }
    }

    [PSCustomObject]@{
        Files         = $files
        InstallScript = if ($script) { & $Reader $script } else { $null }
        Verification  = if ($verification) { & $Reader $verification } else { $null }
        Dependencies  = $dependencies.ToArray()
        Sha256        = $Sha256
    }
}
