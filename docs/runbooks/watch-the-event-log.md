# Watch the Event Log

AlwaysBlue writes to its own log in Event Viewer (**Applications and Services
Logs › AlwaysBlue**) when `Logging.EventLog` is `true` in `alwaysblue.json`:
every run's start and end, every warning and error, each with an event id a
monitoring tool (SCOM, Sentinel, a scheduled task on an event) can alert on.
The CMTrace logs under `Logs\` keep the detail.

## Before you start

- `scripts/Install-AlwaysBlueService.ps1` creates the log and its source
  (administrator rights, once). Without it the sink stays silent and the
  `AlwaysBlue.log` says so (`Event Log source 'AlwaysBlue' is not available`).
- An older install registered the source in the **Application** log. The
  installer moves it; the old entries stay in Application.
- Set `"Logging": { "EventLog": true }` and restart the service.

## The ids

| Id | Level | Meaning | Alert? |
|---|---|---|---|
| 1000 | Information | A run started (how many apps are due) | |
| 1001 | Information | A run finished with no failures | |
| 1002 | Warning | A run finished and at least one app failed | yes |
| 1003 | Warning | A run could not start: another run holds the lock | after the second in a row |
| 1100 | Information | The service started | |
| 1101 | Information | The service is stopping | |
| 1102 | Warning | The service stopped a run that passed `Scheduling.MaxRuntimeMinutes` | yes |
| 1200 | Error | The configuration is invalid; the service did not start, or the run did not run | yes |
| 1300 | Warning | A run died mid-way (a crash, a kill); the app's slot was put back and is retried | yes, if repeated |
| 2000 | Warning | Any other warning | |
| 3000 | Error | Any other error | yes |
| 3100 | Warning or Error | Transient (AB1xxx): network, timeout, disk space; retried by the slot | after the third in a row |
| 3200 | Warning or Error | Provider (AB2xxx): the vendor's feed; the app goes Degraded after three | yes |
| 3300 | Error | Integrity (AB3xxx): hash, signature, size; the file is quarantined, never retried on its own | **always** |
| 3400 | Error | Validation (AB4xxx): the policy or bundle; the app waits until it is fixed | yes |
| 3500 | Error | Publish (AB5xxx): Intune refused; the bundle is kept and retried | yes |
| 3900 | Error | Fatal (AB9xxx): configuration, secrets, host; the run ends with exit code 2 | **always** |

The text of each event starts with the component in brackets (`[Acquire]`,
`[Run]`, `[Service]`) and the message as the log file has it, including the
`[ABnnnn]` code.

## A filter that catches what needs a person

In Event Viewer, Filter Current Log on the AlwaysBlue log with event ids
`1002,1003,1102,1200,1300,3000,3200-3900` and levels Warning and Error. The
`AlwaysBlueService status` command and the Home view say the same in words.

## Check the result

Run `AlwaysBlueService run --name <App> --stop-after Discover` and look for events
1000 and 1001 (or 1002). `AlwaysBlueService health` shows whether the configuration
would start the service (Config valid, Unattended sign-in, Free space).
