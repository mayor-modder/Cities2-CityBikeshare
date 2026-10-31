# City Bikes collection and distribution design

## Intent and authority

Turn the successful one-bike research probe into an automatic, finite bikeshare service that can be left running and survives saving and reloading. The user approved overnight collection plus daytime shortage relief and authorized continued implementation and live testing while away on 23 October 2026. Existing authorization covers saving, restarting, and local test installation. No commits, pushes, merges, publishing, or release/version changes are authorized.

## Existing evidence

The collection probe completed retained-bike pickup, 1,840 m of native van travel, a cross-station allocation transfer, and a subsequent autonomous rental. This proves a selected operation, not a service. Existing accounting and custody are session-only; one failed delivery strands its credit. On-demand station pickup works. Prefilled fleets and returned-bike reuse have not yet passed live validation. A previous station-front distance check rejected an actual path endpoint, so access geometry must be fixed rather than increasing its tolerance. See BikesharePrototype/COLLECTION_PROBE.md and PROVIDER.md.

## Chosen architecture

Use a dedicated City Bikes dispatcher, finite manifest, and native car navigation based on the proven isolated van prefab. Keep the rider's destination and purpose unchanged. Extend the proven on-demand station provider, not the unsuccessful physical prefill experiment. Bike stock represents finite assets: a native parked bike becomes cargo only after confirmed deletion at an arrived van; delivery converts cargo into destination stock, and the next rental materializes a new native bike.

Alternatives: native postal AI would give batching but brings unrelated postal resources, service requests, and accounting; decorative vans plus teleportation would not satisfy actual collection. Neither is the implementation approach. Native paths with our own state machine provide control and observable conservation.

## Required behavior

- All dedicated bike-parking variants continue to lend independently using building capacity as initial finite allocation.
- A rented bike stays reserved through school, work, shopping and other intermediate stops. A confirmed home completion releases it; merely being parked, midnight, or time elapsed does not end a journey.
- A finished, empty, legally parked shared bike is held by a non-citizen custodian. It can be borrowed by a nearby eligible pedestrian, without moving it to a station or changing the pedestrian's destination. If native reuse cannot be proven, do not silently replace it with teleportation: preserve the collection service and report that unmet acceptance gate.
- A collection reservation and a rider reservation cannot both own the same bike. A rider who has already reserved a bike wins; collection chooses another.
- No unlimited overnight household ownership: finish the lease on confirmed final arrival. Disappearing citizens, demolished homes, and broken ownership are explicit reconciliation cases, never a reason to take a bike from a current rider.
- Normal collection window defaults to 01:00–05:00 simulation time. Daytime relief starts when station available stock falls below 20% of capacity, and delivers toward 60%; overnight targets 80%. These are implementer-selected configurable defaults, not previously specified user numbers.
- Start with van capacity 1 to prove repeated service, then default to 8 bikes (user-selected, configurable) and at most 8 stops per tour. Default one active van per road-connected station, network cap 8. A service limit is not permission to create more bikes.
- Any station with valid road access may dispatch. Pedestrian-only stations can lend; inaccessible van access must be reported rather than inventing a road connection.
- Prefer nearby finished bikes and genuine receiving deficits. After loose-bike collection is working, surplus station stock can also be carried to depleted stations. Never remove more than the donor's target/reservations permit.
- Batch physical pickups, then deliver to one or more stations. No stock becomes usable before arrival. Unload only the quantity still accepted; retain or reroute the remainder. Return to a usable depot before retiring a van.
- Use route endpoints tied to the station's road access or the bike's actual legal parking location. Revalidate target, access, path end, passengers, and position at arrival. No post-spawn van teleport.
- Reserve inbound capacity and source stock before committing work. Reservations expire or cancel safely; ledger changes are idempotent.
- Route failure, destruction, station removal, relocation, blocked parking, and disablement must not duplicate bikes or silently erase cargo. Bounded reroutes/backoff and explicit recoverable stranded stock are preferable to fabricating a successful delivery.
- Save all fleet assets, active leases, custody, cargo, reservations, and relevant settings in the save with remapped entity references. A JSON file keyed only by raw entity index is not persistence.
- Loading the same save twice, loading an older save, or switching cities must restore exactly that save's state. New installations must not silently mint a full fleet around legacy surviving prototype bikes: identify only positively owned entities, quarantine ambiguity, and expose migration status.
- Enable/disable collection independently of lending. Disabling stops new dispatch, drains or safely preserves existing work, and does not steal rented bikes.
- Provide useful stock/service status and configurable schedules, van limits, and thresholds. Preserve the approved black van, logo positions, and station signs.
- Keep logs bounded; avoid citywide scans every frame. Record transitions, counters, failure reasons, and route metrics. Camera follows the vehicle under live test when possible.

## Conservation

Every registered fleet credit must be in exactly one state: stored, offered, rented/reserved for its rider, returned/available locally, reserved for collection, loading, cargo, or recoverable/quarantined. Source-to-destination transfers conserve the network total. Native disappearance and cancellation have explicit single-credit reconciliation. Capacity reservations are claims on space, not additional bikes. New station creation is an explicit fleet addition; station deletion retains its outstanding assets under a retired account until transferred or explicitly retired.

## Non-goals

Visible bikes inside vans, loading animations, fare collection, maintenance budgets, a QR reservation website, publishing, and broader artwork changes are later work. Full arbitrary one-way itinerary inference is deferred: home completion is the safe default; tourism/departure or other explicit completion rules require their own evidence before enabling.

## Acceptance

1. Repeated autonomous one-bike trips across at least two stations without manually selecting a rider or bike.
2. Same-bike retrieval after an intermediate stop remains intact.
3. Returned bike borrowed by a different nearby rider without a forced destination/path.
4. A single van picks up at least two bikes, physically transports cargo, and delivers in bulk; destination lending continues.
5. Overnight dispatch and daylight shortage relief are observed, with no dispatch when neither condition applies.
6. Failures and concurrent claims preserve exact stock totals; full/removed destinations do not receive stock.
7. Save/reload tested while rented, returned, loading, and carrying cargo, plus a city switch and older-save reload.
8. All native routing and ledger checks pass, Release/IL/Burst build succeeds, pure .NET tests and repository unittest gate pass, and a fresh independent code review is addressed.
9. A multi-day disposable-city soak completes with no growing orphan population or inventory drift. Failed gates are reported explicitly; do not call the whole service complete from compilation alone.
