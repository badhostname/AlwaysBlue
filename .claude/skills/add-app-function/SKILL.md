---
name: add-app-function
description: Scaffold, run and verify a new AlwaysBlue app function (an app Evergreen does not cover) in modules/AlwaysBlue.Apps. Use when the user asks to add a custom app, support a vendor Evergreen lacks, or write a Get-<Name> app function.
---

# Add an app function

An app function finds the current version and download of one app. It follows
Evergreen's pattern exactly: `modules/AlwaysBlue.Apps/Apps/Get-<Name>.ps1`
plus `Manifests/<Name>.json`, called through `Get-AlwaysBlueApp -Name <Name>`.
The technician-facing version of these steps is
`docs/runbooks/add-an-app-function.md`; keep the two in step.

## Prerequisites

- Windows PowerShell 5.1 (the module must stay 5.1-compatible).
- Pester 5 and PSScriptAnalyzer (installed by CI; locally `Install-Module Pester -MinimumVersion 5.5.0`).
- First check Evergreen does not already cover the app:
  `Import-Module .\reference\evergreen-module\Evergreen; Find-EvergreenApp -Name <word>`.

## Steps

1. Pick the pattern that fits the vendor. List them with their fields:

   ```powershell
   Import-Module .\modules\AlwaysBlue.Apps\AlwaysBlue.Apps.psd1 -Force
   Get-AlwaysBlueAppPattern
   ```

   Prefer an API (GitHub or GitLab release, an update feed) over reading a web
   page. A function that scrapes a page is **Fragile** and stays out of
   unattended runs until a policy opts in.

2. Scaffold it:

   ```powershell
   New-AlwaysBlueApp -Name "VendorTool" -Pattern "GitHubRelease" -Application "Vendor Tool" `
       -Repository "vendor/tool" -MatchFileTypes "\.msi$"
   ```

   `-Name` is PascalCase with no spaces; it names the script, the manifest and
   the App ID that app policies refer to.

3. Run it and read the output:

   ```powershell
   Get-AlwaysBlueApp -Name "VendorTool" | Format-List
   Test-AlwaysBlueApp -Name "VendorTool"
   ```

   Every object needs `Version` and `URI`. Add `Sha256`, `Size`,
   `Architecture`, `Channel`, `Type` when the vendor publishes them: a
   published hash lets the download be proven.

4. Hand-edit only if the pattern is not enough. Copy a similar function from
   the Evergreen apps cache (`reference/evergreen-apps`), rename Evergreen
   helpers to the AlwaysBlue ones (`Invoke-EvergreenRestMethod` becomes
   `Invoke-AlwaysBlueRestMethod`), keep the manifest beside it. For a vendor
   with no feed, the module's own helpers (`modules/AlwaysBlue.Apps/README.md`,
   "Helpers for a vendor without a feed"): `Resolve-AlwaysBlueDownloadUri`
   (a link's final address, file name, size and date, no download; see
   `Apps/Get-AWSWickr.ps1`), `Get-AlwaysBlueWebVersion` (a version read from
   a page with a regex) and `Get-AlwaysBlueWebLink` (a download link picked
   off a page). Mock them or `Invoke-AlwaysBlueWebRequest` in the Pester
   tests (`WebHelpers.Tests.ps1`, `Get-AWSWickr.Tests.ps1`); a new function
   needs an offline test of the object it returns.

5. Verify end to end:

   ```powershell
   powershell -File tests\AlwaysBlue.Apps.Tests\Invoke-Tests.ps1
   dotnet run --project src/AlwaysBlue.Host -- discover --name VendorTool --alwaysblue
   ```

6. Run `powershell -File scripts/Test-Change.ps1` and report its summary table.

## Execution expectations

- Do: keep Windows PowerShell 5.1 syntax; return objects, never write text;
  throw with an AB code (`[AB2003]` for a provider failure) on failure.
- Do not: use `Invoke-Expression` (the analyzer refuses it), hard-code a
  version, or download the installer inside the function (Acquire does that).
- Do not create the app policy (`catalog/<Name>.json`) unless asked; the user
  adds it from the Catalog with *Add to Apps*.
- If the vendor offers no stable machine-readable source, say so and stop
  rather than writing a brittle scraper.

## Output

- `modules/AlwaysBlue.Apps/Apps/Get-<Name>.ps1`
- `modules/AlwaysBlue.Apps/Manifests/<Name>.json`
- A short report: the pattern used, whether it is Fragile, a sample of the
  objects it returned, and the Test-Change summary.
