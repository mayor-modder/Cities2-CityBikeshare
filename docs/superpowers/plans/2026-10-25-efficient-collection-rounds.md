# Efficient collection rounds implementation plan

> **For agentic workers:** Use superpowers:executing-plans to implement this plan task-by-task. Continue in the existing isolated worktree; no commits or pushes are authorized.

**Goal:** Build compact collection rounds, select vehicles after reservation, and cap new trucks at 90 bikes.

**Architecture:** A pure bounded planner ranks successive pickup stops by extra native driving distance per available bike. An asynchronous transport cost cache supplies directed road distances using the same loading access points and vehicle rules as live trips. Service integration reserves exact assets and receiving capacity before choosing the vehicle and can append nearby pickups within remaining route and load budgets.

**Tech stack:** C#, Unity ECS/native pathfinding, existing console tests and Python evidence checks.

**Spec:** docs/superpowers/specs/2026-10-25-efficient-collection-rounds-design.md

## Global constraints

- New trucks hold 90; use a van when actual reserved cargo fits its configured capacity (currently eight).
- Keep finite credits, intermediate-stop reservations, overnight service and shortage relief.
- Respect existing valid local-road loading access and receiving space.
- Preserve legacy cargo above 90; allow delivery but no further pickup above the new limit.
- Bound path requests, cache size, candidate count and planning work. Pending or failed road estimates cannot become free paths.

## Tasks

- [x] Add CollectionRoutePlanner.cs and CollectionRoutePlannerTests.cs. Test the observed 19-nearby-plus-two-distant scenario, dense batches up to 90, asymmetric/failed/pending road costs, stop/capacity/destination bounds and deterministic ordering. Watch failures before implementation. The API accepts candidate IDs, positions/counts, start/receiver IDs and a directed cost callback returning NaN pending or infinity unreachable.
- [x] Add CollectionRouteCosts.cs to DistributionVanSystem. Resolve grouping keys from usable lane and a short spatial bin. Create AccessLane markers for native estimates, cache directed results, expire stale results and clean markers/requests on city load. Expose bounded planner metrics for live checks.
- [x] Add CollectionRoundDispatch.cs. Replace depot-sorted pickup selection with planned groups, retain donor support, reserve assets and inbound capacity before choosing heavy, and append bounded nearby top-ups when a manifest finishes. Keep old saves compatible with 90 or legacy 200 capacities. Record planned counts/stops/distance and native-cost workload in evidence.
- [x] Run console tests, full Python repository tests and release build. Review conservation, pending-request cleanup, save compatibility and top-up bounds. Install while closed, reload the preserved current city, and observe planned and actual collection/delivery counts. Preserve the save before restart and keep the camera near the tested trip.

## Review focus

- Partial reservation must downgrade to a van when at most eight assets remain.
- One-way and disconnected roads must not be scored using straight-line distance alone.
- Candidate churn must not starve a stable nearby route or create unbounded requests.
- Restart during pending estimates must not leave visible props or unowned entities.
- Existing over-90 cargo must be delivered without duplication or deletion.
