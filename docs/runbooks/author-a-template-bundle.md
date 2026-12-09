# Author a template bundle

Goal: a Wrapp bundle that AlwaysBlue fills in for every new version, so the
install logic, detection, icon, transforms and assignments are written once.

## Before you start

- The Wrapp GUI is installed and you can create and test a bundle for the app
  the usual way.
- The bundle will live on a share both you and the AlwaysBlue runner can read.

## Steps

1. **Create the bundle in the Wrapp GUI** as you would for a one-off package:
   framework (Appease or PSADT), scripts, detection, icon, tags, the Intune
   package and its evaluation assignment, the ConfigMgr package if any.
2. **Leave the version as a placeholder.** Wherever the version appears
   (App.DotVersion and App.Version, package names, AppVersion, detection
   values, tags, assignment names), type `{{DotVersion}}` or `{{Version}}`
   instead of a number, and `{{MSIFile}}` or `{{EXEFile}}` instead of the
   installer file name. Do not run *Replace in place*: that removes the
   placeholders. AlwaysBlue's extra names are `{{InstallArgs}}`,
   `{{UninstallMatch}}`, `{{UninstallArgs}}`, `{{ProductCode}}`, `{{Sha256}}`,
   `{{EvalGroup}}`, `{{AlwaysBlueId}}` and `{{SetupFile}}`; unknown names stay
   literal, so the Bundles view can tell you what is still unfilled.
3. **Finished bundles work too.** A bundle that already carries a real version
   (one you made for the last release) can be the template as well: AlwaysBlue
   replaces that version wherever it appears and swaps the installer, the way
   Wrapp's Upgrade Installer does. Check it in the Bundles view first: a
   warning box lists names that still carry an *older* version than the
   bundle's own; fix those once, or they are kept forever.
4. **Binary folder.** Put the current installer in `B\` (Appease) or `Files\`
   (PSADT). Transforms, patches and answer files that must survive every
   upgrade go in the policy's *Keep* list (for example `*.mst`).
5. **Scripts.** Keep the install script to what the app needs; the sample
   sections Wrapp's cookbook offers (shortcuts, registry, other products) must
   go. Check the exit code of the installer and `Exit` with it. Make the
   uninstall script match the real product name.
6. **Trim what devices do not need.** Old packager scripts and `Script\Modules`
   copies add size and push paths toward Windows' 260-character limit;
   AlwaysBlue refuses to wrap a bundle that crosses it and names the file.
7. **Inspect it in AlwaysBlue.** Bundles view > Browse to the bundle. The
   verdict says whether it is a fillable template, a prepared bundle or a
   finished bundle; the placeholders table says which names will be filled;
   *Preview* shows what the next version would change, without writing.
8. **Point the policy at it.** Apps > Packaging > Start from: My Wrapp
   template, Template bundle = the share path. Build a package once with
   *Build package (no publish)* (the arrow beside *Run now*) and open the result in the Wrapp GUI.

## What a release keeps, fills and replaces

- **Everything is copied.** The whole template folder goes into each release
  (hidden files and `Script\.git` too): extra scripts, `Script\Functions`,
  PSADT extensions, `SupportFiles`, icons. Nothing is referenced from the
  share at install time.
- **Placeholders are filled** in `Script\Config.json`, the scripts directly in
  `Script\` and the root `Invoke-AppDeployToolkit.ps1`. Files in subfolders
  are copied as they are: keep version numbers out of them, or add a
  *Replace text* Prepare step for the file.
- **The installer folder is replaced.** `B\` or `Files\` is emptied except
  for the *Keep* list, then the new download goes in. With PSADT, anything
  else you keep in `Files\` (a config file, a license) must be in Keep.
- **What the Wrapp GUI would add at save is added.** `Shortcuts\Install.lnk`
  and `Uninstall.lnk` are written when the bundle lacks them (yours are kept;
  only an earlier Wrapp default with `-File` is replaced). Each domain's
  `AppFolder` is rewritten from where the release really is (relative to the
  domain's distribution share when it is under it, else the two folders
  above the version folder). `Script.IntunePackager.Output` is set to
  AlwaysBlue's output folder for the app, replacing the template's choice.
- **Which bundle a release starts from.** With *Each new version starts from:
  Last version's bundle* (the default) the first release copies the template
  and every later one copies the release before it, so later edits to the
  template are not picked up. Choose *The template* when you keep improving
  the template and want every release to start from it.
- **Built-in templates instead.** For a plain MSI or EXE, *Start from:
  Built-in template* builds the whole bundle from scratch (AlwaysBlue's
  template plus the installed Wrapp's framework scripts); no Wrapp GUI work is
  needed. An MSI is detected by each release's own product code.

## Check

- The Bundles view shows no unknown placeholders and no stale-version warning.
- The prepared bundle's `Script\AlwaysBlue.json` names the template, the
  installer and the SHA256 it was built from.
