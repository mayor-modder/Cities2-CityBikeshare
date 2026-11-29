# Immediate returns and custodian cleanup implementation plan

**Goal** Implement the approved return and cleanup rules against the City Bikes build matching the installed DLL.
**Spec** ../specs/2026-11-22-unreachable-returns-and-custodian-cleanup-design.md
**Execution** Native C# implementation using Unity Entities, the existing fleet ledger and the existing .NET regression harness.

## Return eligibility

- [x] In PickupLoadingAccess distinguish an exhausted, valid loading search from missing road data, invalid coordinates and the 128-iteration search limit. Preserve existing successful access results for collectors.
- [x] In PathOnlyReturns and DistributionService act on confirmed failures, using the origin reservation and native removal transaction. Keep old pending returns readable and preserve rider, cargo and destination-capacity checks.
- [x] Exercise the access classification and existing save/reload and exactly-once ledger scenarios in PathOnlyReturnTests.

## Custodian lifetime

- [x] Audit terminal lease removal paths and retire owned markers when the native bike no longer requires them.
- [x] Add bounded candidate selection after save restoration. Check marker identity, lease and service references, ownership and live vehicle keeper links before disposal. Track examined, reclaimed and deferred records.
- [x] Exercise cleanup guards, ownership ambiguity and repeat processing. Build the same public flavor as the installed mod and run the project regression harness and Python evidence tests.
- [ ] Leave live validation to a named copied save after an authorized install with Cities II closed.
