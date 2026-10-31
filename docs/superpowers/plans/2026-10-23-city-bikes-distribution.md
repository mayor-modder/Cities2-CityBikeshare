# City Bikes distribution implementation plan

> **For agentic workers:** Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox syntax. The user requested autonomous completion; do not pause between milestones for routine approval.

**Goal:** Complete automatic, finite, persistent bike collection and redistribution with real native van travel.
**Architecture:** Preserve native rider choice and on-demand station pickup. Separate pure accounting/policy, per-save state, physical custody, native van transport, and dispatch; transactions connect those layers.
**Tech stack:** Existing C# net472 CS2 1.6.2f1 mod, Unity ECS/native navigation, pure net8 test harness, Python evidence checkers.
**Spec:** docs/superpowers/specs/2026-10-23-city-bikes-distribution-design.md

## Global constraints

- Work only in the existing codex/bikeshare-multiple-stations worktree; preserve all prior prototype work and branding.
- Fetch origin --prune before a fresh investigation/execution turn and inspect refreshed tip. Current verified main is 232ac5f.
- No commit/push/publish/version bump. Preserve CRLF in existing C# files.
- No forced citizen destination, purpose, or custom rider path. No post-spawn van position writes.
- No credit refunded while its physical asset or cargo remains available elsewhere.
- Save and close CS2 before installing; retain prior build and disposable save. Keep only the current two local mods.
- Default window 01:00–05:00; daytime trigger 20%, relief target 60%, overnight target 80%; van capacity 8, max 8 stops, one van/station and network cap 8. Validate/configure these values.
- Completion requires live acceptance, not synthetic fixtures alone.
- No visual cargo/animations, fees/budgets, or public release in this scope.

## Review focus

- Reload during deletion/loading must not mint a credit or lose a cargo manifest (tasks 1, 2, 7).
- A returned bike simultaneously selected by a rider and dispatcher has exactly one claimant (tasks 1, 3).
- Station moved or demolished after routing cannot receive delivery at its old endpoint (tasks 4, 5).
- Collection disabled while cargo exists must preserve and drain that cargo (tasks 5, 6).
- Native owner repair, missing citizens, full parking and retained school/shop bikes must not be mistaken for finished rentals (tasks 2, 3, 7).

## Task 1: Finite transaction model

**Files:** Extend ProviderInventory.cs, ProviderFleetBook.cs; create DistributionPolicy.cs and DistributionLedger.cs under BikesharePrototype; add DistributionLedgerTests.cs to BikesharePrototype.Tests.
**Interfaces:** Pure types for persisted fleet/asset state, source and destination reservations, idempotent load/delivery/cancel, snapshot/restore. Existing provider TryReserve/MarkRented/Release behavior remains compatible.
- [x] Write failing tests for destination reservations, same-source return, partial delivery, duplicate callback, competing rider/collector claim, unavailable cargo refund, and removed destination.
- [x] Implement atomic transitions; keep network asset count invariant and distinguish capacity from fleet allocation.
- [x] Add snapshot roundtrip tests and malformed/duplicate snapshot rejection.
- [x] Run dotnet run --project BikesharePrototype.Tests -c Release; record assertions and results.

## Task 2: Save-scoped state and reconciliation

**Files:** Create CityBikesPersistence.cs and serialized components/state adapters; modify BikeshareProbeSystem.cs, ProviderLease.cs and provider account restoration.
**Interfaces:** Native ISerializable with entity remapping; restore accounts/leases before offering or dispatching; expose load readiness and migration status. Verify actual installed assembly APIs before coding.
- [x] Inspect native serialization examples and confirm supported system/component lifecycle.
- [x] Persist fleet balances, stable loan/operation identities, entity references, borrower previous ownership, lease progress and custody; restore with validation.
- [x] Implement explicit legacy-state quarantine/reconciliation without identifying bikes merely by common bicycle prefab.
- [x] Ensure old-save reload and city switch reset runtime caches but never reset saved allocations.
- [x] Add pure serialization/reconciliation tests and compile. Live save-state matrix is task 7.

