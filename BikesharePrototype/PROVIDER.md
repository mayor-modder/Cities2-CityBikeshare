# Bikeshare parking variants prototype

Bikeshare copies are registered for every loaded standalone bicycle-only parking building, including ten facilities found in the installed game: the parking area, two shelters, three storage buildings, three halls, and Bicycle Park. They inherit their source model, footprint, parking access, construction menu, costs, and unlock requirements, with a separate Bikeshare name and description. Original prefabs are unchanged. The existing underground variant keeps its `BikesharePrototype_UndergroundStation` identity for compatibility; other variants use `BikesharePrototype_` followed by the source prefab name. Registration uses native `PrefabBase.Clone` and removes inherited historical prefab aliases.

## Current behavior

The active build uses the previously proven on-demand pickup model. Every placed bikeshare building has an independent finite inventory sampled from its native building capacity (452 for the previously tested underground station). It creates a physical bicycle only for an eligible nearby pedestrian's offer. The building panel counts actual parked vehicles; it will not display 452 idle bikes immediately. Available inventory is reported in `status.txt`.

Eligible pedestrians choose the nearest available bikeshare pickup within the configured radius (250 meters by default), anywhere in the city, regardless of train use. Stations are indexed spatially, with a shared rotating offer budget to avoid favoring the first queried neighborhood. Garage pickup is preferred within a building that also has surface lanes; surface-only facilities use native parking correction to place bikes in their rack slots. A citizen cannot hold concurrent loans from different stations. Each loan always returns its credit to its original account, even if the building is subsequently removed. Eligible travelers must have a valid household, an eligible travel purpose, no live personal bike, no car reservation, and a sufficiently distant destination. Children are excluded. The provider sets the native keeper pair and invalidates the existing route once, without changing the destination or purpose and without submitting a custom path query. The native pathfinder decides whether to use the bike. Unused offers are withdrawn and their stock reclaimed.

The rental remains attached to its borrower through shop, school, and other intermediate stops. Reaching home ends the rental and reclaims the parked prototype bike. A credit becomes available again only after its native entity is gone. Native bike disappearance also restores exactly one credit without asserting that home arrival occurred.

Physical prefilling, returned-bike pickup, custodial ownership, overnight collection, and the private native-queue observer are disabled in the active update path. Their experimental source is retained for a separate investigation. Local reuse and overnight collection have not passed live validation.

## Use in a disposable test city

Place Bikeshare variants using the normal bicycle parking construction menu and normal road or pedestrian access. Multiple instances of the same variant and different variants can operate simultaneously. Placement and access requirements are inherited from the original assets. Do not move it during an active fleet. The unsuccessful prefilled-fleet station had been moved with Transform; its effect on routing remains unresolved.

After loading the city, edit `ModsSettings/BikesharePrototype/control.json` in the CS2 user-data directory: set `armed` to false and `providerEnabled` to true. Keep the remaining existing settings. The file is polled during simulation every two real seconds. Loading a city disables the provider automatically. Set `providerEnabled` to false to stop new offers while existing rentals continue to be observed and reclaimed.

## Evidence and checks

`status.txt` reports capacity, available, offered, rented, and cleanup-pending credits separately for each source building. Discovery refreshes during simulation; new stations can take up to 1,024 simulation frames to appear. `observations.jsonl` records pool, lease, citizen, bike, station, actual driver, location, parking lane, and stock counters.

```powershell
dotnet run --project BikesharePrototype.Tests -c Release
python -m unittest discover -s tests -v
python BikesharePrototype/verify_provider.py <observations.jsonl>
```

The independent checker replays inventory transitions, rejects credit returned while a bike entity still exists, checks stable identities and native routing, and requires two distinct physical riders plus an observed home completion that restores stock within the same pool. Synthetic checker tests are not gameplay evidence. The `--circulation` and `--overnight` checks apply only to the disabled experiment.

## On-demand rollback result on 21 October 2026

The previous single-station on-demand build passed the independent replay with 20 distinct physical riders, nine restored ridden-bike credits, and two observed home completions, while conserving capacity 452. Run `a1f2a83f4b8c4402bdd8efb8e3efa591`, pool `43e86139d92348d69508236be5eb655f`, is preserved under `artifacts/playtests/on-demand-452/`. The empty station was repositioned with the native building relocation tool before enabling that test. This establishes the retained garage flow; it does not establish the new multi-station or surface-rack behavior.

## Archived prefilled-fleet investigation

