# City Bikes fleet follow-up

User-approved scope: inspectable bikes aboard/capacity; black City Bicycle for new shared bikes; vans collect physical bikes only; stations with capacity100+ dispatch real articulated trucks carrying200 bikes. Preserve current city, private bicycles, existing cargo and finite accounting. No automatic game restart during current play session.

1. Confirmed missing bike: reconcile one noncargo/nonloading finite credit to its source, restore borrower and remove recovery marker; do not dispatch empty recovery trips. Existing cargo and durable loading intents remain on their tours. Test exactly-once release, borrower reuse, no cargo theft and unchanged network allocation.
2. New shared bikes select native City Bicycle only. Black paint is applied only to positive City Bikes lease identities; no changes to the vanilla prefab or privately owned bikes. Existing rentals finish safely. Inspector name displays bikes aboard / vehicle limit, refreshed only on count changes.
3. Large stations use a private native tractor/trailer pair with200-bike capacity; smaller stations retain configurable vans. Preserve trailer controller/layout, native movement, cleanup and save/load identity. Persist per-tour capacity/type. Plan pickups by parking location so200 means actual bulk capacity rather than eight bike-entity stops. Test fallback when native truck unavailable and partial delivery at small receivers.

Roundabout report: observed obstruction was manually removed; cause unverified. Existing marked-vehicle timeout/cargo recovery remains active. Larger vehicles require a focused native roundabout/turning test; do not claim that bug fixed from source alone.

Verification: focused pure policy/model checks, clean build, repository gate, then one disposable live save/reload and native count/black City Bicycle/physical collection/articulated truck check. Keep live play undisturbed until install time.

Private-bike exclusion is deferred at the user's agreement. Keep normal public parking and shared returns. Runtime evidence at680399:5/30-space BicycleParkingArea01 showed30nativeparked,0sharedstored,14inbound and repeateddelivery_blocked. Dispatch now uses min(sharedFree,nativeCapacity-nativeParked-otherInbound), including ownreservation correctly at reroute. Legacyquarantined stations are not delivery targets.
