function Set-AlwaysBlueSecret {
    <#
        .SYNOPSIS
            Stores a secret for the Dpapi provider: <Path>\<name>.xml (Export-Clixml), readable only by the Windows account that
            wrote it, on the machine that wrote it. Run it as the account that runs AlwaysBlue (the service account), then refer
            to it as "secret:<name>" in alwaysblue.json with Secrets.Provider Dpapi.

        .EXAMPLE
            Set-AlwaysBlueSecret -Reference 'secret:intune-prod' -Secret (Read-Host -AsSecureString) -Path D:\AlwaysBlue\State\secrets

        .EXAMPLE
            Set-AlwaysBlueSecret -Reference 'secret:smtp' -Credential (Get-Credential svc-mail) -Path D:\AlwaysBlue\State\secrets
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false, DefaultParameterSetName = "Secret")]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Reference,

        [Parameter(Mandatory = $true, ParameterSetName = "Secret")]
        [System.Security.SecureString] $Secret,

        [Parameter(Mandatory = $true, ParameterSetName = "Credential")]
        [System.Management.Automation.PSCredential] $Credential,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Dpapi")]
        [System.String] $Provider = "Dpapi",

        [Parameter(Mandatory = $true)]
        [System.String] $Path
    )

    $m = [System.Text.RegularExpressions.Regex]::Match($Reference, '^secret:(?<name>.+)$')
    if (-not $m.Success -or [System.String]::IsNullOrWhiteSpace($m.Groups["name"].Value)) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "'$Reference' is not a secret reference: write 'secret:<name>'" -Category "InvalidData" -TargetObject $Reference))
    }
    $name = $m.Groups["name"].Value.Trim()
    if ($name.IndexOfAny([System.IO.Path]::GetInvalidFileNameChars()) -ge 0) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "'$Reference': the name must be usable as a file name for the $Provider provider" -Category "InvalidData" -TargetObject $Reference))
    }
    $object = if ($PSCmdlet.ParameterSetName -eq "Credential") { $Credential } else { $Secret }
    if ($null -eq $object -or ($object -is [System.Security.SecureString] -and $object.Length -eq 0)) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "'$Reference': the secret is empty" -Category "InvalidData" -TargetObject $Reference))
    }

    if (-not (Test-Path -LiteralPath $Path -PathType "Container")) { New-Item -ItemType "Directory" -Path $Path -Force | Out-Null }
    $file = Join-Path -Path $Path -ChildPath "$name.xml"
    $object | Export-Clixml -LiteralPath $file -Force -ErrorAction "Stop"
    $user = [System.Environment]::UserName
    Write-AlwaysBlueLog -Message "Secret '$Reference' stored at $file ($Provider, user $user)"
    New-AlwaysBlueResult -Status "Succeeded" -Detail "stored $Reference at $file for user $user" -Properties @{
        Reference = $Reference
        Provider  = $Provider
        Path      = $file
        Kind      = $PSCmdlet.ParameterSetName
    }
}
