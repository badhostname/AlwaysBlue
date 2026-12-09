# Changelog

All notable changes to AlwaysBlue. The top section is the release notes of the
release it names (scripts\Publish-Release.ps1 and Publish-GitHubRelease.ps1
read it).

## [0.1.0] - 2026-12-09

The first release, for a pilot on a test workstation: discovery, downloads,
bundles and .intunewin packages run unattended as a Windows service.
Publishing to Intune is built but stays off until an app registration is set up.

### Install

- Setup.exe installs AlwaysBlue for the signed-in technician
  (%LOCALAPPDATA%\AlwaysBlueApp). AlwaysBlue.exe is the window;
  AlwaysBlueService.exe is the command line and the Windows service.
- scripts\Install-AlwaysBlueService.ps1 (in the install folder, run once as an
  administrator) sets up C:\ProgramData\AlwaysBlue (configuration, app policies,
  data), finds the installed Wrapp, and installs the AlwaysBlue service as
  LocalSystem. See docs\runbooks\install-the-service.md.
- Settings > Updates checks GitHub for a newer release; Update and restart stops
  the service, updates and starts it again.

### What it does

- Finds new versions from Evergreen (a pinned copy ships with AlwaysBlue; its
  app definitions update weekly), winget, Chocolatey, the Microsoft Store and
  AlwaysBlue's own app functions (AWS Wickr among them).
- Downloads and proves each installer: SHA-256, signature, the version the file
  carries, the policy's own checks. A changed or missing download is fetched
  again and must match what was recorded.
- Builds a Wrapp bundle per version from a built-in template or your own
  template bundle (versions and {{tokens}} filled, icon, shortcuts, detection),
  then the .intunewin.
- Schedules each app (every so often, daily, weekly, with grace windows and pins);
  a failed run is retried twice, 15 minutes apart, except integrity and
  validation failures, which wait for the next slot.
- Activity view: each app's version and when it was updated, how far every
  version went, the timeline of steps and every run.

### Not yet

- Publishing to Intune needs an app registration (Publish is off by default).
- ConfigMgr publishing.
