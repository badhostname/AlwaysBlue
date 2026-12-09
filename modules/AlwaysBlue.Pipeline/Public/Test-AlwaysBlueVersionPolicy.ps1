function Test-AlwaysBlueVersionPolicy {
    <#
        .SYNOPSIS
            Decides whether a discovered version is taken, given the version recorded for the app and the catalog's policy.

        .DESCRIPTION
            Verdicts: Take, Same, Downgrade (never taken), Ignored (on the Ignore list), MajorBlocked (Policy MinorAndPatch),
            MinorBlocked (Policy PatchOnly), AboveMax (Policy Pinned with Max), Unparsable. Never throws for a bad version; the verdict says so.

        .EXAMPLE
            Test-AlwaysBlueVersionPolicy -Candidate "9.0.0" -Current "8.8.1" -Policy MinorAndPatch
            Verdict MajorBlocked.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Candidate,

        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $Current,

        [Parameter(Mandatory = $false)]
        [ValidateSet("SystemVersion", "SemVer", "Pattern", "Date")]
        [System.String] $Scheme = "SystemVersion",

        [Parameter(Mandatory = $false)]
        [System.String] $Pattern,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Any", "MinorAndPatch", "PatchOnly", "Pinned")]
        [System.String] $Policy = "Any",

        [Parameter(Mandatory = $false)]
        [System.String] $Max,

        [Parameter(Mandatory = $false)]
        [System.String[]] $Ignore = @()
    )

    function New-Decision ($Verdict, $Reason, $CandidateObject) {
        [PSCustomObject]@{
            PSTypeName          = "AlwaysBlue.VersionDecision"
            Verdict             = $Verdict
            Reason              = $Reason
            Take                = ($Verdict -eq "Take")
            CandidateDotVersion = if ($null -ne $CandidateObject) { $CandidateObject.DotVersion } else { $null }
        }
    }

    foreach ($i in $Ignore) {
        if ([System.String]::Equals($i.Trim(), $Candidate.Trim(), [System.StringComparison]::OrdinalIgnoreCase)) {
            return (New-Decision "Ignored" "'$Candidate' is on the Ignore list" $null)
        }
    }

    try { $cand = ConvertTo-AlwaysBlueVersion -Version $Candidate -Scheme $Scheme -Pattern $Pattern }
    catch { return (New-Decision "Unparsable" ($_.Exception.Message -replace '^\[AB\d{4}\] ', '') $null) }

    $cur = $null
    if (-not [System.String]::IsNullOrWhiteSpace($Current)) {
        try { $cur = ConvertTo-AlwaysBlueVersion -Version $Current -Scheme $Scheme -Pattern $Pattern }
        catch { return (New-Decision "Unparsable" ("Recorded version is unparsable: " + ($_.Exception.Message -replace '^\[AB\d{4}\] ', '')) $cand) }
    }

    if ($Policy -eq "Pinned" -and -not [System.String]::IsNullOrWhiteSpace($Max)) {
        $maxOk = $true
        try { $null = ConvertTo-AlwaysBlueVersion -Version $Max -Scheme $Scheme -Pattern $Pattern } catch { $maxOk = $false }
        if ($maxOk -and (Compare-AlwaysBlueVersion -ReferenceVersion $Candidate -DifferenceVersion $Max -Scheme $Scheme -Pattern $Pattern) -gt 0) {
            return (New-Decision "AboveMax" "'$Candidate' is above the pinned maximum $Max" $cand)
        }
    }

    if ($null -eq $cur) { return (New-Decision "Take" "No version recorded yet" $cand) }

    $cmp = Compare-AlwaysBlueVersion -ReferenceVersion $Candidate -DifferenceVersion $Current -Scheme $Scheme -Pattern $Pattern
    if ($cmp -eq 0) { return (New-Decision "Same" "Already at this version" $cand) }
    if ($cmp -lt 0) { return (New-Decision "Downgrade" "'$Candidate' is lower than the recorded $Current" $cand) }

    $candMajor = if ($cand.Parts.Length -gt 0) { $cand.Parts[0] } else { 0L }
    $curMajor = if ($cur.Parts.Length -gt 0) { $cur.Parts[0] } else { 0L }
    $candMinor = if ($cand.Parts.Length -gt 1) { $cand.Parts[1] } else { 0L }
    $curMinor = if ($cur.Parts.Length -gt 1) { $cur.Parts[1] } else { 0L }
    if ($Policy -eq "MinorAndPatch" -and $candMajor -ne $curMajor) {
        return (New-Decision "MajorBlocked" "Major version change $curMajor -> $candMajor needs a technician" $cand)
    }
    if ($Policy -eq "PatchOnly" -and ($candMajor -ne $curMajor -or $candMinor -ne $curMinor)) {
        return (New-Decision "MinorBlocked" "Only patch updates are taken unattended ($Current -> $Candidate)" $cand)
    }
    return (New-Decision "Take" "Newer than $Current" $cand)
}
