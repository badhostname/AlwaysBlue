function Test-AlwaysBlueDownloadCheck {
    <#
        .SYNOPSIS
            Runs a policy's Integrity.Checks against a verified download: the version written inside it (TextVersion,
            FileVersion), the hash or signature of a file inside an archive (Hash, Signature), or a script (Script).

        .DESCRIPTION
            Each check is a verb with a file per verb under Private\Checks (Invoke-AlwaysBlueCheck<Verb>, the Prepare steps'
            pattern). A verb that finds a version compares it with the discovered one; OnMismatch says what then: Fail
            (AB3008, the download is quarantined like any integrity failure), Warn, or Adopt (the version found becomes
            the version of record; two checks adopting different versions fail). A check is built from the policy
            (Do, In, Archive, Pattern, Property, Value, Scheme, OnMismatch, Inline, File, Comment); In and Archive are
            globs relative to the download's folder, or to the archive's contents once Archive names one (extracted to
            StagingPath once per archive). An empty In means the download itself.
            Returns Status, Detail, AdoptedVersion (or $null) and Findings (one per check: Do, In, Found, Outcome, Message).

        .EXAMPLE
            Test-AlwaysBlueDownloadCheck -Path C:\dl\chrome.zip -Version 141.0.7390.66 -StagingPath C:\stage -Checks @(
                @{ Do = 'TextVersion'; Archive = '*.zip'; In = 'VERSION.file'; Pattern = '(\d+(\.\d+){3})'; OnMismatch = 'Fail' })
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [System.String] $Path,
        [Parameter(Mandatory = $true)] [AllowEmptyCollection()] [System.Object[]] $Checks,
        [Parameter(Mandatory = $false)] [System.String] $Version,
        [Parameter(Mandatory = $false)] [System.String] $DotVersion,
        [Parameter(Mandatory = $false)] [ValidateSet("SystemVersion", "SemVer", "Pattern", "Date")] [System.String] $Scheme = "SystemVersion",
        [Parameter(Mandatory = $false)] [System.String] $Pattern,
        [Parameter(Mandatory = $true)] [System.String] $StagingPath,
        [Parameter(Mandatory = $false)] [System.String] $QuarantinePath,
        [Parameter(Mandatory = $false)] [System.Collections.IDictionary] $Context = @{}
    )

    if (-not (Test-Path -LiteralPath $Path -PathType "Leaf")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB3001" -Message "$Path is missing" -Category "ObjectNotFound" -TargetObject $Path))
    }
    $ctx = @{
        Path       = (Get-Item -LiteralPath $Path).FullName
        Folder     = [System.IO.Path]::GetDirectoryName((Get-Item -LiteralPath $Path).FullName)
        Staging    = $StagingPath
        Version    = $Version
        DotVersion = $DotVersion
        Scheme     = $Scheme
        Pattern    = $Pattern
        Extracted  = @{}
    }
    foreach ($k in $Context.Keys) { $ctx[[System.String]$k] = $Context[$k] }

    $findings = [System.Collections.Generic.List[System.Object]]::new()
    $adopted = $null
    $adoptedBy = $null
    $index = 0
    foreach ($check in $Checks) {
        $index++
        if ($null -eq $check) { continue }
        $verb = Get-AlwaysBlueStepValue -Step $check -Name "Do"
        if ([System.String]::IsNullOrWhiteSpace($verb)) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4001" -Message "Integrity.Checks[$($index - 1)] has no Do verb" -Category "InvalidData"))
        }
        $function = "Invoke-AlwaysBlueCheck$verb"
        if (-not (Get-Command -Name $function -ErrorAction "SilentlyContinue")) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4001" -Message "Integrity.Checks[$($index - 1)]: unknown verb '$verb' (TextVersion, FileVersion, Hash, Signature, Script)" -Category "InvalidData"))
        }
        $in = Get-AlwaysBlueStepValue -Step $check -Name "In"
        $label = "$verb$(if ($in) { " $in" })"
        $onMismatch = Get-AlwaysBlueStepValue -Step $check -Name "OnMismatch"
        if ([System.String]::IsNullOrWhiteSpace($onMismatch)) { $onMismatch = "Fail" }
        if (@("Fail", "Warn", "Adopt") -notcontains $onMismatch) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4001" -Message "Integrity.Checks[$($index - 1)]: OnMismatch '$onMismatch' is not Fail, Warn or Adopt" -Category "InvalidData"))
        }

        try { $found = & $function -Check $check -Context $ctx }
        catch {
            $message = $_.Exception.Message
            Stop-AlwaysBlueCheck -Path $ctx.Path -QuarantinePath $QuarantinePath -Code "AB3008" -Message "Check $label failed: $message" -Cmdlet $PSCmdlet
        }
        $found = if ($null -eq $found) { $null } else { ([System.String]$found).Trim() }
        if ([System.String]::IsNullOrWhiteSpace($found)) {
            $findings.Add([PSCustomObject]@{ 'Do' = $verb; 'In' = $in; Found = $null; Outcome = "Passed"; Message = "$label passed" })
            continue
        }

        # A version was found: the same as discovered, or not.
        $same = $false
        if (-not [System.String]::IsNullOrWhiteSpace($Version)) {
            try { $same = (Compare-AlwaysBlueVersion -ReferenceVersion $found -DifferenceVersion $Version -Scheme $Scheme -Pattern $Pattern) -eq 0 }
            catch { $same = [System.String]::Equals($found, $Version, [System.StringComparison]::OrdinalIgnoreCase) }
        }
        if ($same) {
            $findings.Add([PSCustomObject]@{ 'Do' = $verb; 'In' = $in; Found = $found; Outcome = "Passed"; Message = "$label found $found, the discovered version" })
            continue
        }
        $diff = "$label found version $found; $(if ($Version) { "the discovered version is $Version" } else { 'no version was discovered' })"
        switch ($onMismatch) {
            "Fail" { Stop-AlwaysBlueCheck -Path $ctx.Path -QuarantinePath $QuarantinePath -Code "AB3008" -Message $diff -Cmdlet $PSCmdlet }
            "Warn" {
                Write-AlwaysBlueLog -Message "$diff (OnMismatch is Warn)" -Level "Warn"
                $findings.Add([PSCustomObject]@{ 'Do' = $verb; 'In' = $in; Found = $found; Outcome = "Warned"; Message = $diff })
            }
            "Adopt" {
                if ($null -ne $adopted -and -not [System.String]::Equals($adopted, $found, [System.StringComparison]::OrdinalIgnoreCase)) {
                    Stop-AlwaysBlueCheck -Path $ctx.Path -QuarantinePath $QuarantinePath -Code "AB3008" -Message "$label found version $found but $adoptedBy found $adopted; the checks disagree" -Cmdlet $PSCmdlet
                }
                $adopted = $found
                $adoptedBy = $label
                $findings.Add([PSCustomObject]@{ 'Do' = $verb; 'In' = $in; Found = $found; Outcome = "Adopted"; Message = "$diff; $found is the version of record" })
            }
        }
    }

    $detail = if ($findings.Count -eq 0) { "no checks" } elseif ($null -ne $adopted) { "$($findings.Count) check(s); version $adopted adopted" } else { "$($findings.Count) check(s) passed" }
    New-AlwaysBlueResult -Status "Succeeded" -Detail $detail -Properties @{
        AdoptedVersion = $adopted
        Findings       = $findings.ToArray()
    }
}
