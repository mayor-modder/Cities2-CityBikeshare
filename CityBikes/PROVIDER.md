# City Bikes parking variants

City Bikes registers six enclosed variants: small, medium and large bicycle storage, plus the Bicycle Hub, Large Bicycle Hub and Underground Bicycle Hub. They inherit their native building's model, footprint, access, costs and unlock requirements. Each variant has its own City Bikes name and menu artwork.

The underground hub (`BicycleParkingHall03`) keeps its saved identity `BikesharePrototype_UndergroundStation`. The other five use `BikesharePrototype_` followed by the native prefab name (`BicycleStorage01` through `03`, or `BicycleParkingHall01` and `02`). Registration uses `PrefabBase.Clone` and removes inherited historical aliases from each copy.

For current rental behavior and station availability, see the [player guide](../docs/PLAYER_GUIDE.md). The [distribution guide](DISTRIBUTION.md) covers fleet accounting, returns and physical collection.

## Historical provider prototype

The following behavior, test procedure and observations describe the earlier on-demand pickup prototype. Every placed bikeshare building had an independent finite inventory sampled from its native building capacity (452 for the tested underground station). It created a physical bicycle only for an eligible nearby pedestrian's offer. The building panel counted parked vehicles and `status.txt` reported available inventory.

Eligible pedestrians choose the nearest available bikeshare pickup within the configured radius (250 meters by default), anywhere in the city, regardless of train use. Stations are indexed spatially, with a shared rotating offer budget to avoid favoring the first queried neighborhood. Garage pickup is preferred within a building that also has surface lanes; surface-only facilities use native parking correction to place bikes in their rack slots. A citizen cannot hold concurrent loans from different stations. Each loan always returns its credit to its original account, even if the building is subsequently removed. Eligible travelers must have a valid household, an eligible travel purpose, no live personal bike, no car reservation, and a sufficiently distant destination. Children are excluded. The provider sets the native keeper pair and invalidates the existing route once, without changing the destination or purpose and without submitting a custom path query. The native pathfinder decides whether to use the bike. Unused offers are withdrawn and their stock reclaimed.

The rental remains attached to its borrower through shop, school, and other intermediate stops. Reaching home ends the rental and reclaims the parked development build bike. A credit becomes available again only after its native entity is gone. Native bike disappearance also restores exactly one credit without asserting that home arrival occurred.

Physical prefilling, returned-bike pickup, custodial ownership, overnight collection, and the private native-queue observer are disabled in the active update path. Their experimental source is retained for a separate investigation. Local reuse and overnight collection have not passed live validation.

## Historical test procedure

Place Bikeshare variants using the normal bicycle parking construction menu and normal road or pedestrian access. Multiple instances of the same variant and different variants can operate simultaneously. Placement and access requirements are inherited from the original assets. Do not move it during an active fleet. The unsuccessful prefilled-fleet station had been moved with Transform; its effect on routing remains unresolved.

After loading the city, edit `ModsSettings/BikesharePrototype/control.json` in the CS2 user-data directory: set `armed` to false and `providerEnabled` to true. Keep the remaining existing settings. The file is polled during simulation every two real seconds. Loading a city disables the provider automatically. Set `providerEnabled` to false to stop new offers while existing rentals continue to be observed and reclaimed.

## Evidence and checks

`status.txt` reports capacity, available, offered, rented, and cleanup-pending credits separately for each source building. Discovery refreshes during simulation; new stations can take up to 1,024 simulation frames to appear. `observations.jsonl` records pool, lease, citizen, bike, station, actual driver, location, parking lane, and stock counters.

```powershell
dotnet run --project CityBikes.Tests -c Release
python -m unittest discover -s tests -v
python CityBikes/verify_provider.py <observations.jsonl>
```

The independent checker replays inventory transitions, rejects credit returned while a bike entity still exists, checks stable identities and native routing, and requires two distinct physical riders plus an observed home completion that restores stock within the same pool. Synthetic checker tests are not gameplay evidence. The `--circulation` and `--overnight` checks apply only to the disabled experiment.

