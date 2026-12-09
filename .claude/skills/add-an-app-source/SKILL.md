---
name: add-an-app-source
description: Add a new kind of app source to AlwaysBlue (a package repository such as Chocolatey, Scoop or the Microsoft Store) behind the source contract, the way the winget source was added. Use when the user asks to support another package manager or repository as a source of versions and installers. For one more app from a vendor, use add-app-function instead.
---

# Add an app source

A source kind is a PowerShell command that returns **Evergreen-shaped objects**:
one per downloadable installer, with at least `Version` and `URI`, and
`Architecture`, `Type` (file type: msi, exe, msix, zip), `Sha256`, `Date`,
`Scope`, `InstallerType`, `Publisher`, `ManifestUrl`, `Language`, `Channel`
when the source knows them. `VersionCandidateMapper` reads those names; every
other property is kept in `Raw`. The winget source is the worked example:
`modules/AlwaysBlue.Sources.WinGet/` (its README lists what each property means).

Do not add a source for one app: that is an app function (`add-app-function`).

## Prerequisites

- Windows PowerShell 5.1; Pester 5 and PSScriptAnalyzer.
- The source has a machine-readable index (an API, a git repository of
  manifests, a feed). Reading web pages is not a source.
- Its download URLs are direct and stable, ideally with a published hash.

## Steps

1. **Module.** Create `modules/AlwaysBlue.Sources.<Kind>/` by copying the
   layout of `AlwaysBlue.Sources.WinGet` (psd1 with a new GUID, psm1 loader,
   `Public/`, `Private/`, `.rules/`, `New-AlwaysBlueErrorRecord.ps1`). The one
   public entry point is `Get-AlwaysBlue<Kind>Version -<IdParameter> <id>`.
   - All network calls go through one private request function, so tests can
     mock it. Throw `AB2001` for an unknown id, `AB2002` for a rate limit,
     `AB1001` for network or 5xx, `AB2003` for other errors.
   - Cache what does not change (a version's manifest) under an environment
     variable the host sets, keyed so a corrected upstream file is read again.
   - Offer an offline switch (`-ManifestPath`) that reads saved files.
2. **Fixtures and tests.** Save real responses for three packages under
   `tests/AlwaysBlue.Sources.Tests/Fixtures/<Id>/`, plus a made-up package for
   edge cases. Add `<Kind>.Tests.ps1`: parsing, the shape of the objects,
   `Select-AlwaysBlueCandidate` choosing x64 / arm64 / machine scope, and the
   network path with the request function mocked. No test may need the network.
3. **Register the kind.** One value in `ProviderKind`
   (`src/AlwaysBlue.Core/Catalog/CatalogEntry.cs`) and one entry in
   `src/AlwaysBlue.Core/Sources/SourceKinds.cs`: display name, what the id is
   called (`Package ID`), an example id, the discover command and its id
   parameter, the save command (`Save-AlwaysBlueApp` unless the source has its
   own), and the capabilities. Nothing else in the stages, CLI or GUI changes.
4. **Load the module.** Add `AlwaysBlue<Kind>ModulePath` to `PathsConfig`
   (`AlwaysBlueConfig.cs`, resolved like `AlwaysBlueWinGetModulePath`), the
   import and the cache variable in `RunspaceHostFactory.Options`, and a
   health item in `HealthCheck.cs`.
5. **Schemas and cmdlets.** Add the kind to the `Provider` enum in
   `schemas/catalog-entry.schema.json`, the module path to
   `schemas/alwaysblue.schema.json`, and to the `-Provider` ValidateSet of
   `New-AlwaysBlueCatalogEntry`.
6. **CLI and GUI.** `discover --<kind>` in `src/AlwaysBlue.Host/Program.cs`.
   The editor's Source list and field label come from the registry; update
   `Help.Policy.Source` and `Help.Policy.App` in `HelpContent.xaml` and the
   glossary at its top.
7. **Contract test.** Extend `tests/AlwaysBlue.Core.Tests/SourceContractTests.cs`
   with a run of the new module on a fixture through `RunspaceHost`, mapped
   with `VersionCandidateMapper`.
8. **Wire the suite.** `scripts/Test-Change.ps1` already runs everything under
   `tests/AlwaysBlue.Sources.Tests/`; add the module path to its change map if
   the module name does not start with `AlwaysBlue.Sources.`. Add CI steps
   (5.1 and pwsh) in `.github/workflows/ci.yml`.
9. **Docs.** The module README (what each property means, network, cache,
   errors), a row in README.md's parts table, AGENTS.md's key files, and
   `docs/runbooks/onboard-an-app.md` when technicians should know about it.
10. **End to end**, on a scratch config and catalog (never the user's): a policy
    with the new Provider, `AlwaysBlueService discover --name <policy>`, then
    `AlwaysBlueService run --name <policy> --stop-after Package`. Packaging from a
    built-in template needs one tenant in the scratch config; Publish stays off.
11. Run `powershell -File scripts/Test-Change.ps1 -Suite All` and report the table.

## Execution expectations

- Keep the C# and PowerShell boundary: parsing, ranking and downloads are
  PowerShell; C# only registers the kind and maps the result.
- Windows PowerShell 5.1 syntax; no leading-comma returns (box a list in a
  `[PSCustomObject]@{ Value = ... }` instead); read files as UTF-8 explicitly.
- Never weaken `Select-AlwaysBlueCandidate`'s exact filter for one source; use
  the object's properties so the existing filter and `-Prefer` ranking work.
- Do not store a token or credential in the module, the cache or a fixture.

## Output

- The module, its README and tests with fixtures.
- The registry entry, config path, health item, schema and help-text changes.
- A short report: what the source returns (a sample object), what it does not
  publish (hash? date?), the rate limits, the end-to-end result and the
  Test-Change summary.
