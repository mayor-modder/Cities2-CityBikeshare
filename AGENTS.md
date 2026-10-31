# City Bikeshare agent guide

## Project and current state

This is a local Cities: Skylines II gameplay mod, branded City Bikes. It grew out of a train-to-bike feasibility experiment, so assembly, namespaces, prefab identifiers and many filenames still use BikesharePrototype or Bikeshareprototype. Those names are persistent identities, not a request to rename them. The project is independent of Cities2-MCP and the separate path-lighting project.

The source was moved here on 2026-10-31 from `the former Cities2-MCP prototype worktree`. This directory is now the development location. Its authoritative remote is `https://github.com/mayor-modder/Cities2-CityBikeshare.git` (`origin`). Fetch it with `git fetch origin --prune` and inspect the refreshed branch/tip before repository investigation or changes. Do not fetch the old MCP repository as though it owns this standalone project. Do not commit, push, publish, change persistent identifiers or bump versions without the user's approval. Preserve CRLF in existing source files and keep edits scoped.

## Intended gameplay

- City Bikes variants of native bicycle-parking buildings provide finite shared fleets sized to building capacity. Shared available stock is separate from the native count of parked vehicles.
- Eligible nearby citizens can borrow away from home. Vanilla routing chooses whether to use an offered vehicle; preserve destination, trip purpose and native route costs. Do not force paths or teleport citizens to make uptake appear successful.
- New rentals use City Bike (native City Bicycle) or City Scoot (stand-up electric scooter), with black paint. Inspectors show renter/owner, station and rental status.
- Preserve the same vehicle through school, work, shopping and leisure stops. Release it for reuse only after verified journey completion and usable rack/station parking. Long-term private storage at home is not the intended return behavior.
- Finished rentals can be reused where parked. Collect overnight, normally 01:00-05:00, with daytime shortage relief. Default vans hold 8; trucks hold 90 and should be selected only when actual reserved pickups exceed configured van capacity. Capacity and limits are configurable.
- Collection and delivery require physical vehicle arrival and conservative inventory transitions. Never fabricate stock, refund cargo merely because its van disappears, or dispatch to a deleted bike without a verified recovery location. Quarantine ambiguous credits for recovery.
- Native private bicycles must not consume shared-station parking. Shared returns remain supported. Loading access must use connected local roads, not a nearby freeway under an elevated pedestrian area.

## Architecture map

All mod source is in `BikesharePrototype/`. `Mod.cs` registers the systems and their ordering relative to native systems.

- `BikeshareStationPrefabSystem.cs`: clones native standalone bicycle facilities before prefab initialization; preserves stable custom prefab names.
- `BikeshareProbeSystem.cs`, `BikeProviderSystem.cs`, `ProviderLease.cs`, `ProviderStation.cs`: main service, eligibility, offers and native keeper relationships. Most service code is partials of BikeshareProbeSystem.
- `ProviderInventory.cs`, `ProviderFleetBook.cs`, `CityBikesPersistence.cs`: finite-credit accounting, fleet identity and versioned save serialization. Preserve entity remapping and backward readers; migration must not mint duplicate fleets.
- `RackReturnPathSystem.cs`, `RackReturnParking.cs`, `ReturnedBikeService.cs`: legal rack returns, home-query constraints, custody and local reuse.
- `DistributionService.cs`, `CollectionRoundDispatch.cs`, `CollectionRoutePlanner.cs`, `CollectionRouteCosts.cs`, `DistributionPolicy.cs`, `PickupLoadingAccess.cs`: reservations, manifests, route grouping, loading and delivery.
- `DistributionVanSystem.cs`, `VanRouteGeometry.cs`, `HeavyCollectorPrefabSystem.cs`, `VanProbePrefabSystem.cs`: native vehicle movement and stock vehicle prefabs. Accounting belongs to the service, not transport.
- `CityBikesBrandingSystem.cs`, `CityBikesPaintSystem.cs`, `TruckContainerBranding.cs`: stock-model branding and materials. Assets/Branding contains the supplied logo and sign. Preserve the approved logo positions. Prior custom truck materials caused transparency/ground-texture artifacts; do not reintroduce that approach casually.
- `BikeInventorySection.cs`, `SharedRentalSection.cs`, `UI/bikeshareprototype.mjs`: selected-object inspector. Show station availability and onboard cargo with mail-style capacity bars; vehicle names are Bikeshare Distribution Van/Truck.
- `OptionalPrefabLookup.cs`, `ProviderPrefabLookup.cs`, `ServiceFaultBoundary.cs`: recovery guards; native TryGetPrefab does not reliably guard positive out-of-range registry indices in the inspected game version.

