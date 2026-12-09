function Test-AlwaysBlueDownload {
    <#
        .SYNOPSIS
            Proves a downloaded installer before anything is packaged: size, SHA256, Authenticode signature and signer, the version it carries, optional Defender scan.

        .DESCRIPTION
            Checks run in order and the first failure throws an integrity error (AB3001 size, AB3002 hash, AB3003 signature, AB3004 signer,
            AB3005 installer version, AB3006 scan, AB3007 missing hash). With -QuarantinePath the file is moved there before throwing.
            Sha256Policy: IfProvided (default; compare when ExpectedSha256 is given), Required (fail without one), Pinned (must equal KnownSha256).
            RecordedSha256 is the hash this version had when it was first proven: a file that differs from it fails whatever the policy.
            InstallerVersion: the version inside the file (.msi, .exe, .dll, .msix, .appx and bundles; an .msp or archive carries
            none) against ExpectedVersion. Default: an .msi must match, other types are only reported. Required: every type must
            match. Warn or Ignore: for vendors whose installer never carries the version they publish.
            Authenticode: Required (default), Preferred (warn only) or None. SignerSubjects accept exact subjects or '~substring'.

        .EXAMPLE
            Test-AlwaysBlueDownload -Path C:\Temp\npp.exe -Authenticode Required -SignerSubjects '~Notepad++'
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Path,

        [Parameter(Mandatory = $false)]
        [System.String] $ExpectedSha256,

        [Parameter(Mandatory = $false)]
        [System.Int64] $ExpectedSize = 0,

        [Parameter(Mandatory = $false)]
        [System.String] $ExpectedVersion,

        [Parameter(Mandatory = $false)]
        [ValidateSet("IfProvided", "Required", "Pinned", "Ignore")]
        [System.String] $Sha256Policy = "IfProvided",

        # Whether the version the installer carries (an .msi's ProductVersion, an .exe or .dll's version resource, an
        # .msix's package version) must match ExpectedVersion: Default (an .msi must, others are only reported),
        # Required (any type must; AB3005 when it does not), Warn (a log line), Ignore (not compared).
        # Some vendors never keep it in step (Google Chrome's MSI).
        [Parameter(Mandatory = $false)]
        [ValidateSet("Default", "Required", "Warn", "Ignore")]
        [System.String] $InstallerVersion = "Default",

        [Parameter(Mandatory = $false)]
        [System.String] $KnownSha256,

        # The hash recorded when this version was first proven (the state store's, or the record beside the file):
        # the same version must give the same bytes, whatever the provider says today. A different file is AB3002.
        [Parameter(Mandatory = $false)]
        [System.String] $RecordedSha256,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Required", "Preferred", "None")]
        [System.String] $Authenticode = "Required",

        [Parameter(Mandatory = $false)]
        [System.String[]] $SignerSubjects = @(),

        [Parameter(Mandatory = $false)]
        [System.String[]] $SignerThumbprints = @(),

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $ScanWithDefender,

        [Parameter(Mandatory = $false)]
        [System.String] $QuarantinePath
    )

    function Stop-Integrity ($Code, $Message) {
        $suffix = ""
        if (-not [System.String]::IsNullOrWhiteSpace($QuarantinePath) -and (Test-Path -LiteralPath $Path -PathType "Leaf")) {
            try {
                if (-not (Test-Path -LiteralPath $QuarantinePath)) { New-Item -ItemType "Directory" -Path $QuarantinePath -Force | Out-Null }
                $dest = Join-Path -Path $QuarantinePath -ChildPath ([System.IO.Path]::GetFileName($Path))
                Move-Item -LiteralPath $Path -Destination $dest -Force
                $suffix = ". File quarantined at $dest"
            }
            catch { $suffix = ". Quarantine failed: $($_.Exception.Message)" }
        }
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code $Code -Message ($Message + $suffix) -Category "SecurityError" -TargetObject $Path))
    }

    if (-not (Test-Path -LiteralPath $Path -PathType "Leaf")) { Stop-Integrity "AB3001" "$Path is missing" }
    $info = Get-Item -LiteralPath $Path
    if ($info.Length -eq 0) { Stop-Integrity "AB3001" "$Path is empty" }
    if ($ExpectedSize -gt 0 -and $ExpectedSize -ne $info.Length) { Stop-Integrity "AB3001" "Size $($info.Length) differs from the provider's $ExpectedSize" }

    $sha = (Get-FileHash -LiteralPath $Path -Algorithm "SHA256").Hash.ToLowerInvariant()
    if (-not [System.String]::IsNullOrWhiteSpace($RecordedSha256) -and -not [System.String]::Equals($sha, $RecordedSha256.Trim(), [System.StringComparison]::OrdinalIgnoreCase)) {
        Stop-Integrity "AB3002" "SHA256 $sha differs from the $RecordedSha256 recorded when $(if ($ExpectedVersion) { "version $ExpectedVersion" } else { 'this version' }) was first verified: the same version must not change"
    }
    switch ($Sha256Policy) {
        "Pinned" {
            if (-not [System.String]::Equals($sha, ([System.String]$KnownSha256).Trim(), [System.StringComparison]::OrdinalIgnoreCase)) {
                Stop-Integrity "AB3002" "SHA256 $sha differs from the pinned $KnownSha256"
            }
        }
        "Required" {
            if ([System.String]::IsNullOrWhiteSpace($ExpectedSha256)) { Stop-Integrity "AB3007" "The provider published no SHA256 and the policy requires one" }
            if (-not [System.String]::Equals($sha, $ExpectedSha256.Trim(), [System.StringComparison]::OrdinalIgnoreCase)) { Stop-Integrity "AB3002" "SHA256 $sha differs from the provider's $ExpectedSha256" }
        }
        "Ignore" {
            if (-not [System.String]::IsNullOrWhiteSpace($ExpectedSha256) -and -not [System.String]::Equals($sha, $ExpectedSha256.Trim(), [System.StringComparison]::OrdinalIgnoreCase)) {
                Write-AlwaysBlueLog -Message "SHA256 $sha differs from the provider's $ExpectedSha256; not compared (Integrity.Sha256 is Ignore)" -Level "Warn"
            }
        }
        default {
            if (-not [System.String]::IsNullOrWhiteSpace($ExpectedSha256) -and -not [System.String]::Equals($sha, $ExpectedSha256.Trim(), [System.StringComparison]::OrdinalIgnoreCase)) {
                Stop-Integrity "AB3002" "SHA256 $sha differs from the provider's $ExpectedSha256"
            }
        }
    }

    $signatureStatus = $null; $signer = $null; $thumbprint = $null; $productCode = $null; $productVersion = $null
    $extension = $info.Extension.ToLowerInvariant()
    $signable = @(".exe", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".dll", ".ps1", ".cab") -contains $extension

    if ($Authenticode -eq "Required" -and -not $signable) {
        # A .zip, .7z or other archive carries no Authenticode signature, so "Required"
        # cannot be checked here. Say so instead of passing silently; the hash (and the
        # signed installer inside, once Prepare extracts it) are what prove it.
        $signatureStatus = "NotSignable"
        Write-AlwaysBlueLog -Message "Authenticode is Required but $extension files carry no signature; only the SHA256 vouches for $($info.Name). Set Integrity.Authenticode to None for this app, or Pinned SHA256 if the vendor's hash is stable." -Level "Warn"
    }

    if ($Authenticode -ne "None" -and $signable) {
        $sig = Get-AuthenticodeSignature -LiteralPath $Path
        $signatureStatus = [System.String]$sig.Status
        if ($null -ne $sig.SignerCertificate) { $signer = $sig.SignerCertificate.Subject; $thumbprint = $sig.SignerCertificate.Thumbprint }
        if ($signatureStatus -ne "Valid") {
            $msg = "Authenticode status is ${signatureStatus}: $($sig.StatusMessage)"
            if ($Authenticode -eq "Required") { Stop-Integrity "AB3003" $msg }
            Write-AlwaysBlueLog -Message $msg -Level "Warn"
        }
        elseif ($SignerSubjects.Count -gt 0 -or $SignerThumbprints.Count -gt 0) {
            $subjectOk = $false
            foreach ($s in $SignerSubjects) {
                if ($s.StartsWith("~")) { if (([System.String]$signer).IndexOf($s.Substring(1), [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { $subjectOk = $true } }
                elseif ([System.String]::Equals($signer, $s, [System.StringComparison]::OrdinalIgnoreCase)) { $subjectOk = $true }
            }
            $thumbOk = $false
            foreach ($t in $SignerThumbprints) { if ([System.String]::Equals($thumbprint, $t, [System.StringComparison]::OrdinalIgnoreCase)) { $thumbOk = $true } }
            if (-not $subjectOk -and -not $thumbOk) {
                $msg = "Signer '$signer' ($thumbprint) is not an accepted signer"
                if ($Authenticode -eq "Required") { Stop-Integrity "AB3004" $msg }
                Write-AlwaysBlueLog -Message $msg -Level "Warn"
            }
        }
    }

    $msi = $null
    if ($extension -eq ".msi") {
        try {
            $msi = Get-AlwaysBlueMsiProperty -Path $Path -Name "ProductCode", "ProductVersion"
            $productCode = $msi["ProductCode"]
            $productVersion = $msi["ProductVersion"]
        }
        catch { $msi = $null; Write-AlwaysBlueLog -Message "MSI properties could not be read: $($_.Exception.Message)" -Level "Warn" }
    }

    # The version the installer itself carries, whatever its type, against the discovered one.
    $carriedVersion = $null; $carriedFrom = $null
    $carried = @()
    if ($extension -ne ".msi" -or $null -ne $msi) {
        try { $carried = @(Get-AlwaysBlueInstallerVersion -Path $Path -MsiProperties $msi) }
        catch { Write-AlwaysBlueLog -Message "The version inside $($info.Name) could not be read: $($_.Exception.Message)" -Level "Warn" }
    }
    if ($carried.Count -gt 0) { $carriedVersion = $carried[0].Version; $carriedFrom = $carried[0].From }
    $expected = $null
    if ($InstallerVersion -ne "Ignore" -and $carried.Count -gt 0 -and -not [System.String]::IsNullOrWhiteSpace($ExpectedVersion)) {
        try { $expected = ConvertTo-AlwaysBlueVersion -Version $ExpectedVersion -Scheme "SystemVersion" } catch { $expected = $null }
    }
    if ($null -ne $expected) {
        # Compare the parts both have, so a missing trailing part is no difference (8.7.4 and 8.7.4.0, or an MSI's
        # three parts against four). An MSI ignores a fourth part, so its ProductVersion is read to three.
        # The file passes when any version it carries agrees (an .exe's ProductVersion or its FileVersion).
        $agrees = $false
        foreach ($c in $carried) {
            $parts = [long[]]@($c.Version.Split(".") | ForEach-Object { [System.Int64]::Parse($_) })
            $n = [System.Math]::Min($parts.Length, $expected.Parts.Length)
            if ($c.From -like "MSI*") { $n = [System.Math]::Min(3, $n) }
            $same = $true
            for ($i = 0; $i -lt $n; $i++) { if ($parts[$i] -ne $expected.Parts[$i]) { $same = $false; break } }
            if ($same) { $agrees = $true; break }
        }
        if (-not $agrees) {
            $listed = ($carried | ForEach-Object { "$($_.Version) ($($_.From))" }) -join ", "
            $msg = "$($info.Name) carries version $listed, which does not match the discovered version $ExpectedVersion"
            $enforce = $InstallerVersion -eq "Required" -or ($InstallerVersion -eq "Default" -and $extension -eq ".msi")
            if ($enforce) { Stop-Integrity "AB3005" "$msg. If the vendor never keeps it in step, set Integrity.InstallerVersion to Warn or Ignore" }
            $why = if ($InstallerVersion -eq "Warn") { "Integrity.InstallerVersion is Warn" } else { "only an MSI's version must match unless Integrity.InstallerVersion is Required" }
            Write-AlwaysBlueLog -Message "$msg; the discovered version is taken as right ($why)" -Level "Warn"
        }
    }

    if ($ScanWithDefender) {
        $mp = Join-Path -Path $env:ProgramFiles -ChildPath "Windows Defender\MpCmdRun.exe"
        if (Test-Path -LiteralPath $mp) {
            & $mp -Scan -ScanType 3 -File $Path -DisableRemediation | Out-Null
            if ($LASTEXITCODE -eq 2) { Stop-Integrity "AB3006" "Microsoft Defender reported a threat" }
            if ($LASTEXITCODE -ne 0) { Write-AlwaysBlueLog -Message "Defender scan exit code $LASTEXITCODE; treated as inconclusive" -Level "Warn" }
        }
        else { Write-AlwaysBlueLog -Message "Defender scan requested but MpCmdRun.exe was not found" -Level "Warn" }
    }

    New-AlwaysBlueResult -Status "Succeeded" -Detail "$($info.Name) verified ($($info.Length) bytes)" -Properties @{
        Path             = $info.FullName
        Sha256           = $sha
        Size             = $info.Length
        SignatureStatus  = $signatureStatus
        Signer           = $signer
        SignerThumbprint = $thumbprint
        ProductCode      = $productCode
        ProductVersion   = $productVersion
        InstallerVersion = $carriedVersion
        InstallerVersionFrom = $carriedFrom
    }
}
