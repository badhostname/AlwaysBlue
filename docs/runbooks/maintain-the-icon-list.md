# Maintain the icon list

Goal: an app that shows a plain icon in the Catalog gets its own, and every
technician and the service see the same icons.

For one app, the quicker way is the Catalog's **Edit details** (see [Set an
app's details and icon](set-an-apps-details.md)): a file, an entry of this list
or an address, saved in `_metadata.json`. This runbook is for the list itself.

The Catalog takes an app's icon from its winget manifest when the manifest has
one. Most do not, so AlwaysBlue then looks in its icon list:
`catalog\_icons.json`, beside the app policies and the crosswalk. The leading
underscore keeps it from being read as an app policy. It started on 2026-10-28
as a copy of UniGetUI's list (icons only, MIT licence, credited in the file's
`_about` line). AlwaysBlue never downloads it again: what is in the file is
what the Catalog shows.

## Before you start

- A web address (http or https) for the icon: a PNG, JPEG, ICO, GIF, BMP or
  WebP of up to 4 MB, ideally square and 128 px or more (it is scaled down to
  192 px). SVG is not shown. A file on a share (`file://server/share/app.png`)
  works too, as long as the service account can read it.
- The app's key (below).

## Which key

One line per app: `"<key>": { "icon": "<address>" },`. Case does not matter.
AlwaysBlue tries these keys in order and takes the first it finds:

| The app | Keys tried |
|---|---|
| A winget package, `Google.Chrome` | `Winget.Google.Chrome`, then `Google.Chrome`, then `chrome` |
| An Evergreen or custom app, `GoogleChrome` named "Google Chrome Enterprise" | its winget package's keys (when the Catalog matched one), then `googlechrome`, then `google-chrome-enterprise` |

The short keys (`chrome`) drop the part before the first dot, are in lower case,
and turn `.`, `_`, spaces, `/` and `,` into `-`. Use `Winget.<Package ID>` when
a short key would also catch another app.

## Steps

1. **Open** `catalog\_icons.json` in an editor (VS Code shows a mistake at once).
2. **Add or change** the app's line inside `"icons_and_screenshots"`. Keep a
   comma after every line but the last. To take an icon away, delete its line.
3. **Save.** AlwaysBlue reads the file again as soon as it next needs an icon:
   the app's details show the change the next time you select it, and the list
   rows after the Catalog's **Refresh**.
4. **Commit** the file if the catalog folder is in source control, or let the
   share carry it, so the service and other technicians see the change.

## Check

- `AlwaysBlueService health` shows **Icon list** with the number of icons and when the
  file was saved. A mistake in the file shows there as "cannot be read", with
  the line; until it is fixed, the Catalog keeps the icons it last read.
- In PowerShell, `Get-Content -Raw catalog\_icons.json | ConvertFrom-Json`
  fails on the same mistakes, and on two keys that differ only in case.
- The app's details show the new icon. An address that cannot be downloaded,
  or a file that is not an image, leaves the plain icon: open the address in a
  browser to check it.

## Using a list from elsewhere

`Metadata.IconDatabaseUrl` in `alwaysblue.json` names a list to download
instead (a web address or a share, same format), checked once a day. When it is
set, `catalog\_icons.json` is not used. Leave it empty to use your own file.
