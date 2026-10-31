# Efficient City Bikes collection rounds

## Requested behavior

Distribution trucks hold 90 bikes. Plan and reserve pickups before selecting a vehicle: use a van for a load within the configured van capacity (currently eight), and a truck only for more than that. Keep overnight collection and daytime shortage relief. Prefer substantial loads on compact routes; do not drive across town for isolated bikes merely to approach capacity.

## Evidence

The current live journal records tour fdad74fb071d4ee5b84a9837e92baedd collecting and delivering 21 bikes to station account 7bd217362b9f489eb79bc00588d3da0e without skipped pickups. It loaded 11 near the station, eight nearby, and then one at each of two distant roads. The planner sorts parking lanes by distance from the source depot, limits both vans and trucks to eight distinct parking lanes, freezes the asset list at dispatch, and does not optimize the successive travel legs. The current truck-selection cutoff already counts planned assets, but actual successful reservations must determine the final selection.

## Proposed approach

Group eligible returned bikes by their usable road loading stop, rather than treating each parking lane as a separate stop. Build bounded candidate rounds using available bike counts and the added journey needed to visit each stop and return to the receiver. Prefer dense groups; evaluate stop ordering and remove expensive one-bike detours. Use a separate larger truck stop budget, bounded planning work, and native road-route estimates for shortlisted alternatives so one-way streets and access constraints are reflected in the choice. Reserve actual assets and receiving space, then select the smallest suitable vehicle. Re-evaluate nearby opportunities after a skipped pickup or stop, within the remaining capacity, route budget, and destination demand.

For daytime shortage relief, return a useful partial load when further collection would substantially delay delivery. Overnight rounds may spend longer gathering a fuller load. Ninety is a capacity, not a minimum dispatch requirement or a reason to wait indefinitely. Keep rider reservations, valid rack custody, loading access restrictions, and fleet conservation unchanged.

## Alternatives

Only changing the capacity and sorting stops nearest-next would be smaller, but would retain the sparse-stop limit and could still send a truck on distant one-bike detours. A global optimal vehicle-routing solver would be substantially more complex and expensive in simulation. The recommended bounded planner addresses load density and route efficiency without attempting a citywide optimum.

## Compatibility and validation

Existing tours and their cargo must remain conserved across save/load; a legacy truck already carrying more than 90 completes delivery without losing bikes or taking additional cargo. New tours use the new capacity. Tests cover eight versus nine reserved pickups, capacity 90, dense versus sparse candidates, one-way/access failures, lost reservations, destination limits, route top-ups, and loading/save recovery. Build and repository checks precede installation. Live verification compares planned/reserved/loaded/delivered counts and travel per bike, including the observed 19-nearby-plus-two-distant case. No restart or installation has occurred for this change yet.
