# Collection feasibility probe

This optional research build was installed and tested on 23 October 2026 after explicit authorization, in the disposable Antelope Hills test city. A later trial completed one finished-rental pickup, physical van travel, cross-station delivery, and a subsequent autonomous rental at the receiving station. The first trial failed its destination-front proximity check; general handling of alternate road endpoints remains unfinished. Offline checks and synthetic fixtures do not establish gameplay behavior.

The probe has three gates: an empty van round trip, retention of one completed rental through a native ownership sweep, and one selected collection/delivery. Controls default to disabled and are disarmed on city load. There is one collection attempt per city session, with one van run active at a time. Failed attempts are not automatically retried.

## Controls and prerequisites

Control files live in `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\ModsSettings\BikesharePrototype`. The van and custody files are polled during simulation about once per real second. Entity IDs must be current positive `index:version` pairs. The IDs below are examples, not observed entities.

For provider rentals, use the existing `control.json` settings described in [PROVIDER.md](PROVIDER.md): `armed=false`, `providerEnabled=true`, preserving its other fields. Place dedicated Bikeshare stations with native road access and spare destination parking capacity. The van uses ordinary car road paths to nearby endpoints, not bicycle paths into a garage. Source and selected bicycle must initially be at least 30 meters apart. An inaccessible endpoint fails the probe.

### Gate 1: empty drive

After installing the research build with the game closed, write `van-probe-control.json` with a fresh `runId`, an existing Bikeshare dispatch station, and a parked target bicycle:

```json
{
  "enabled": true,
  "collect": false,
  "destinationStation": "0:0",
  "runId": "empty-drive-01",
  "sourceStation": "100001:1",
  "targetBike": "200001:1",
  "timeoutFrames": 65536,
  "radius": 30
}
```

`radius` must be greater than zero and at most 30 meters; `timeoutFrames` must be 1024–262144 simulation frames. The same van must physically travel at least 10 meters, reach the selected bike's road endpoint within the radius, return near its recorded launch position with separate physical movement, and be confirmed deleted. The empty run changes no bicycle or fleet credit. Only successful cleanup sets the session's internal `EmptyDriveProven` gate. Check the independent van verdict as well.

### Gate 2: retain a finished rental

Select a bicycle from an active recorded provider rental before its final home completion. Write `custody-probe-control.json`:

```json
{
  "enabled": true,
  "runId": "custody-01",
  "targetBike": "200001:1",
  "retain": true
}
```

Use `retain=false` for observation only. Retention requires an observed homeward rental, actual arrival inside the rider's home, an intact borrower/bicycle pair, native `HomeTarget`, stable legal parking, no actor in a vehicle, and an observed empty passenger buffer. School/shop intermediate stops are excluded: that bicycle remains reserved for its rider. The probe does not force a trip, change `HomeTarget`, or make an unsafe earlier dismount collectible.

A successful handoff restores the borrower's previous ownership, assigns the same parked bike to a non-citizen custodian, and holds its original fleet credit. It must then survive continuous per-frame observation for **more than 16,384 frames**. Look for `custody_owner_sweep_survived` and verify the custody journal before collection. Missing native gates leave the result incomplete; they are not bypassed.

### Gate 3: collect and deliver

Keep the retained bike in the same city session. After both earlier gates, use a new van `runId` and set:

```json
{
  "enabled": true,
  "collect": true,
  "destinationStation": "100002:1",
  "runId": "collection-01",
  "sourceStation": "100001:1",
  "targetBike": "200001:1",
  "timeoutFrames": 65536,
  "radius": 30
}
```

`sourceStation` is the van's dispatch station. The collection ledger's source is the selected bicycle's **original rental account**, which may be a different station. The destination must differ from both the dispatch station and the original account, be ready, and have free native parking/storage capacity. This is a selected cross-station delivery, not an automatic night service.

At pickup, the controller rechecks exclusive retained custody and the van's actual native path end within 30 meters. It requests deletion of that parked bike, waits for its native entity to disappear, then changes the existing held credit into cargo. Arrival at the destination's road endpoint permits exactly one allocation transfer: original `FleetSize` decreases by one and destination `FleetSize` and stored credits increase by one. The original source receives no refund. The next rider uses normal on-demand bike creation; this does not transport the same native bike entity intact.