## Task 3: Automatic finished rentals and local reuse

**Files:** Create ReturnedBikeService.cs, modify BikeProviderSystem.cs and ProviderLease.cs; reuse CustodyProbePolicy.cs gates; leave archived ReturnedBikePool.cs disabled.
**Interfaces:** Enumerate eligible returned bikes; exclusive TryReserveReturned and collection claim; confirm native deletion before MarkCargo; expose parked position/custodian. Provider observer skips service-owned assets.
- [x] Test home completion vs intermediate stops, passengers, stale owner pairs, and simultaneous claims.
- [x] Track homeward intent before completion and apply proven non-citizen custody handoff automatically to every eligible lease.
- [x] Preserve rider ownership during intermediate stops and restore previous ownership only at safe completion.
- [x] Offer returned bikes to nearby eligible pedestrians using original destination and one native replan; declined offers return to custody safely.
- [x] Record abandonment/missing-entity reconciliation without deleting another rider's bike.
- [x] Compile and run pure tests; later live proof must include a second rider.

## Task 4: Repeatable native van transport

**Files:** Create DistributionVanSystem.cs and DistributionRouteAccess.cs; reuse proven prefab and native path logic from VanProbeSystem.cs; register in Mod.cs.
**Interfaces:** Route preview, dispatch/depart/arrived/failed callbacks, persistent van identity and manifest association; physical transport never directly edits stock.
- [x] Test route-access acceptance on connected edges and invalid/moved targets using extracted pure predicates.
- [x] Validate pickup and receiving building/road access before loading, validate each actual native route endpoint at arrival, and retain/reroute cargo when the receiving route fails. Receiving paths are calculated after loading rather than precomputed for every candidate.
- [x] Spawn road-only van; support sequential stops, actual-current-lane replans, bounded retry and observed cleanup.
- [x] Emit physical distance, planned/actual endpoint, state and reason; resume/replan saved vans without spawning duplicates.
- [x] Run empty multi-stop route in test city before enabling cargo.

## Task 5: Dispatcher, reservations and bulk service

**Files:** Create DistributionService.cs and DistributionSettings.cs; integrate tasks 1–4 and time system.
**Interfaces:** Dispatch tick consumes returned assets/station snapshots, settings and actual game time; chooses tours; applies ledger operations only from validated transport callbacks.
- [x] Test window boundaries, midnight wrap, shortage hysteresis, donor surplus, receiving reservations, capacity-one and capacity-12 manifests.
- [x] Start capacity one; automatically select returned bike, depot and needy receiver, then complete multiple successive tours.
- [x] Add bulk pickup, partial delivery, multi-destination tours and station-to-station surplus transport.
- [x] Avoid thrashing and starvation with stable scoring, cooldowns, bounded scans and dispatch limits.
- [x] Implement destination-full/removal reroute, path failure backoff, loaded van loss recovery, disable/drain behavior and retired source account handling.
- [x] Ensure no normal stock refund substitutes for actual delivered cargo.

## Task 6: Player controls and useful status

**Files:** Mod settings/localization and CityBikes status binding or minimal supported UI; update PROVIDER.md/README.md.
**Interfaces:** Validated settings feeding task 5; per-station available/rented/returned/inbound/cargo/van status and explicit unreachable/recovery reasons.
- [x] Expose collection toggle, overnight window, shortage settings, van capacity/count limits, and lending enablement without hand-editing probe files.
- [x] Report stock separately from native parked vehicle count; add operational status using supported game UI, keeping technical debug output out of normal user flows.
- [x] Bound journals and preserve concise evidence export; keep approved artwork and camera focus on tested van.
- [x] Verify settings persistence, invalid input handling, and disabled-service behavior.

## Task 7: Live failure and save/load matrix

