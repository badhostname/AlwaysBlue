# Install the service

Goal: AlwaysBlue runs on its own on a workstation or server, as the Windows
service **AlwaysBlue** (LocalSystem), on each app's schedule, whether anyone
is signed in or not. The GUI the technician runs on the same machine reads and
writes the same configuration, catalog and state, so what the service does
shows in Apps, Runs and Activity, and a policy edited in the GUI is the one the
service runs.

One elevated command sets it all up: `scripts\Install-AlwaysBlueService.ps1`.

## Before you start

- **Administrator rights** on the machine (the script refuses to run without
  elevation, except with `-WhatIf`).
- **Trust.** The service runs as LocalSystem from the AlwaysBlue install folder
  in the technician's profile, and the technician may edit policies whose
  scripts (Source.AfterDiscover, Integrity.Checks Script) the service runs.
  Whoever installs it is in effect an administrator of this machine: set it up
  for such a technician only.
- **Network.** The machine reaches the vendors' download sites (and the proxy
  in `Proxy.Url`, if there is one) as LocalSystem, which uses the machine's
  proxy settings, not the user's.
- **Publishing stays off** for the pilot (`Features.Publish: false`). Publishing
  unattended needs each tenant on `ClientCert` with its certificate in
  `LocalMachine\My`; that is a later step, and the first `--dry-run` against a
  tenant is yours to start.

## Steps