`FleetSize` is the station's current allocation; native `Capacity` is docking capacity. Imports and outstanding rentals can make those values differ. The network's total allocation remains unchanged by delivery, and parking checks separately bound local docking. A failed retained/cargo credit remains unavailable with no automatic refund. Unresolved loaded cargo or surviving probe entities block another van run; the collection controller permits no second collection attempt that session.

## Independent evidence checks

Preserve the full appended journals. Run commands from the repository root against copies. The van checker accepts exactly one session/run; export that subset for each van run, retaining all its events, including failures:

```powershell
$probeDir = Join-Path $env:USERPROFILE 'AppData\LocalLow\Colossal Order\Cities Skylines II\ModsSettings\BikesharePrototype'
$vanSession = '<session from van journal>'
$vanRun = 'empty-drive-01'
Get-Content -LiteralPath "$probeDir\van-probe-observations.jsonl" |
  Where-Object { $row = $_ | ConvertFrom-Json; $row.session -eq $vanSession -and $row.runId -eq $vanRun } |
  Set-Content -Encoding utf8 'empty-drive.jsonl'
python -B BikesharePrototype/verify_van_probe.py empty-drive.jsonl

python -B BikesharePrototype/verify_custody_probe.py "$probeDir\custody-probe-observations.jsonl" --session '<custody session>' --run-id custody-01

# Export collection-01 from its van session using the same filter into collection-van.jsonl.
python -B BikesharePrototype/verify_van_probe.py collection-van.jsonl --collect
python -B BikesharePrototype/verify_collection_probe.py "$probeDir\collection-probe-observations.jsonl" --session '<collection session>' --transfer-id '<transferId>'
```

| Checker | Supported conclusion |
| --- | --- |
| `verify_van_probe.py` | One observed van, both physical legs, native path ends, bounded arrivals, no reported post-spawn position writes, and confirmed cleanup. `--collect` additionally checks ordered cargo callbacks and their flags; its scope is `van_movement_and_reported_cargo_callbacks`, not fleet conservation. |
| `verify_custody_probe.py` | Recorded completed-home handoff and retained identities beyond the ownership-sweep interval. It validates the runtime continuity assertion; sparse logs cannot independently prove every frame or native system scheduling. |
| `verify_collection_probe.py` | One selected held→cargo→delivered transition, confirmed bike disappearance, recorded native arrivals, and exact synchronous source/destination allocation and storage deltas. Empty-drive and custody proofs remain separate prerequisites. |

The journals have separate session IDs. Match the selected bike, van, station accounts, frames, and run/transfer identities when assembling one experiment. A passed fixture or one checker alone does not establish all three gates. Legacy `verify_provider.py` assumes fixed station allocations and does not validate cross-station transfers; use the collection checker for those deltas.

## Live trial on 23 October 2026

Installed DLL SHA256: `4E424DF17EE19E95C9BB64431338A59C78746577D2DCA132DD8BEE055CF3CC54`. The build passed Release/IL/Burst processing without warnings or errors, 1,581 pure .NET inventory/custody checks, and all 637 repository unit tests before installation.

| Gate | Observed result |
| --- | --- |
| Empty drive | `empty-drive-01`: one native van travelled 663.72 metres, reached the selected bicycle within 2.82 metres, returned within 0.13 metres of its launch point, and was removed. The independent van checker passed. |
| Completed rental custody | Bike `68663:9` remained parked under its custodian from frame 42715033 through 42731418, beyond the full 16,384-frame ownership-sweep interval. The independent custody checker passed. |
| Collection | `collection-01`: van `68673:9` reached that bike within 2.65 metres, then the bike disappeared on a later update and its one held credit became cargo without a source refund. |
| Delivery | After 910.98 metres of total native travel, the van reached its destination path end but failed the station-front proximity check. Both collection and collection-mode van checkers correctly failed. No destination credit was issued. |

The dispatch station was `389899:1`, the bicycle's original fleet was `389898:1`, and the intended destination was `389900:1`. Both affected fleet allocations remained 28; one credit remains unavailable as failed cargo. Independent replay of 8,360 provider events found no inventory-counter, identity, duplicate-loan, or early-refund violations. Subsequent live entity inspection confirmed that both the collected bicycle and cleaned-up van no longer existed. See the [failure audit and preserved traces](artifacts/playtests/van-collection-1/collection-01-failure-42743442-audit.md).

