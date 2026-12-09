# Hold an update back

Goal: an app does not take a version (or any version for a while) without its
app policy being edited, and everyone - the service, other technicians - sees
the same hold.

## Before you start

- The app is set up in Apps.
- You know what to hold: one version (a known bad build), every update (an
  incident freeze), or everything until a date (a change freeze).

## Steps

1. **Open the app** in Apps and go to the **Schedule** card, **Hold updates back**.
2. Pick one:
   - **Skip <version>**: the newest version the source reported is left out;
     the next newer one is taken when it comes. Nothing older is installed.
   - **Ignore all updates**: scheduled runs leave the app alone until the pin
     is removed. **Run now** still runs it.
   - **Pause until then** with a date: scheduled runs leave the app alone until
     the start of that day, then it carries on by itself.
3. The app shows **Pinned** in the list; its tooltip says what the pin does.
   Pins live in the data folder (`State\pins.json`), not in the policy file, so
   they take effect at once and the service reads them on its next look.
4. **Remove pins** in the same card when the hold is over.

From a console the same: `AlwaysBlueService pin --name 7zip --version 26.05`,
`--all`, `--until 2026-12-01`, and `--remove`; `AlwaysBlueService pin` lists every pin.

## Check

- `AlwaysBlueService status` shows the pin beside the app and whether it is due.
- After the next run, **Runs > History** has no new version for the app (or the
  next newer one, when a single version was skipped).