1. **Install AlwaysBlue.** Download `Setup.exe` from the latest release of
   `badhostname/AlwaysBlue` on GitHub and run it as the technician (no
   elevation). It installs to `%LOCALAPPDATA%\AlwaysBlueApp\current\`:
   `AlwaysBlue.exe` (the GUI), `AlwaysBlueService.exe` (the CLI and the
   service), `modules\`, `templates\bundles\`, `alwaysblue.example.json`,
   `catalog-seed\` and `scripts\`.
2. **Install Wrapp**, as the same technician (per-user, from Wrapp's
   `Setup.exe`, to `%LOCALAPPDATA%\WrappApp\current\`) or per machine (the MSI,
   to `C:\Program Files\WrappApp`). Without Wrapp, discovery and downloads
   work but no bundle or package is made. A per-user Wrapp is fine for the
   service (LocalSystem can read it); it changes when that technician updates
   Wrapp. A per-machine Wrapp does not.
3. **See what the script would do.** In an elevated Windows PowerShell:

   ```powershell
   cd "$env:LOCALAPPDATA\AlwaysBlueApp\current\scripts"
   .\Install-AlwaysBlueService.ps1 -WhatIf
   ```

   Every change is listed as `What if: ...`, and nothing is changed. Run it
   from the technician's own account elevated (UAC), not as another admin:
   the technician is the one who gets access to the folder and the service,
   and Wrapp is looked for in the technician's `%LOCALAPPDATA%`. When an
   other account must elevate, give `-GrantUser DOMAIN\technician` and
   `-WrappPath`.
4. **Run it**, with your existing catalog if you have one:

   ```powershell
   .\Install-AlwaysBlueService.ps1 -CatalogSource "C:\Users\<you>\...\catalog"
   ```

   Options: `-ConfigPath <your alwaysblue.json>` starts from your own settings
   (tenants, mail, schedules) instead of the example; `-WrappPath` names Wrapp
   when it is elsewhere; `-MachineFolder` moves the machine folder;
   `-ServiceAccount DOMAIN\gmsa$` runs as a managed service account instead.

   What it does:

   - Makes `C:\ProgramData\AlwaysBlue\` with `data\`, `data\Evergreen\` and
     `catalog\`. Its access list is its own: SYSTEM and Administrators Full
     control, you Modify; nothing is inherited from `C:\ProgramData` (which
     would let every user add files).
   - Writes `C:\ProgramData\AlwaysBlue\alwaysblue.json` from `-ConfigPath`,
     else the one already there, else `alwaysblue.example.json`, with
     `Paths.DataRoot`, `CatalogPath` and `EvergreenAppsPath` in the machine
     folder and `Paths.WrappPackagerModulePath` (plus the Appease and PSADT
     scaffolds) at the Wrapp it found. Every other setting is kept. A
     replaced file is kept beside it as `alwaysblue.json.<date>.bak`.
   - Copies the catalog when the machine catalog has no policy yet: every
     `.json` of `-CatalogSource` (and its `_media\` icons), else the shipped
     `_template.json` and `_icons.json`. A file already there is never
     overwritten.
   - Creates the service `"<install>\AlwaysBlueService.exe" serve --config
     "C:\ProgramData\AlwaysBlue\alwaysblue.json"`, automatic start, restarted
     after a crash (twice, a minute apart), and lets you start, stop and query
     it without elevation (the GUI's in-app update needs that).
   - Registers the Event Log **AlwaysBlue**.

   It ends with the config path, the Wrapp found, and the next steps. A
   warning that no Wrapp was found means step 2 is not done yet: install it and
   run the script again.
5. **Your own data.** The GUI now uses the machine's configuration too: it
   finds `C:\ProgramData\AlwaysBlue\alwaysblue.json` when there is no
   `alwaysblue.json` in its own folder or the current folder and
   `ALWAYSBLUE_CONFIG` is not set. Downloads and history you made before under
   `%LOCALAPPDATA%\AlwaysBlue\data` stay there; the service starts its own.
6. **Health check.** As printed by the script:

   ```powershell
   & "$env:LOCALAPPDATA\AlwaysBlueApp\current\AlwaysBlueService.exe" health --config "C:\ProgramData\AlwaysBlue\alwaysblue.json"
   ```

   Config valid, the modules and Wrapp found, free space. Fix anything it
   flags before starting.
7. **Turn on the Event Log** (optional, recommended): in Settings or the file,
   `"Logging": { "EventLog": true }`.
8. **Start it:** `Start-Service AlwaysBlue` (or run the script with `-Start`).

## Check

- `Get-Service AlwaysBlue` says Running, StartType Automatic.
- **Activity** in the GUI: the first due app shows Found, then Downloaded,
  Bundled, Packaged. Apps whose schedule is not due yet wait for it; **Run
  now** in Apps runs one at once (the GUI's run and the service's never
  overlap: one run at a time).
- **Event Viewer > Applications and Services Logs > AlwaysBlue**: 1100 (the
  service started), then 1000 and 1001 per run, or 1002 when an app failed
  (see [Watch the Event Log](watch-the-event-log.md)).
- **Logs**: `C:\ProgramData\AlwaysBlue\data\Logs\` (CMTrace format), the
  detail behind every event.
- `AlwaysBlueService status --config C:\ProgramData\AlwaysBlue\alwaysblue.json`
  sums it up in words.

## Updates

- **AlwaysBlue.** The GUI's **Settings > Updates** stops the service, updates
  the install folder, and starts the service again (the right to do that
  without elevation is what the script granted). The service's command line
  points at `...\AlwaysBlueApp\current\`, which stays the same across updates.
- **After an update, or when something moved** (Wrapp reinstalled, the
  service was edited by hand), run the script again, elevated: it is a repair.
  It changes only what differs (the command line, the Wrapp paths, the access
  list, your right to start and stop the service), never overwrites a catalog
  file, and keeps every other setting.
- **Wrapp.** A per-user Wrapp updates under the same path
  (`WrappApp\current`), so nothing needs doing. Stop the service while Wrapp
  updates if a run may be packaging.

## Undo

- `.\Install-AlwaysBlueService.ps1 -Uninstall` (elevated) stops and removes
  the service. The machine folder (configuration, catalog, state, downloads,
  bundles, logs) and the Event Log stay; delete `C:\ProgramData\AlwaysBlue`
  by hand when they are no longer needed.
- To go back to a per-user setup, also delete or rename
  `C:\ProgramData\AlwaysBlue\alwaysblue.json` so the GUI falls back to its
  own defaults.
