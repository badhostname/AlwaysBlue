# AlwaysBlue.Sources.Store

Microsoft Store apps as a source. Intune's **Microsoft Store app (new)** type
(`winGetApp` in Graph) installs a Store app from the Store and keeps it up to
date, so there is nothing to download or package. AlwaysBlue only needs to
know the app well enough to add it to Intune once and assign it to the
evaluation group. This module reads that from the Store's public catalog
(StoreEdge, the service winget's `msstore` source uses).

```powershell
Import-Module .\modules\AlwaysBlue.Sources.Store\AlwaysBlue.Sources.Store.psd1
Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ | Format-List
```

In an app policy: `"Source": { "Provider": "Store", "App": "9WZDNCRFJ3PZ" }`.
The product ID is the end of the app's Store page address
(`apps.microsoft.com/detail/9WZDNCRFJ3PZ`).

## What it returns

One object per app:

| Property | From |
| --- | --- |
| `Version` | the Store's version (Win32 apps in the Store, `XP...` IDs); for Store-only apps, which say `Unknown`, the day the listing was last updated (`2026.10.5`) |
| `VersionSource`, `StoreVersion` | `Store` or `UpdateDate`; the Store's own text |
| `PackageIdentifier` | the product ID, upper case: what Intune takes |
| `PackageName`, `Publisher`, `Description` | the listing's default locale (the short description when there is one) |
| `Scope` | `machine` when an installer installs machine-wide, else `user`: Publish installs as system or as the user accordingly |
| `IconUrl` | a square logo or tile of at least 300 px from the listing |
| `InformationUrl`, `PrivacyUrl` | the publisher's and the privacy page |
| `Type`, `Architecture`, `URI` | `msstore`, `neutral`, the Store page (never downloaded) |
| `Date` | the listing's last update |

## In the pipeline

The registry (`SourceKinds.Store`) says this source **downloads nothing**:
Acquire, Prepare and Package skip, and Publish calls
`Publish-AlwaysBlueStoreApp` (AlwaysBlue.Pipeline) instead of Wrapp:

1. it signs in to each tenant as the Win32 publish does;
2. it looks for a Store app with the same product ID and reuses it (never a
   duplicate);
3. otherwise it creates the app (name, publisher, description, icon, install
   context, AlwaysBlue's lineage in Notes);
4. it assigns the policy's evaluation group (name or id) with its intent,
   unless the group is assigned already.

A dry run (`--dry-run`) signs in and reads, and changes nothing. The tenants
are the policy's `Publish.Intune.Tenants`, or every tenant in
`alwaysblue.json`. The Graph writes need `DeviceManagementApps.ReadWrite.All`
on the app registration Intune is signed in with.

A later version (a changed listing) finds the app already there and only
checks the assignment: Intune does the updating.

## Network

Two GETs per check, no key and no sign-in:
`storeedgefd.dsx.mp.microsoft.com/v9.0/packageManifests/<id>` and
`.../products/<id>?market=US&locale=en-us`. A product that does not exist is
404, reported as AB2001. Without the listing a Win32 Store app is still read
(no icon); a Store-only app needs it for its version (AB2004).
`-ManifestPath` reads saved answers (`<id>.manifest.json`, `<id>.product.json`)
instead: the tests use `tests/AlwaysBlue.Sources.Tests/Fixtures/Store/`.
