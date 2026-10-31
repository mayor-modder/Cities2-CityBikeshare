# Bikeshare mechanics proof

The controlled experiment passed in Cities: Skylines II 1.6.2f1 on 20 October 2026. A real passenger left a train, acquired a newly allocated native bicycle at a public parking facility away from home, rode to an operating shop, parked, and retrieved and rode that exact bicycle afterward. This establishes that acquisition away from home and retention through an intermediate stop are feasible using native citizen/bicycle ownership and movement systems.

A subsequent [autonomous pickup spike](AUTONOMOUS_PICKUP.md) separately demonstrated pickup on an unchanged homeward trip using a vanilla replan and zero custom path queries.

## Observed case

The test ran in Antelope Hills. The prototype used a native ResetTrip event to insert a shop visit into one returning adult passenger's itinerary and queue the original homeward trip afterward. It allocated one bike and submitted controlled bicycle/walking path requests for acquisition and retrieval. Native systems performed the movement, boarding, parking, arrival, and departure. No citizen or bicycle was teleported, and no purchase transaction was requested.

| Observation | Recorded evidence |
| --- | --- |
| Train passenger | Citizen `980339:1`, train `723126:1`; first observed at frame `41673538` |
| Exit and allocation | Frame `41674626`; provider `777032:1`, home `971021:1`, bicycle `62257:17` |
| Actual pickup | Frame `41685922`; citizen was the bike's driver, at its original parking point |
| First ride | Frame `41687010`; observed movement exceeded 10 m |
| Shop arrival | Frame `41697842`; citizen inside commercial building `1087183:1` |
| Bike retained during stop | Same bike parked 19.29 m from the shop in lane `935858:1`; keeper references remained paired on a second observation at frame `41697858` |
| Retrieval | Frame `41699266`; same citizen drove the same bike at the recorded parking point, using new creature actor `87273:17` |
| Resumed ride | Frame `41699762`; observed another 10.43 m of movement |

The shop was 1.358 km in a straight line from the pickup point. This is destination separation, not a measured route length. The temporary creature actor changed after the stop, while citizen and bicycle identities remained the same.

The independent checker returned `passed` for run `dca246ce85634e7c822d1fed951df4ca`, case `b72a76c3c9824d3a8f0215051d769e03`. Local runtime records are preserved under `artifacts/playtests/attempt-5/`: the complete `observations.jsonl`, a `successful-case.jsonl` subset including the controlled-visit request, control settings, status, and mod log. These ignored artifacts contain runtime observations and are not synthetic fixtures. An earlier interrupted case remains separately failed in the complete trace; its observations do not contribute to the successful case.

## Findings from unsuccessful attempts

- Cached train passenger actors can lose their Resident component before the entity itself disappears. Component and citizen identity checks are required before reading cached witnesses.
- Public bicycle garages keep a non-null building access restriction. Public access is expressed through the lane's AllowEnter/AllowExit and Disabled flags. The live city confirmed this arrangement.
- The natural afternoon train arrivals checked by the diagnostic run offered homeward trips rather than eligible school/shop trips. A controlled itinerary was needed to test the mechanics independently of trip demand.
- A nearby shop can make walking cheaper than collecting a bike on the opposite side of the station. Increasing the controlled destination separation from 250 m to 750 m produced the successful cycling case.

## Work remaining for a playable mod

1. **Providers and finite inventory.** Define the provider building or facility option, its inventory target and available bikes, and create a bounded city fleet. Specify whether available bikes occupy physical garage slots or a virtual supply. This probe allocates one bike on demand; it does not implement a fleet or provider UI.
2. **Autonomous acquisition and routing.** Make a nearby public bike available during native trip planning, including after train arrivals. Evaluate walking to the provider, cycling, and destination parking against other travel choices. The native ownership pair is sufficient for the demonstrated rides, but assignment alone does not make a citizen choose cycling. The subsequent autonomous pickup spike demonstrates one working integration: provisionally assign an available bike and invalidate the previous route once, letting vanilla build the replacement query. Provider selection, fleet reservations, unused-offer release and broader mode-choice validation remain.
3. **Lease lifetime.** Maintain the native BicycleOwner/PersonalCar keeper relationship for the whole rental, including school/shop stops, while recording the public fleet's permanent ownership separately. Define completion at home, an outside connection, or an explicit one-way return; do not reclaim a bike merely because a journey leg ended. Reconcile native bicycle deletion and home-arrival behavior before recycling fleet bikes.
4. **Returns and redistribution.** Use native accessible parking with free capacity for physical parking. Keep a stopped bike reserved while its rider is visiting a destination. Reclaim only completed or abandoned leases, then redistribute idle bikes immediately or overnight. Define what happens if the home provider has no free parking and prevent redistribution from taking a bike still reserved for an active rider.
5. **Persistence and recovery.** Serialize fleet and lease data with versioning and reconcile it with native entities after loading. Handle citizen death/departure, missing bikes, demolished providers, failed paths, cancelled trips, and mod removal. The current diagnostic case deliberately does not survive a city load.
6. **Economics and controls.** Add fleet targets, maintenance budgets and optional fares, with clear rules for replacements and capacity changes. Shop visitation in this test provides no evidence about rental billing or commercial purchases.
7. **Performance and compatibility.** Replace synchronous global job completion and repeated scans with bounded queries and provider indexing. Test multiple simultaneous riders, full parking, longer stops, transfers, save/load, and game/mod compatibility. Keep integration changes narrow and validate them against the target game assemblies after updates.

This proof covers an operating shop, not a school visit. It does not establish autonomous trip selection, integrated train/bike mode choice, citywide availability, fees, fleet accounting, redistribution, save compatibility, or release readiness. Keep the prototype in disposable test cities until those parts are implemented and validated.
