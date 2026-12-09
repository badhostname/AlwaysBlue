# AlwaysBlue: adapted from the HoC UpdaterCore.ps1 Get-Version function (Nik Brideau, Gordon Martin).
function Get-AlwaysBlueWebVersion {
    <#
        .SYNOPSIS
            Reads a version from text, or from the content of a web page, with a regular expression. Evergreen reads
            versions from feeds and APIs; this is for a vendor that only names the version on a page (an app function
            that reads a page is marked Fragile in its manifest). The pattern's first capture group is the version; a
            pattern with no group uses the whole match. Returns the first match in each string, or every distinct match
            in page order with -All, and nothing when none matches.

        .EXAMPLE
            Get-AlwaysBlueWebVersion -String "tool_1.2.3_setup.exe"
            1.2.3

        .EXAMPLE
            Get-AlwaysBlueWebVersion -Uri "https://vendor.example.com/download" -Pattern "Current release: (\d+(?:\.\d+)+)"
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false, DefaultParameterSetName = "String")]
    param (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ParameterSetName = "String")]
        [AllowEmptyString()]
        [System.String[]] $String,

        [Parameter(Mandatory = $true, ParameterSetName = "Uri")]
        [ValidatePattern("^https?://")]
        [System.String] $Uri,

        [Parameter(Mandatory = $false, ParameterSetName = "Uri")]
        [System.Collections.Hashtable] $Headers,

        [Parameter(Mandatory = $false, ParameterSetName = "Uri")]
        [System.String] $UserAgent,

        [Parameter(Mandatory = $false, Position = 1)]
        [ValidateNotNullOrEmpty()]
        [System.String] $Pattern = "((?:\d+\.)+\d+)",

        # "-", "_" and "+" become "." before matching, for a vendor that writes 1_2_3 or 1-2-3
        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $ReplaceWithDot,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $All
    )

    process {
        if ($PSCmdlet.ParameterSetName -eq "Uri") {
            $params = @{
                Uri          = $Uri
                ReturnObject = "Content"
            }
            if ($PSBoundParameters.ContainsKey("Headers")) { $params.Headers = $Headers }
            if ($PSBoundParameters.ContainsKey("UserAgent")) { $params.UserAgent = $UserAgent }
            Write-Verbose -Message "$($MyInvocation.MyCommand): reading $Uri."
            $String = @([System.String](Invoke-AlwaysBlueWebRequest @params))
        }

        foreach ($Text in $String) {
            if ([System.String]::IsNullOrEmpty($Text)) { continue }
            if ($ReplaceWithDot) { $Text = $Text.Replace("-", ".").Replace("_", ".").Replace("+", ".") }
            $Seen = New-Object -TypeName "System.Collections.Generic.HashSet[System.String]"
            foreach ($Found in [System.Text.RegularExpressions.Regex]::Matches($Text, $Pattern)) {
                if ($Found.Groups.Count -gt 1) { $Value = $Found.Groups[1].Value } else { $Value = $Found.Value }
                if ([System.String]::IsNullOrWhiteSpace($Value)) { continue }
                if ($Seen.Add($Value)) { Write-Output -InputObject $Value }
                if (-not $All) { break }
            }
            if ($Seen.Count -eq 0) {
                Write-Verbose -Message "$($MyInvocation.MyCommand): no version matches '$Pattern'."
            }
        }
    }
}