Physical stocking passed: the native building panel showed 452/452 vehicles. Borrowing from that prefilled fleet failed live validation. Run `8fdf868770364f51b725cef795ddc2fc` recorded 452 parked shared bikes and 34 offers with no physical pickups before a relocation experiment. Sixteen native ResidentAISystem requests contained Bicycle and BicycleParking methods, the assigned garage target, ParkingReset, and an enabled borrower assignment while the lease was active. This confirms that ownership reached native request construction; it does not explain why the resolved route omitted the bike. Group members and independent pedestrians both declined. Waiting for scheduled routing states and preferring garage bikes did not establish pickup.

Evidence is preserved under `artifacts/playtests/native-requests-1/`, `ownership-diagnostics-1/`, `garage-offers-1/`, and `relocation-diagnostics-1/`. The relocation trial also exposed that session inventory could retain 452 idle records while the relocated panel counted only 52 surface bikes. Relocation with a populated fleet is unsupported. The earlier successful 20-bike on-demand implementation had the same early route-withdrawal check, so that check alone is not an established regression.

## Building capacity test on 20 October 2026

The `artifacts/playtests/capacity-452/` trace records 452 distinct physically parked shared bicycle entities at station `689018:1`: 400 in its garage and 52 in 26 surface parking lanes with two slots each. Pool `5044fb9354374c56b3d987dc38194cd3`, run `fb841133582849ccaac06cb39a51e7b6`, reached 452 idle bikes and zero unmaterialized credits. The installed DLL SHA-256 was `56B7A7350D48893B991ADB1E58302567B1622EF89F1F480210A275E21D4D1597`.

This run establishes physical fleet creation from native building capacity. It did not establish successful borrowing, local reuse, or overnight collection. Subsequent offers were withdrawn without observed pickup; the next build waits for scheduled and cached obsolete routing stages and records route state and remaining path targets for diagnosis. A second clean run (`082167a21bba4290bdb29b2d909192f7`) confirmed 452/452 in the native building panel; its screenshot is preserved at `artifacts/playtests/circulation-1/station-full.jpg`. Waiting for routing stages did not establish pickup: that trace recorded 98 declined surface-bike offers and no physical rider. A subsequent garage-first comparison also produced no observed pickup. These results describe the disabled prefilled experiment.

## Earlier 20-bike provider result on 20 October 2026

This archived result predates circulating parked bikes, building-sized fleets, and overnight collection; it is not evidence for the new behavior.

The installed release build passed a live provider test in the disposable Antelope Hills city on CS2 1.6.2f1. The new building was registered, unlocked, placed beside Pearl Street near the passenger train station, and displayed its separate name and description in the normal building panel. Its native garage lane supported physical pickup.

The archived `artifacts/playtests/provider-1/` directory contains the trace, control file, status, mod log, screenshot, and independent verdict. Run `fd63f27a974c470090cc6ec460915a31`, pool `bda65779f87946dd960d2b0baa52f5cb`, station `227823:9`, simulation frames 41752162ÃƒÂ¢Ã¢â€šÂ¬Ã¢â‚¬Å“41779746:

- 20 distinct citizens physically boarded 20 distinct bicycles and rode at least 10 meters: 18 traveling home and two shopping.
- Each observed pickup used one native route invalidation, zero explicit path requests, and the original destination and purpose.
- 134 offers and 114 releases left exactly 20 active leases: 10 offered and 10 rented. Every recorded inventory snapshot conserved capacity 20; the fleet never exceeded it.
- Ten ridden-bike credits returned after their native bicycle entities disappeared. Four followed explicitly observed home arrival and prototype cleanup. The other six disappeared through native lifecycle handling without a recorded home arrival; the trace does not establish their deletion cause.
- One intermediate-stop event was observed with the borrowed bike retained. This provider run did not observe later retrieval. The earlier controlled shop test remains the evidence for same-bike retrieval after a stop.

The independent verifier passed 427 provider observations, including four confirmed home completions. The official build completed with zero warnings or errors; all 530 repository tests and 1,040 inventory assertions passed. The installed DLL SHA-256 was `478E31634430AC2046EF82A569F04E1B809E0052168DD72890B677522A346152`. The city was left paused at frame 41780300 with the provider enabled for further testing.

## Earlier provider limits

These limits describe the earlier provider experiments. Current persistent fleet and van behavior is documented in [DISTRIBUTION.md](DISTRIBUTION.md). In the earlier build, rental bookkeeping was session-only; saving and reloading could preserve native bikes and ownership while discarding prototype leases. A fresh fleet after reload does not conserve the previous fleet. Use a disposable city; persistence and migration must be implemented before normal save use. Fees, budgets, a stock display in the building panel, complete round-trip/one-way classification, and a physical collection van remain future work. Inherited building upgrades have not been validated for the clone.