The checker defaults to the latest retained recording run. Use `--run <id>` to inspect an earlier run. If recording begins with existing fleets, the baseline records their balances and outstanding loans. A baseline loan does not count as a newly observed rental. The checker uses transfer and recovery receipts to validate fleet balances and active loans across ledger checkpoints. The distribution journal supplies route and physical arrival details.

## On-demand rollback result on 21 October 2026

The previous single-station on-demand build passed independent replay with 20 distinct physical riders, nine restored ridden-bike credits, and two observed home completions, while conserving a capacity of 452. The empty station was repositioned with the native building relocation tool before the test. The result covers the tested garage flow.

## Archived prefilled-fleet investigation

Physical stocking passed: the native building panel showed 452/452 vehicles. Borrowing from that prefilled fleet failed live validation. The run recorded 452 parked shared bikes and 34 offers with no physical pickups before a relocation experiment. Sixteen native ResidentAISystem requests contained Bicycle and BicycleParking methods, the assigned garage target, ParkingReset, and an enabled borrower assignment while the lease was active. This confirms that ownership reached native request construction; it does not explain why the resolved route omitted the bike. Group members and independent pedestrians both declined. Waiting for scheduled routing states and preferring garage bikes did not establish pickup.

The relocation trial exposed that session inventory could retain 452 idle records while the relocated panel counted only 52 surface bikes. Relocation with a populated fleet is unsupported. The earlier successful 20-bike on-demand implementation had the same early route-withdrawal check.

## Building capacity test on 20 October 2026

The test recorded 452 distinct physically parked shared bicycles at one station: 400 in its garage and 52 in 26 surface parking lanes with two slots each. The fleet reached 452 idle bikes and zero unmaterialized credits.

A second clean run confirmed 452 of 452 in the native building panel. Waiting for routing stages produced 98 declined surface-bike offers with no physical rider. A subsequent garage-first comparison also produced no observed pickup. These results describe the disabled prefilled experiment.

## Earlier 20-bike provider result on 20 October 2026

This archived result predates circulating parked bikes, building-sized fleets, and overnight collection; it is not evidence for the new behavior.

The installed release build passed a live provider test in the disposable test city on CS2 1.6.2f1. The new building was registered, unlocked, placed beside Pearl Street near the passenger train station, and displayed its separate name and description in the normal building panel. Its native garage lane supported physical pickup.

The recorded run showed:

- 20 distinct citizens physically boarded 20 distinct bicycles and rode at least 10 meters: 18 traveling home and two shopping.
- Each observed pickup used one native route invalidation, zero explicit path requests, and the original destination and purpose.
- 134 offers and 114 releases left exactly 20 active leases: 10 offered and 10 rented. Every recorded inventory snapshot conserved capacity 20; the fleet never exceeded it.
- Ten ridden-bike credits returned after their native bicycle entities disappeared. Four followed explicitly observed home arrival and development build cleanup. The other six disappeared through native lifecycle handling without a recorded home arrival; the trace does not establish their deletion cause.
- One intermediate-stop event was observed with the borrowed bike retained. This provider run did not observe later retrieval. The earlier controlled shop test remains the evidence for same-bike retrieval after a stop.

The independent verifier passed 427 provider observations, including four confirmed home completions. The official build completed with zero warnings or errors. All 530 repository tests and 1,040 inventory assertions passed.

## Earlier provider limits

These limits describe the earlier provider experiments. Current persistent fleet and van behavior is documented in [DISTRIBUTION.md](DISTRIBUTION.md). In the earlier build, rental bookkeeping was session-only; saving and reloading could preserve native bikes and ownership while discarding development build leases. A fresh fleet after reload does not conserve the previous fleet. Use a disposable city; persistence and migration must be implemented before normal save use. Fees, budgets, a stock display in the building panel, complete round-trip/one-way classification, and a physical collection van remain future work. Inherited building upgrades have not been validated for the clone.