**Files:** Extend/create verify_distribution.py and tests/test_bikeshare_distribution_evidence.py; artifacts/playtests/distribution-service.
- [x] Run complete build and pure checks; run python -m unittest discover -s tests -v.
- [x] Save test city, stop, install hash-checked local artifact, restart and confirm only City Bikes and CS2MCP.
- [x] Prove repeated autonomous one-bike collections, then bulk pickup/delivery and station rebalance.
- [x] Prove same-bike intermediate retrieval and different-rider returned reuse, preserving native travel choice.
- [x] Save/reload offered, rented, returned, loading-intent, cargo and delivered-account states; reload older prototype saves through the native city-load boundary. Reconcile exact identities, inventory and progress clocks.
- [x] Exercise no path, full/removed/moved receiving station, competing reservation, disable with cargo, and native entity loss. Full garage coverage uses injected native occupancy with immediate restoration, followed by wait/reopen delivery.
- [x] Independently replay stock transitions, physical travel geometry and protected-loan refunds; compare identities and pre/post counters.

## Task 8: Soak, review and handoff

**Files:** design/plan completion notes, README/PROVIDER/COLLECTION_PROBE, artifact evidence reports.
- [x] Simulate 72 hours including overnight and daylight relief; verify inventory/orphan counts and measured runtime processing.
- [x] Fresh independent reviewer checks new code and integration boundaries, using before/after snapshot diff because changes are uncommitted.
- [x] Address important findings with regression tests and targeted reruns.
- [ ] Leave verified build installed, test city saved and camera on a service van; report precise achieved gates and any remaining limitations.
- [ ] No public-release claim; release readiness is a separate cities2-mod-release workflow.

## Current verification

The current local build compiles with zero warnings/errors. The pure model passes 55,483 checks; the full Python repository suite passes 668 tests. Fresh independent review accepted the ownership/recovery, physical access, movement watchdog, spatial search and pending-path sequencing fixes.

Native proofs are indexed in artifacts/collection-service/progress.md. They cover one-bike and bulk service; same-bike intermediate retrieval and different-rider reuse; exact native reload during custody, loading and cargo; legacy quarantine; lost vans and physical replacement rendezvous; missing remote reoffers; moved and removed receivers; and full-garage rejection followed by retained-cargo delivery after capacity reopens. The full-garage fixture temporarily changes a native occupancy counter; it does not populate a garage with physical bicycle entities.

The final native reload preserved every account/asset/loan state, all inventory counters and van progress clocks. Fourteen stations share a constant allocation of 1,118 bikes. Native UI appearance and large-city scale remain unverified; options persistence and invalid-value handling are covered.

## Final three-day acceptance gate

Installed DLL SHA256: 9ACD254EBB8269445D67580368BB7920403A1754A05E18216A20354ADCF69D24. Clean baseline native save asset: 1d47713ff13f4d61057e4a3bbb09eef2.

The clean run uses service session 0402ecab60934c0c8ec473ee9ffe3d0d and provider run 9e2fe5a8c5db42a0a407d3af4fad35a3, from frame 10292955 to target 11079387. All fault actions are disarmed; collection uses the normal eight-bike defaults. Evidence prefix: artifacts/playtests/distribution-service-1/clean-final-72-hour. This gate passed at exact frame 11079387. Final native save: Lincolnia City Bikes Validated Service. Verdict: clean-final-72-hour-verdict.json; 383 checkpoints, zero failed samples, 577 verified new-tour deliveries, 192 completed tours, 1,262 pickups, 376 retrievals, constant 1,118 allocation and zero invalid refunds.

Earlier interrupted runs are not passed three-day gates. A previous monitor included native Game.Tools.Temp vehicle previews in its uncontrolled-van count; the captured first failure proves that classification error, while later raw failures were not retained. The current query excludes Temp, and the monitor retains every failed raw snapshot. Each final evidence ledger is bound to its session and start frame.
