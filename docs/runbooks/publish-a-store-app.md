# Publish a Microsoft Store app

Goal: a Microsoft Store app (Company Portal, PowerToys, Windows Terminal...)
is in Intune, assigned to its evaluation group, without packaging anything.
Intune's Store app type installs the app from the Store and keeps it up to
date; AlwaysBlue adds it once and checks the assignment on later runs.

## Before you start

- The tenant is in `alwaysblue.json` and signs in (Settings > Tenants >
  Test connection). Its app registration needs `DeviceManagementApps.ReadWrite.All`
  for the Store app type, as for Win32 apps.
- The evaluation group exists (for example `AB-Eval-CompanyPortal`).
- You know the product ID: the end of the app's Store page address,
  `apps.microsoft.com/detail/9WZDNCRFJ3PZ`.

## Steps

1. **Check what the Store says.** `AlwaysBlueService discover --store --name 9WZDNCRFJ3PZ`
   shows the name, publisher and version AlwaysBlue reads. A Store-only app's
   version is the day its listing last changed (`2026.10.5`).
2. **Add the policy.** In Apps, add any app and set its Source to
   *Microsoft Store* with the product ID, or run
   `New-AlwaysBlueCatalogEntry -Name CompanyPortal -Provider Store -App 9WZDNCRFJ3PZ -CatalogPath <catalog>`.
   The *Bundle and package* card is replaced by a note: there is nothing to
   package.
3. **Set the evaluation group and intent** (Publish and assign), and turn on
   *Publish new versions to Intune*.
4. **Dry run.** `AlwaysBlueService run --name CompanyPortal --dry-run`: AlwaysBlue
   signs in, looks for the app and the group, and says what it would add.
   Nothing changes.
5. **Run now.** The app appears in Intune as a Microsoft Store app with its
   icon, assigned to the group. Runs, the Files card and the New version mail
   name its Intune id.

## Later runs

- A new version (a changed listing) finds the app already in Intune: no
  second app is made, the assignment is checked and added if missing.
- To stop managing it, disable the policy; remove the app in Intune by hand
  if it must go (`AlwaysBlueService undo-publish` is for Win32 apps).

## Check

- Intune > Apps > Windows lists the app with type *Microsoft Store app (new)*.
- Its assignments show the evaluation group with the policy's intent.
