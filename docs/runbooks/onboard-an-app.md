# Onboard an app

Goal: a new version of the app flows from discovery to a package (and, when the
policy allows, to the Intune evaluation group) without anyone touching it.

## Before you start

- AlwaysBlue's health check is green (`AlwaysBlueService health`, or Runs > Health check).
- You know how the app installs silently (MSI, or an EXE with its silent switch)
  and how it is detected (MSI product code, a file version, or the entry in
  Installed programs).
- For Intune publishing: the evaluation group exists (for example `AB-Eval-<App>`).

## Steps

1. **Find the app.** Catalog view, search by name. The Source column says
   whether Evergreen, a custom app function or winget provides it. The bar
   above the list (*All*, *Evergreen*, *Custom*, *winget*) shows how many
   apps of each source match your search; pick one to list only that source,
   for example *Evergreen* when you would rather not see the winget packages
   with the same name. A winget package's Package ID is
   case-sensitive (`7zip.7zip`), and every winget download comes with its
   SHA-256. In a console, `AlwaysBlueService winget search <words>` searches the same
   list. When no source has the app, see
   [Add an app function](add-an-app-function.md).
   - **Chocolatey** packages are not listed in the Catalog. To use one, add
     any app and set its Source to *Chocolatey* with the Package ID from
     community.chocolatey.org (`googlechrome`, `7zip.install`: take the
     `.install` package, not the one that only points to it). Or use
     `New-AlwaysBlueCatalogEntry -Provider Chocolatey -App <id>`.
     `AlwaysBlueService discover --chocolatey --name <id>` shows what it finds.
     AlwaysBlue takes the vendor download the package names, so keep the
     signature check, or require the SHA-256 for an unsigned vendor such as
     7-Zip.
   - **Check the winget match** (Evergreen and custom apps). The details pane
     shows the winget package AlwaysBlue matched by name, for the description
     and the icon. Press *Confirm* when it is the same software, *Choose…* to
     pick another, or *Not in winget*. The answer is kept in
     `catalog\_crosswalk.json` beside the policies; it never changes where
     versions come from.
2. **Add to Apps…** Pick the row and press Add to Apps…. The dialog checks the
   vendor's current versions live; choose the download you want (architecture,
   channel, installer type) and the dialog builds the filter from it. Leave
   *Enable now* off until the policy is complete.
3. **Choose how to package** (Apps view, Packaging and Prepare):
   - *Built-in template* `appease-msi` for an MSI, `appease-exe` for an EXE
     (set the silent switch in Install arguments), `psadt-v4` for a PSADT bundle.
   - *My Wrapp template* when the app needs its own scripts: author it first,
     see [Author a template bundle](author-a-template-bundle.md), then point
     Template bundle at it.
   - Set Detection: MSI product code for an MSI, otherwise File version (with
     the path) or Installed-programs entry (with the display-name pattern).
4. **Prepare steps** only when the download is not the installer itself (a zip
   with the MSI inside, for example). Expand the download to `{{Staging}}`,
   copy the installer to `{{Binaries}}`, turn off *Place the download in the
   bundle* and name the installer in Setup file. `catalog\GoogleChrome.json`
   is the worked example.
5. **Schedule.** *Every day at a time* (or *On some weekdays at a time*) at a
   quiet hour is the usual choice: a time missed while the service was off
   still runs within *Late runs allowed for* (6 hours by default), and a failed
   run is tried twice more, 15 minutes apart (a download that fails its checks,
   or a policy or bundle error, is not: it waits for the next time, since it
   would fail the same way until you fix it). *Every so often* with a random
   delay suits apps checked several times a day. *Wait after release (days)*
   holds a brand-new version back for a day or two so vendor re-releases do not
   get packaged; `Scheduling.MinReleaseAgeDays` in `alwaysblue.json` sets a
   floor for every app.
6. **Integrity.** Keep *Signature check* Required when the vendor signs its
   installers and list the signer (`~Google LLC` matches part of the subject).
   For an unsigned vendor set it to None and pin the SHA256.
7. **Build the package without publishing.** Press the arrow beside *Run now*, then *Build package (no publish)*.
   Watch the card in Runs; the Files card in Apps shows the download, the
   bundle and the `.intunewin` with Open buttons. Open the bundle in the Wrapp
   GUI and check the scripts and detection once.
8. **Publishing.** Set the evaluation group, turn on *Publish new versions to
   Intune*, and run once with `AlwaysBlueService run --name <App> --dry-run` (Wrapp
   validates against the tenant and changes nothing). Then *Run now*.
9. **Notifications.** Fill Notify (who gets the mail) and Evaluators (who is
   assigned), then turn on *Enabled* and Save.

## Check

- Apps shows the policy as Succeeded with a version, and Next check is set.
- `AlwaysBlueService files --name <App>` lists the three files.
- The next scheduled check reports "nothing new" (Runs), not a failure.
