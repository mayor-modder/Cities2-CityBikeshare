# Immediate returns and custodian cleanup

## Return rule

Start the return on the first definitive finding that a finished, parked, unclaimed shared bike has no connected van loading point within the existing 200 m walk limit. Evaluate new returns and already parked bikes during normal service throughout the day. Preserve local reuse and physical collection for reachable bikes. Missing route data, exhausted tick budgets, temporary cooldowns and busy vans defer the decision. Revalidate custody and rack identity before acting.

Reuse the existing path-only return transaction. Reserve one available space at the original supplying station before requesting native bike removal. Complete the existing fleet credit once removal is confirmed. A full or unavailable origin leaves the bike parked and eligible for reuse. Preserve reservations and credit identity across save and reload.

## Custodian lifetime

Release a City Bikes custodian when its last legitimate use ends. Audit lease reassignment, cancellation, return, transfer and restoration paths for lost references. Once the save and its leases have finished restoring, examine older mod-owned custodians incrementally under a per-update work budget. Verify that each candidate is unused by the service and by any live bike or recovery operation immediately before disposal. Preserve ambiguous records for rechecking. Cleanup changes no fleet balance. Keep counters for examined, reclaimed and deferred records so progress is measurable without scanning the whole city each update.

## Approaches

Waiting for overnight collection would give local riders longer to reuse a stranded bike. The selected rule returns it on the first confirmed access failure. Reuse the installed build's narrower path-only transaction to preserve its save and accounting guarantees. Reclaiming old custodians also requires a separate pass because a rental can no longer release a reference it has already lost.

## Verification

Exercise immediate return, temporary access uncertainty, an unavailable origin, a concurrent claim, and save/reload between native removal and stock credit. Verify that repeating a return leaves fleet totals unchanged. Verify that cleanup preserves attached, referenced and ambiguous entities, reclaims a verified orphan once, and processes a backlog in bounded batches. Validate on a named copy of the city before applying the build to normal play.