The route request and arrival predicate use different geometry. Native `CurrentLocation` road targeting can use a building's connected road and nearby road candidates; the probe additionally requires arrival within 30 metres of `CalculateFrontPosition`. The observed endpoint was 42.49 metres from the station's center. Its exact distance to the front and the selected lane's association with the station were not recorded, so the evidence does not yet establish which access point caused the mismatch. Do not enlarge the arrival radius simply to pass this trace.

Before changing arrival behavior, record the destination transform and rotation, lot size, calculated front, connected road, planned final path lane/curve position and owner chain, actual arrival lane, and distances to the front and planned endpoint. A route-only diagnostic should establish the destination access point before another bike is loaded. Failed cargo has no retry or restitution API in this build; reload the disposable test city before another collection attempt, without treating that session reset as durable recovery.

## Successful distribution trial

The diagnostic build's installed DLL SHA256 was `4F83CB506BC4343E68E1739300809725483A4984AB7DBB5E7D2CA656C72C1F76`. Release/IL/Burst processing passed with zero warnings or errors, and all 637 repository unit tests passed. Route-only mode (`routeOnly=true`, `collect=false`, with current source/destination station IDs) creates a temporary path request without spawning a van or changing bicycle stock. Its geometry fields are flat because the first diagnostic's nested fields were omitted from runtime JSON. Route-only completion is not a physical driving proof and does not unlock `EmptyDriveProven`.

The station that failed in the first trial was tested again. Two route previews chose its connected-road endpoint 9.50 metres from its calculated front. Empty run `empty-access-02` then drove 3,503.23 metres to the selected bicycle and back, ending on that planned lane, 0.064 metres from the planned endpoint and 9.57 metres from the front. The independent van checker passed. This validates that approach; it does not reconstruct or fix every road endpoint from the earlier failed trial.

| Step | Runtime evidence |
| --- | --- |
| Retain completed rental | Bike `267533:7`, rider `103375:1`, original fleet `360821:1`; retained at frame 42816958 after actual home arrival. It survived through frame 42833343, beyond the full ownership-sweep interval. The independent custody checker passed. |
| Choose receiving station | The nearly full original destination was replaced with actively used station `360823:1`, with spare stock capacity. A route preview reached its connected road 2.75 metres from its front. |
| Collect | Dispatch station `281611:1` spawned van `89204:39`. Native pickup occurred within 5.74 metres of the selected bike; native bike removal was observed on the following update before held credit became cargo. |
| Deliver | At frame 42845570 the same van arrived within 4.71 metres of the receiving station's front. It travelled 1,840.01 metres total with two native path requests and zero reported post-spawn position writes. Its removal was confirmed. Both the independent vehicle and collection checkers passed. |
| Preserve finite stock | Original allocation changed 48→47; destination allocation changed 30→31. Original stored stock remained 36; destination stored stock changed 7→8; cargo changed 1→0. Total network allocation remained 1,456 across 14 stations. |
| Borrow again | A fresh destination offer at frame 42846752 led to rider `339438:1` boarding `269535:63` at frame 42855264 and moving at frame 42855776. Its itinerary was not controlled and it had zero explicit path requests. |

Independent replay of 2,706 current-run provider events, accounting for the verified allocation transfer, found no counter, overlapping-loan, identity, or early-refund violations. Stock credits are fungible: the subsequent rental proves the receiving station continued to offer and lend normally after delivery; it does not identify a particular stored credit as the credit that was lent. The next native vehicle was `ElectricScooter01`, one of vanilla's bicycle-mode vehicles. The collected native entity is not recreated with the same identity.

Evidence and the replay script are in [distribution-02](artifacts/playtests/distribution-02/inventory-and-next-rental-audit.json). The custody, vehicle, and collection verdicts are stored separately in that directory. Geometry previews are in [station-access-02](artifacts/playtests/station-access-02/route-diagnostics.jsonl). The first route-only attempt failed because it had skipped initialization of the van's routing parameters; the corrected diagnostic initializes those parameters before querying.

The next service step is repeatable one-bike dispatch: select eligible completed rentals, choose a station needing stock, validate its actual access route before loading, reserve destination capacity, and recover from route or station changes. The later bulk model should keep a finite cargo manifest and visit several pickup/delivery stops per van, retaining the same per-bike conservation rules. Visual cargo and loading animations are outside this work.

## Limits

This is session-only research with no save/reload support or migration. Native entities may survive a save while prototype accounting is discarded; loading another city disarms the probes and discards their proof state. Keep the trial disposable. Automatic night dispatch, batching, persistence, and a production collection service are outside this probe.
