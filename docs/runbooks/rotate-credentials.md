# Rotate credentials

Goal: replace a tenant secret, a certificate, an SMTP password or the GitHub
token without a secret ever landing in a file AlwaysBlue reads.

`alwaysblue.json` holds **references** only: `"ClientSecret": "secret:Intune-HoC"`,
`"Smtp": { "Credential": "secret:Smtp-AlwaysBlue" }`, `"GitHubToken": "secret:GitHub"`.
The `Secrets` block says where they live: `SecretManagement` (default: the
PowerShell SecretManagement vault named in `Secrets.Vault`), `Dpapi` (a file per
secret under `<data root>\State\secrets`, readable only by the account that
wrote it), `CredMan` (Windows Credential Manager) or `Environment` (an
environment variable with the secret's name). Run every command below **as the
account that runs AlwaysBlue** (the service account on a server), because
SecretStore, DPAPI and Credential Manager are per user.

## Tenant: client secret

1. In Entra ID, add a new client secret to the app registration (keep the old
   one until step 4).
2. Store it under the same reference name:
   - SecretManagement: `Set-Secret -Name Intune-HoC -Vault AlwaysBlue -Secret (Read-Host -AsSecureString)`
   - Dpapi: `Import-Module .\modules\AlwaysBlue.Pipeline; Set-AlwaysBlueSecret -Reference secret:Intune-HoC -Secret (Read-Host -AsSecureString) -Path <data root>\State\secrets`
3. Check without changing anything: `AlwaysBlueService run --name <a published app> --dry-run`
   (Wrapp validates with the new token).
4. Delete the old secret in Entra ID.

## Tenant: certificate

1. Request or renew the certificate; install it in `LocalMachine\My` on the
   runner (or `CurrentUser\My` for an interactive runner) with the private key
   readable by the AlwaysBlue account; upload the public part to the app
   registration.
2. Put the new thumbprint in `alwaysblue.json` → `Tenants[].CertThumbprint`
   (40 hex characters; `AlwaysBlueService health` refuses anything else).
3. Restart the service (it reads the config once at start) and run `--dry-run`.
4. Remove the old certificate from the app registration, then from the store.

## Managed identity

Nothing to rotate: the runner's identity gets its token from the platform.
Make sure the identity still has the Graph application permissions
(`DeviceManagementApps.ReadWrite.All`, `Group.Read.All`).

## SMTP password

Store the new password under `Smtp.Credential`'s reference name (same commands
as the client secret, with `-AsCredential` semantics handled by AlwaysBlue), then
`AlwaysBlueService notify-test --to you@example.com`.

## GitHub token

Create a new fine-grained token (public repositories, read-only), store it under
`GitHubToken`'s reference name, then `AlwaysBlueService discover --name <a GitHub app>`
should no longer report RateLimited.

## Code-signing certificate

Install the new certificate, change `Signing.CertThumbprint`, restart the
service; the next prepared bundle's scripts carry the new signature
(`Get-AuthenticodeSignature <bundle>\Script\InstallScript.ps1`).

## Check

- `AlwaysBlueService health` is green and names the config file in use.
- No secret value appears in `alwaysblue.json`, in any bundle's `Config.json`
  or in `Logs\`: the log redacts bearer tokens and the patterns in
  `Logging.SensitivePatterns` as a backstop, never as the design.
