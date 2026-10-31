# City Bikes inventory bars implementation plan

**Goal:** Add the approved native-style Bikes available and Bikes onboard capacity bars to selected-info panels.

**Design:** A read-only native info section exposes stored station stock/capacity, or the selected owned service vehicle's actual cargo/tour capacity. A small UI module registers that section using the installed game's InfoSection, InfoRow and CapacityBar components. Ordinary stations, private vehicles, mail and parking counters are unchanged. Selecting a tractor or its attached trailer resolves the same tour. Pending inbound deliveries and bikes reserved for riders are excluded from available stock.

**Architecture:** BikeInventorySection performs selection gating; BikeInventoryDisplay provides a bounded read-only projection from existing service records. bikeshareprototype.mjs renders the native capacity bar without a separate UI framework or custom CSS. Package it with the DLL in the existing local deployment target.

- [x] Add a failing UI contract test for both labels, live counts, capacity, and native component reuse.
- [x] Implement read-only selection projection, native section and UI module; register and package them.
- [x] Run the narrow UI test, Release build, and repository unittest gate.
- [x] Save the current city before installing; restart only when user is ready. Verify station and vehicle bars, selection changes and live updates in game.

**Limits:** No fleet, routing, station capacity or graphics material changes. No commits, version bumps or publishing. Do not enable test camera follow. Preserve current city and mod set.
