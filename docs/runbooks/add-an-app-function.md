# Add an app function

Goal: AlwaysBlue can find the current version and download of an app that
Evergreen does not cover (a vendor page, a GitHub project, a file share).

An app function is Evergreen's own pattern: `Apps\Get-<Name>.ps1` returning
objects with `Version` and `URI` (plus `Sha256`, `Size`, `Architecture`,
`Channel`, `Type` when the vendor publishes them) and `Manifests\<Name>.json`
holding the settings, inside the `modules\AlwaysBlue.Apps` module.

## Steps (GUI)

1. Catalog view > *New custom app…*.
2. Pick the pattern that matches the vendor: GitHub release, GitLab release,
   SourceForge, a static URL (the download link never changes, the version
   comes from the file), an update API, or a file drop (a share where the
   vendor's files are dropped by hand).
3. Fill the fields the pattern asks for (repository, URL, which file types to
   match, how to read the version). The dialog scaffolds the function and the
   manifest and runs it once, so you see the versions it returns.
4. Mark it *Fragile* when it reads a web page rather than an API: fragile
   functions are kept out of unattended runs until a policy opts in.
5. *Add to Apps…* from the result, then follow [Onboard an app](onboard-an-app.md).

## Steps (console)

```powershell
Import-Module .\modules\AlwaysBlue.Apps
Get-AlwaysBlueAppPattern                                   # the patterns and their fields
New-AlwaysBlueApp -Name "VendorTool" -Pattern "GitHubRelease" -Application "Vendor Tool" `
    -Repository "vendor/tool" -MatchFileTypes "\.msi$"
Get-AlwaysBlueApp -Name "VendorTool"                        # must return Version and URI
```

Hand-written functions follow the same files: copy a similar one from the
Evergreen apps cache, rename the helper calls (`Invoke-EvergreenRestMethod`
becomes `Invoke-AlwaysBlueRestMethod` and so on) and keep the manifest beside
it. Never use `Invoke-Expression`; the analyzer refuses it.

When the vendor has no feed, three helpers of the module's own cover a
download page or a bare link (see `modules\AlwaysBlue.Apps\README.md`):
`Resolve-AlwaysBlueDownloadUri` follows a link to the installer and reads its
name, size and date without downloading it (`Apps\Get-AWSWickr.ps1` is the
example); `Get-AlwaysBlueWebVersion` reads a version from a page with a regex;
`Get-AlwaysBlueWebLink` picks a download link off a page. A function that reads
a page is *Fragile*.

## Check

- `Find-AlwaysBlueApp` lists the app; `Test-AlwaysBlueApp -Name <Name>` passes.
- `powershell -File tests\AlwaysBlue.Apps.Tests\Invoke-Tests.ps1` stays green.
- `AlwaysBlueService discover --name <Name> --alwaysblue` prints the candidates.
