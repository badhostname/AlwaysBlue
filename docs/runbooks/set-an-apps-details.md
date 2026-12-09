# Set an app's details and icon

Goal: an app shows the right publisher, description, homepage and icon in the
Catalog and the Apps view, and its Intune app gets that icon, when winget and
the icon list have none or the wrong ones. Custom apps (AWS Wickr, an internal
tool) are the usual case: they have no winget package to lean on.

What you set is kept in `catalog\_metadata.json`, beside the app policies and
the crosswalk, so every technician and the service see it and git keeps its
history. A picked icon file is copied to `catalog\_media\` as a PNG of at most
512 px. Each field you set wins over winget's; a field left empty keeps what
winget's package or the icon list give.

## Before you start

- The app is in the Catalog (any source: Evergreen, custom, winget).
- For the icon, one of: an image file (PNG, JPEG, ICO, BMP or GIF; square,
  128 px or more), an entry of the icon list (`catalog\_icons.json`, searched in
  the dialog), or an https address of an image the vendor hosts.

## Steps

1. **Open the app.** Catalog view, select the app, then press the pencil
   (**Edit details**) beside the refresh button in the details header. From the
   Apps view: open the app, **More** > **Edit details…**.
2. **Fill in what is wrong or missing.** The grey text in each box shows what is
   used now (from winget). Leave a box empty to keep that.
3. **Choose the icon**, one of:
   - **Browse…** to a file, or drop the file on the dialog. It is copied under
     the catalog when you save, so nothing points at your PC.
   - Type a word in **From the icon list** and press the entry. The key is
     saved, so a later change to the list follows.
   - Paste an https address under **Address** and press **Use address**.
   - **Use the default** drops your choice: winget's icon or the icon list's
     is used again.
4. **Save.** The details pane shows the change at once, with a pill saying what
   was set here; the Apps view and Home follow. A failed save (the file is read
   only, the picture cannot be read) keeps the dialog open with the reason.
5. **Commit** `catalog\_metadata.json` and `catalog\_media\` if the catalog
   folder is in source control, so the service and other technicians get them.

## The icon in Intune

The next run that builds a bundle for the app copies the icon into it
(`Icon\<name>.png`, `App.IconFile` and the Intune package's icon in Wrapp's
`Config.json`), and the published app shows it. A chosen icon replaces the one
the template or the previous version had; without a choice, a bundle with no
icon gets the one the Catalog shows for the app (winget's or the icon list's),
when the Catalog has fetched it once. Intune takes PNG and JPEG only. To rebuild
an existing version with the icon: Apps > the app > Run ▾ > **Rebuild bundle and
package**.

## Check

- The details pane shows the new text and icon with the "set here" pill.
- `AlwaysBlueService metadata --name <Policy>` prints "set by hand in _metadata.json:
  publisher, icon (...)" under the app.
- After a run: the bundle's `Icon\` folder holds the file and the run log says
  "bundle icon from chosen in the Catalog". In Intune, the app shows the icon.
- To undo everything for an app: Edit details, empty every box, **Use the
  default**, Save. The app's entry leaves `_metadata.json`; the copied picture
  can be deleted from `_media\` by hand.