The csproj explicitly excludes `ReturnedBikePool.cs`, `ProviderNativeQueryTraceSystem.cs` and `TruckContainerMaterials.cs`; these are retained experiments, not active implementations. Diagnostic fault probes are opt-in and must not be armed in the user's normal city.

## Build and tests

Run from this project root in PowerShell:

```powershell
dotnet build BikesharePrototype/bikeshareprototype.csproj -c Release --maxcpucount:1
dotnet run --project BikesharePrototype.Tests/BikesharePrototype.Tests.csproj -c Release
py -m unittest discover -s tests -v
```

The game project uses the locally installed CS2 toolchain via user environment variable CSII_TOOLPATH and its Mod.props/Mod.targets. It references installed Game/Colossal/Unity assemblies without copying them. The csproj declares net472, while the installed toolchain currently produces net48 output; the regression harness targets net8.0. C# language version is 11. Target game metadata is1.6.2f1; verify installed assemblies before relying on old API assumptions.

The official postprocessor and Burst steps run during the game build. UI is a checked-in .mjs module copied by the build; logo/sign PNGs are embedded resources. Build output stays in `BikesharePrototype/artifacts/local-mods/bikeshareprototype`, never the live Mods directory. Build and both test suites passed after migration: 186 bikeshare Python tests plus the C# harness. These are not proof of live gameplay.

## Installation and live diagnosis

Only install when the user authorizes it and CS2 is closed:

```powershell
.\BikesharePrototype\Install-Local.ps1 -Replace
```

The script backs up the previous local mod and verifies the installed DLL hash. Default destination is `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\bikeshareprototype`. Preserve assembly/resource/prefab identities. Do not copy dependency assemblies from other mods. Do not disable or change unrelated mods.

Ask or honor current session instructions before restarting; the user may be playing. Explain progress and restarts. Save a separate named backup before live tests, load that exact save rather than trusting Continue, and leave the final simulation state clear. Never overwrite the running DLL. Do not trigger fault tests in a valuable city.

Prefer live CS2 MCP state and targeted inspection when available. Runtime root is `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II`:

- `Logs/Bikeshareprototype.log`: service exceptions, pickup and movement observations.
- `ModsSettings/BikesharePrototype/service-state.json`: periodic frame, session and inventory snapshots.
- `distribution-events.jsonl`, `observations.jsonl`: physical transfer and rental evidence; filter by current session/run and use bounded tails.
- `branding-status.txt`: signs and logos; branding runs independently of service.

Compare simulation frame progression with service snapshot progression. The independent RackReturnPathSystem can keep emitting events after the main service has faulted, and branding can remain active; fresh timestamps alone do not establish healthy rentals or collection. Never infer current runtime health from old logs or a successful build.

## Latest fix and outstanding validation

On 2026-10-31 the main service stopped after a tour exception: its error-reporting ServiceEvent tried to read a live entity lacking Transform, threw NullReferenceException and tripped the global fault latch. The installed fix checks vehicle Transform before reading diagnostic positions, records original tour errors first, contains reporting failures per tour, and adds a distribution-only retry boundary/backoff so rentals can continue. Regression tests and build passed. The fix was installed before the user took over loading the game. Live validation of that latest fix was NOT completed by the agent; confirm it before claiming the incident resolved. Migration rebuilt the same source but did not reinstall it.

Earlier prefab-scan guards were live-tested on 2026-10-29. That historical success does not certify the later fix. For the new test, confirm advancing rental pickup/movement observations, physical bike_loaded/bike_delivered events, conserved fleet totals, and no global service-stop error across multiple snapshots.

## Further context

Read `BikesharePrototype/DISTRIBUTION.md` for service design and `docs/superpowers/` for prior plans. Other prototype documents describe earlier experiments; some prose is duplicated or stale. Current compiled source and fresh runtime evidence take precedence. Historical captures, decompiled references and validation journals remain at `the former Cities2-MCP worktree artifacts directory (local archive; not included in this repository)`, especially distribution-recovery and prefab-scan-fix. Mod-local artifacts and install backups moved with this project.

The user values brief, regular updates, visible evidence, preserving their city, and modest usage. Do not launch an open-ended overnight audit, broad test campaign or multiple agents for routine fixes. Avoid claiming all routes or loaded historical cargo are certified by a short new-tour test.
