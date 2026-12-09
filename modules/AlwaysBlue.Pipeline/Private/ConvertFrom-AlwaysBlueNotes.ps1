function ConvertFrom-AlwaysBlueNotes {
    <#
        .SYNOPSIS
            Reads AlwaysBlue's lineage out of an Intune app's Notes. Wrapp.Packager writes Notes as JSON (CreatedBy, Guid, Date)
            and folds the package's Notes text into its Note key, so AlwaysBlue's own JSON (AlwaysBlueId, AlwaysBlueVersion, Note)
            arrives nested there; top-level keys are read too. Returns AlwaysBlueId, AlwaysBlueVersion, Note (the free text),
            IsJson and Raw (the parsed object, or $null).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $Notes
    )

    $result = [PSCustomObject]@{ AlwaysBlueId = ""; AlwaysBlueVersion = ""; Note = ""; IsJson = $false; Raw = $null }
    if ([System.String]::IsNullOrWhiteSpace($Notes)) { return $result }

    $outer = $null
    if ($Notes.TrimStart().StartsWith("{")) {
        try { $outer = $Notes | ConvertFrom-Json -ErrorAction "Stop" } catch { $outer = $null }
    }
    if ($null -eq $outer -or $outer -isnot [System.Management.Automation.PSCustomObject]) {
        $result.Note = $Notes
        return $result
    }
    $result.IsJson = $true
    $result.Raw = $outer

    $inner = $null
    $outerNote = if ($null -ne $outer.PSObject.Properties["Note"] -and $null -ne $outer.Note) { [System.String]$outer.Note } else { "" }
    if ($outerNote.TrimStart().StartsWith("{")) {
        try { $inner = $outerNote | ConvertFrom-Json -ErrorAction "Stop" } catch { $inner = $null }
        if ($null -ne $inner -and $inner -isnot [System.Management.Automation.PSCustomObject]) { $inner = $null }
    }
    foreach ($source in @($outer, $inner)) {
        if ($null -eq $source) { continue }
        if ($null -ne $source.PSObject.Properties["AlwaysBlueId"] -and $source.AlwaysBlueId) { $result.AlwaysBlueId = [System.String]$source.AlwaysBlueId }
        if ($null -ne $source.PSObject.Properties["AlwaysBlueVersion"] -and $source.AlwaysBlueVersion) { $result.AlwaysBlueVersion = [System.String]$source.AlwaysBlueVersion }
    }
    $result.Note = if ($null -ne $inner) {
        if ($null -ne $inner.PSObject.Properties["Note"] -and $null -ne $inner.Note) { [System.String]$inner.Note } else { "" }
    }
    else { $outerNote }
    return $result
}
