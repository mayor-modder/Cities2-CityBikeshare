# City Bikeshare agent guide

## Project

City Bikes is an experimental Cities: Skylines II gameplay mod for shared bicycles, scooters, station inventory and physical fleet redistribution. This is a standalone project. Assembly, namespace and prefab identities use `BikesharePrototype` or `Bikeshareprototype`; preserve them for save compatibility.

The authoritative remote is `https://github.com/mayor-modder/Cities2-CityBikeshare.git` (`origin`). Before repository investigation, diagnosis, planning, branching, building or implementation, run `git fetch origin --prune` and inspect the refreshed branch/tip. If fetching fails, stop and report the baseline as unverified. Do not blindly pull a detached, dirty or user-owned checkout; identify the intended target and use an isolated worktree when needed.

Keep changes scoped and preserve CRLF in existing source files. Do not commit, push, publish, bump versions or change persistent identifiers without user authorization. Keep personal paths, credentials, runtime captures, backups and generated binaries out of Git.

## Gameplay constraints

- City Bikes variants of native bicycle-parking buildings provide finite shared fleets sized to building capacity. Shared available stock is separate from the native count of parked vehicles.
- Eligible nearby citizens can borrow away from home. Let vanilla routing choose whether to use an offered vehicle. Preserve destinations, trip purposes and native route costs; do not force paths or teleport citizens to increase uptake.
- New rentals use City Bike (native City Bicycle) or City Scoot (stand-up electric scooter), with black paint. Inspectors show renter/owner, station and rental status.
- Preserve the same vehicle through school, work, shopping and leisure stops. Release it for reuse only after verified journey completion and usable rack/station parking. Long-term private storage at home is not an intended return.
- Finished rentals can be reused where parked. Collect overnight, normally 01:00-05:00, with daytime shortage relief. Default vans hold 8; trucks hold 90. Select trucks only when actual reserved pickups exceed configured van capacity. Capacity and limits are configurable.
- Collection and delivery require physical vehicle arrival and conservative inventory transitions. Never fabricate stock, refund cargo merely because its van disappears, or dispatch to a deleted bike without a verified recovery location. Quarantine ambiguous credits for recovery.
- Native private bicycles must not consume shared-station parking. Support shared returns. Loading access must use connected local roads, not a nearby freeway under an elevated pedestrian area.

## Source map

Mod source is in `CityBikes/`. The older `BikesharePrototype/` tree is historical. The active project writes save schema 7 and reads schemas 1 through 7. `Mod.cs` registers systems and their ordering relative to native systems.

- `BikeshareStationPrefabSystem.cs`: clones native standalone bicycle facilities before prefab initialization. Preserve stable custom prefab names.
- `BikeshareProbeSystem.cs`, `BikeProviderSystem.cs`, `ProviderLease.cs`, `ProviderStation.cs`: service orchestration, eligibility, offers and native keeper relationships. Most service code is partials of `BikeshareProbeSystem`.
- `ProviderInventory.cs`, `ProviderFleetBook.cs`, `CityBikesPersistence.cs`: finite-credit accounting, fleet identity and versioned save serialization. Preserve entity remapping and backward readers. Save migrations must not mint duplicate fleets.
- `RackReturnPathSystem.cs`, `RackReturnParking.cs`, `ReturnedBikeService.cs`: legal rack returns, home-query constraints, custody and local reuse.
- `DistributionService.cs`, `CollectionRoundDispatch.cs`, `CollectionRoutePlanner.cs`, `CollectionRouteCosts.cs`, `DistributionPolicy.cs`, `PickupLoadingAccess.cs`: reservations, manifests, route grouping, loading and delivery.
- `DistributionVanSystem.cs`, `VanRouteGeometry.cs`, `HeavyCollectorPrefabSystem.cs`, `VanProbePrefabSystem.cs`: native vehicle movement and stock vehicle prefabs. Keep accounting in the service layer.
- `CityBikesBrandingSystem.cs`, `CityBikesPaintSystem.cs`, `TruckContainerBranding.cs`: stock-model branding and materials. `Assets/Branding/` contains the supplied logo and sign. Preserve approved logo positions. Validate transparency and ground rendering carefully when changing truck materials.
- `BikeInventorySection.cs`, `SharedRentalSection.cs`, `UI/CityBikes.mjs`: selected-object inspector. Show station availability and onboard cargo with mail-style capacity bars. Vehicle names are City Bikes Distribution Van/Truck.
- `OptionalPrefabLookup.cs`, `ProviderPrefabLookup.cs`, `ServiceFaultBoundary.cs`: recovery guards. Do not assume native `TryGetPrefab` safely handles positive out-of-range registry indices.

