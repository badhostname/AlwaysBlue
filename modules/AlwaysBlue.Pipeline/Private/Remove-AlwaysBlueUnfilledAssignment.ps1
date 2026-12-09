function Remove-AlwaysBlueUnfilledAssignment {
    <#
        .SYNOPSIS
            Drops Intune package assignments whose GroupID is empty or still a literal {{placeholder}} (a template's {{EvalGroup}}
            when the policy names no evaluation group), so a publish never tries to resolve a group called "{{EvalGroup}}".
            Logs a warning per dropped assignment; returns how many were dropped.
    #>
    [OutputType([System.Int32])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle
    )

    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $intune = $config.Script.PSObject.Properties["IntunePackager"]
    if ($null -eq $intune -or $null -eq $intune.Value) { return 0 }
    $dropped = 0
    foreach ($pkg in @($intune.Value.Packages)) {
        if ($null -eq $pkg -or $null -eq $pkg.PSObject.Properties["Assignments"]) { continue }
        $keep = @(foreach ($a in @($pkg.Assignments)) {
            if ($null -eq $a) { continue }
            $type = [System.String]$a.Type
            $group = [System.String]$a.GroupID
            if ($type -eq "Group" -and ([System.String]::IsNullOrWhiteSpace($group) -or $group -match '\{\{')) {
                Write-AlwaysBlueLog -Message "Prepare: assignment '$($a.Label)' of '$($pkg.AppName)' dropped: no group ($(if ($group) { $group } else { 'empty' })); set the policy's evaluation group to assign it" -Level "Warn"
                $dropped++
                continue
            }
            $a
        })
        $pkg | Add-Member -NotePropertyName "Assignments" -NotePropertyValue $keep -Force
    }
    if ($dropped -gt 0) { Set-AlwaysBlueBundleConfig -Bundle $Bundle -Config $config }
    return $dropped
}
