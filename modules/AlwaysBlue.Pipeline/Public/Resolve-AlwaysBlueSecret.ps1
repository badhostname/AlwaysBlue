function Resolve-AlwaysBlueSecret {
    <#
        .SYNOPSIS
            Turns a "secret:<name>" reference from alwaysblue.json into the secret itself, as a SecureString (or a PSCredential
            with -AsCredential). Secrets are never literal in configuration: anything that does not start with "secret:" is an error.

        .DESCRIPTION
            Providers (alwaysblue.json's Secrets.Provider):
            - SecretManagement: Get-Secret -Name <name> [-Vault <Vault>] (Microsoft.PowerShell.SecretManagement and a vault
              extension must be installed and registered for the account that runs AlwaysBlue).
            - Environment: the environment variable <name>.
            - Dpapi: <Path>\<name>.xml written by Set-AlwaysBlueSecret (Export-Clixml, DPAPI-protected for the user who wrote it,
              Windows PowerShell 5.1 and PowerShell 7). <Path> is Secrets.Path, else <DataRoot>\State\secrets.
            - CredMan: the generic credential <name> in the Windows Credential Manager of the current user.

            A missing secret, vault or provider is AB9003 / AB9007 naming the reference and the provider, never the value.
            Strings and SecureStrings come back as a SecureString; a PSCredential stored in a vault keeps its user name.

        .PARAMETER Reference
            "secret:<name>".

        .PARAMETER AsCredential
            Return a PSCredential: -UserName, else the stored credential's user name, else the secret name.

        .EXAMPLE
            Resolve-AlwaysBlueSecret -Reference 'secret:intune-prod' -Provider SecretManagement -Vault AlwaysBlue

        .EXAMPLE
            Resolve-AlwaysBlueSecret -Reference 'secret:smtp' -Provider Dpapi -Path D:\AlwaysBlue\State\secrets -AsCredential -UserName svc-mail
    #>
    [OutputType([System.Security.SecureString], [System.Management.Automation.PSCredential])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Reference,

        [Parameter(Mandatory = $false)]
        [ValidateSet("SecretManagement", "Environment", "Dpapi", "CredMan")]
        [System.String] $Provider = "SecretManagement",

        [Parameter(Mandatory = $false)]
        [System.String] $Vault,

        [Parameter(Mandatory = $false)]
        [System.String] $Path,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $AsCredential,

        [Parameter(Mandatory = $false)]
        [System.String] $UserName
    )

    $m = [System.Text.RegularExpressions.Regex]::Match($Reference, '^secret:(?<name>.+)$')
    if (-not $m.Success -or [System.String]::IsNullOrWhiteSpace($m.Groups["name"].Value)) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "'$Reference' is not a secret reference: secrets are never literal in configuration, write 'secret:<name>' and store the value with the $Provider provider" -Category "InvalidData" -TargetObject $Reference))
    }
    $name = $m.Groups["name"].Value.Trim()
    $where = switch ($Provider) {
        "SecretManagement" { if ($Vault) { "vault '$Vault'" } else { "the default vault" } }
        "Environment" { "environment variable '$name'" }
        "Dpapi" { "$Path\$name.xml" }
        "CredMan" { "Windows Credential Manager entry '$name'" }
    }

    $value = $null
    $foundUser = ""
    switch ($Provider) {
        "SecretManagement" {
            if (-not (Get-Command -Name "Get-Secret" -ErrorAction "SilentlyContinue")) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9007" -Message "secret '$Reference' cannot be read: Microsoft.PowerShell.SecretManagement is not installed for this account (Install-Module Microsoft.PowerShell.SecretManagement plus a vault extension), or choose another Secrets.Provider" -Category "NotInstalled" -TargetObject $Reference))
            }
            $get = @{ Name = $name; ErrorAction = "Stop" }
            if ($Vault) { $get["Vault"] = $Vault }
            try { $value = Get-Secret @get }
            catch {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "secret '$Reference' could not be read from $where (provider SecretManagement): $($_.Exception.Message)" -Category "ObjectNotFound" -TargetObject $Reference -InnerException $_.Exception))
            }
            if ($null -eq $value) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "secret '$Reference' not found in $where (provider SecretManagement)" -Category "ObjectNotFound" -TargetObject $Reference))
            }
        }
        "Environment" {
            $raw = [System.Environment]::GetEnvironmentVariable($name)
            if ([System.String]::IsNullOrEmpty($raw)) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "secret '$Reference' is not set: $where is empty for this process (provider Environment)" -Category "ObjectNotFound" -TargetObject $Reference))
            }
            $value = ConvertTo-AlwaysBlueSecureString -Value $raw
            $raw = $null
        }
        "Dpapi" {
            if ([System.String]::IsNullOrWhiteSpace($Path)) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "secret '$Reference': the Dpapi provider needs -Path, the folder of <name>.xml files (Secrets.Path, by default <DataRoot>\State\secrets)" -Category "InvalidArgument" -TargetObject $Reference))
            }
            $file = Join-Path -Path $Path -ChildPath "$name.xml"
            if (-not (Test-Path -LiteralPath $file -PathType "Leaf")) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "secret '$Reference' not found: $file does not exist (provider Dpapi; store it with Set-AlwaysBlueSecret as the account that runs AlwaysBlue)" -Category "ObjectNotFound" -TargetObject $Reference))
            }
            try { $value = Import-Clixml -LiteralPath $file -ErrorAction "Stop" }
            catch {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "secret '$Reference' in $file could not be read (provider Dpapi: the file only opens for the user who wrote it; run Set-AlwaysBlueSecret as the account that runs AlwaysBlue): $($_.Exception.Message)" -Category "InvalidData" -TargetObject $Reference -InnerException $_.Exception))
            }
        }
        "CredMan" {
            $entry = $null
            try { $entry = Get-AlwaysBlueCredManSecret -Name $name }
            catch {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9007" -Message "secret '$Reference': the CredMan provider is not available here: $($_.Exception.Message)" -Category "NotImplemented" -TargetObject $Reference -InnerException $_.Exception))
            }
            if ($null -eq $entry) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "secret '$Reference' not found: no generic credential '$name' in the Windows Credential Manager of this user (provider CredMan)" -Category "ObjectNotFound" -TargetObject $Reference))
            }
            $value = $entry.Secret
            $foundUser = [System.String]$entry.UserName
        }
    }

    $secure = $null
    $credential = $null
    if ($value -is [System.Management.Automation.PSCredential]) { $credential = $value; $secure = $value.Password }
    elseif ($value -is [System.Security.SecureString]) { $secure = $value }
    elseif ($value -is [System.String]) { $secure = ConvertTo-AlwaysBlueSecureString -Value $value; $value = $null }
    elseif ($value -is [System.Byte[]]) { $secure = ConvertTo-AlwaysBlueSecureString -Value ([System.Text.Encoding]::UTF8.GetString([System.Byte[]]$value)); $value = $null }
    else {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "secret '$Reference' from $where has a type AlwaysBlue cannot use ($($value.GetType().Name)); store a string, a SecureString or a PSCredential (provider $Provider)" -Category "InvalidData" -TargetObject $Reference))
    }
    if ($null -eq $secure -or $secure.Length -eq 0) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "secret '$Reference' from $where is empty (provider $Provider)" -Category "InvalidData" -TargetObject $Reference))
    }

    if ($AsCredential) {
        $user = if (-not [System.String]::IsNullOrWhiteSpace($UserName)) { $UserName }
        elseif ($null -ne $credential -and $credential.UserName) { $credential.UserName }
        elseif (-not [System.String]::IsNullOrWhiteSpace($foundUser)) { $foundUser }
        else { $name }
        return [System.Management.Automation.PSCredential]::new($user, $secure)
    }
    $secure
}