The csproj excludes `ReturnedBikePool.cs`, `ProviderNativeQueryTraceSystem.cs` and `TruckContainerMaterials.cs`. Treat them as experiments, not active implementations. Diagnostic fault probes are opt-in; never arm them in the user's normal city.

## Build and verification

Run from the project root in PowerShell:

```powershell
dotnet build CityBikes/CityBikes.csproj -c Release --maxcpucount:1
dotnet run --project CityBikes.Tests/CityBikes.Tests.csproj -c Release
py -m unittest discover -s tests -v
node --experimental-vm-modules --test CityBikes/UI/inventory-bars.test.mjs
.\tests\Test-LocalBuildFiles.ps1
.\tests\Test-InstallNaming.ps1
```

The game project imports `Mod.props` and `Mod.targets` from the installed CS2 toolchain through the user environment variable `CSII_TOOLPATH`. It references installed Game/Colossal/Unity assemblies without copying them. The csproj declares `net472`; the installed toolchain can override the output framework, so inspect build output. The C# regression harness targets `net8.0`. C# language version is 11. Verify game metadata and installed assemblies before relying on API assumptions.

The official postprocessor and Burst steps run during the game build. UI is a checked-in `.mjs` module copied by the build; logo/sign PNGs are embedded resources. Build output belongs in `CityBikes/artifacts/local-mods/BikesharePrototype`, never the live Mods directory. Run checks appropriate to the change and report fresh results. A successful build or regression suite does not prove live gameplay works.

## Installation and city safety

Install only with user authorization and while CS2 is closed:

```powershell
.\CityBikes\Install-Local.ps1 -Replace
```

The script backs up the previous local mod and verifies the installed DLL hash. Default destination is `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\City Bikes`. Never overwrite the running DLL. Preserve assembly/resource/prefab identities. Do not copy dependency assemblies from other mods or change unrelated mods.

Honor current session instructions before restarting the game. Explain progress and restarts. Before live tests, save a separate named backup and load that exact save rather than trusting Continue. Leave the final simulation state clear. Never trigger fault tests in a valuable city.

## Runtime diagnosis and acceptance

Prefer live CS2 MCP state and targeted inspection. Runtime files are under `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II`:

- `Logs/CityBikes.log`: service exceptions, pickup and movement observations.
- `ModsSettings/BikesharePrototype/service-state.json`: frame, session and inventory snapshots.
- `distribution-events.jsonl`, `observations.jsonl` in the mod settings directory: physical transfers and rental evidence. Filter by current session/run and use bounded tails.
- `branding-status.txt` in the mod settings directory: sign and logo state. Branding runs independently of the service.

Compare simulation frame progression with service snapshot progression across multiple snapshots. `RackReturnPathSystem` and branding can remain active when the main service has stopped. Fresh timestamps alone do not establish healthy rentals or collection.

For rental/distribution changes, verify advancing rental pickup/movement observations, physical `bike_loaded`/`bike_delivered` events, conserved fleet totals and absence of a global service-stop error. Check vehicle `Transform` availability before reading diagnostic positions. Preserve original errors when reporting fails, contain failures per tour and keep distribution retries from stopping rentals. Treat unavailable station prefabs as recoverable and retry discovery safely.

Report build, regression and live validation separately. Do not claim runtime recovery from old logs, an installed DLL or a successful build. Bound live tests and state what they exercised; a short new-tour test does not certify every route or historical cargo state.

## Supporting documentation and working style

Read `CityBikes/DISTRIBUTION.md` for service design and `docs/superpowers/` for relevant design/implementation notes. Prototype documentation may describe experiments; current compiled source and fresh runtime evidence take precedence. Keep incident timelines and validation records in task-specific documentation rather than this guide.

Give brief, regular updates with concrete evidence. Preserve the user's city and keep usage modest. Avoid open-ended audits, broad test campaigns and multiple agents for routine fixes.
