"""Independently validate one service session's observable inventory and native delivery evidence."""
import argparse
import json
import math
from pathlib import Path

def _identified(value):
    return isinstance(value, str) and bool(value.strip()) and value != "0:0"

def _native_arrived(row):
    distance = row.get("endpointDistance")
    return row.get("pathEnd") is True and type(distance) in (int, float) and 0 <= distance <= 30

def _capture_records(marker, field, identifiers):
    items = marker.get(field, [])
    if not isinstance(items, list):
        raise ValueError(f"invalid {field} records")
    records = {}
    for item in items:
        if not isinstance(item, dict) or not all(_identified(item.get(key)) for key in identifiers):
            raise ValueError(f"invalid {field} identity")
        key = item[identifiers[0]]
        if key in records:
            raise ValueError(f"duplicate {field} identity")
        records[key] = item
    return records


def _capture_baseline(marker):
    tours = _capture_records(marker, "inheritedTours", ("tour",))
    for item in tours.values():
        if item.get("van") != "0:0" and not _identified(item.get("van")):
            raise ValueError("invalid inherited van identity")
        if item.get("recoveryTarget", "") and not _identified(item["recoveryTarget"]):
            raise ValueError("invalid inherited recovery target")

    cargo = _capture_records(marker, "inheritedCargo", ("asset", "tour", "loan", "source"))
    loading = _capture_records(marker, "pendingLoads", ("asset", "tour", "loan", "source", "van"))
    stranded = _capture_records(marker, "strandedBikes", ("asset", "loan", "recoveryMarker"))
    assets, loans = set(), set()
    for item in (*cargo.values(), *loading.values(), *stranded.values()):
        if item["asset"] in assets or item["loan"] in loans:
            raise ValueError("duplicate inherited asset or loan")
        assets.add(item["asset"])
        loans.add(item["loan"])
    for item in (*cargo.values(), *loading.values()):
        if item["tour"] not in tours or type(item.get("stationStock")) is not bool:
            raise ValueError("invalid inherited cargo classification")
    for item in loading.values():
        if item["stationStock"] or tours[item["tour"]]["van"] != item["van"]:
            raise ValueError("pending removal must match its physical bike and collector")
    return tours, cargo, loading, stranded


def verify_refunds(service_rows, provider_rows, restored=None):
    """Caller must select matching service session and provider run before replay."""
    protected={r.get("loan") for r in service_rows if r.get("eventName")=="returned_offer"}
    protected.update(r.get("caseId") for r in provider_rows if r.get("eventName")=="provider_pickup")
    if restored:
        protected.update(a.get("loan") for a in restored.get("assets",[])
            if a.get("reusedFrom") or (a.get("state")==0 and a.get("inventoryState")==1))
    protected.discard(None);protected.discard("")
    refunds=[r for r in provider_rows if r.get("eventName")=="provider_released" and r.get("caseId") in protected]
    return dict(passed=not refunds,protectedLoans=len(protected),invalidRefunds=refunds)

def verify(rows, required_completed=1, minimum_bulk=1, restored=None):
    errors, loads, delivered, ready, loading, tour_vans = [], {}, set(), {}, {}, {}
    loaded_loans = set()
    pending_cargo, closed_tours = {}, {}
    inherited_tours = set()
    inherited_cargo_count = 0
    capture_format = False
    dispatched_tours = set()
    detached_tours = set()
    recovery_pending, stranded = {}, {}
    missing_ready, reconciled_missing = {}, set()
    path_ready, path_returns = {}, set()
    if restored is not None and rows and restored.get("session")==rows[0].get("session"):
        for a in restored.get("assets",[]):
            if (a.get("nativeRecovery") and a.get("state") in (2,6) and a.get("inventoryState")==4 and
                a.get("recoveryKnown") and a.get("recoveryMarker") and not a.get("exists") and a.get("custodian","0:0")!="0:0"):
                stranded[a["asset"]]=dict(asset=a["asset"],loan=a["loan"],recoveryMarker=a["custodian"],
                    recoveryX=a["recoveryX"],recoveryY=a["recoveryY"],recoveryZ=a["recoveryZ"])
    last_fleet = None
    session = None
    per_tour = {}
    local_dispatches, delivery_stations, commit_exceptions = {}, {}, set()
    for index, row in enumerate(rows):
        name = row.get("eventName", "")
        asset, tour = row.get("asset", ""), row.get("tour", "")
        def fail(message):
            errors.append(f"row {index + 1} {name}: {message}")
        if not _identified(row.get("session")):
            fail("missing distribution session identity")
        if session is None: session = row.get("session")
        if row.get("session") != session:
            fail("mixed sessions; select one session before replay")
        if "captureSchema" in row:
            capture_format = True
            if type(row["captureSchema"]) is not int or row["captureSchema"] != 1:
                fail("unsupported distribution capture schema")
        if name == "capture_started":
            capture_format = True
            if index != 0:
                fail("capture start must precede the session's observations")
                continue
            try:
                tours, cargo, pending_loads, stranded_bikes = _capture_baseline(row)
            except ValueError as error:
                fail(str(error))
                continue
            inherited_tours = set(tours)
            for key, tour_state in tours.items():
                if tour_state.get("cargoDetached"):
                    detached_tours.add(key)
                if tour_state.get("recoveryTarget"):
                    recovery_pending[key] = dict(van=tour_state["van"], target=tour_state["recoveryTarget"])
                elif tour_state["van"] != "0:0":
                    tour_vans[key] = tour_state["van"]
            for item in cargo.values():
                loaded_loans.add(item["loan"])
                pending_cargo.setdefault(item["tour"], set()).add(item["asset"])
            loads.update(cargo)
            inherited_cargo_count = len(cargo)
            loading.update(pending_loads)
            stranded.update(stranded_bikes)
            continue
        if name == "journal_interrupted":
            fail("this session has a gap in its recorded distribution evidence")
            continue
        fields = ("stored", "offered", "rented", "idle", "held", "cargo", "cleanup")
        counts = [row.get(k, -1) for k in fields]
        if any(not isinstance(v, int) or v < 0 for v in counts):
            fail("missing or negative inventory counter")
        elif sum(counts) != row.get("fleet"):
            fail("inventory states do not partition the finite fleet")
        fleet = row.get("fleet")
        if last_fleet is not None and fleet != last_fleet and name not in ("fleet_created", "fleet_funded", "fleet_retired"):
            fail("network allocation changed without explicit fleet creation/funding/retirement")
        last_fleet = fleet
        if name in ("tour_dispatched", "loading_started", "bike_loaded", "delivery_ready", "bike_delivered",
                    "recovery_dispatched", "cargo_recovered", "tour_topped_up", "tour_completed"):
            if _identified(tour) and tour in closed_tours:
                fail("cargo or completion event recorded after tour completion")
                continue
        if name == "tour_dispatched":
            if not _identified(tour) or tour in dispatched_tours or tour in inherited_tours or tour in tour_vans:
                fail("invalid, repeated or late tour dispatch")
                continue
            dispatched_tours.add(tour)

        if row.get("localRound"):
            if name == "tour_dispatched":
                local_dispatches[tour] = row
                count, target = row.get("plannedBikes", 0), row.get("batchTarget", 0)
                minimum = min(target, max(2, (target + 1) // 2))
                if target < 1 or count < minimum:
                    fail("new local tour is below the useful partial-load minimum")
                if count < target and row.get("eligibleWaitMinutes", -1) < row.get("partialWaitMinutes", 5):
                    fail("partial load departed before its eligible game-time wait")
            if name in ("tour_dispatched", "tour_topped_up"):
                if not 0 <= row.get("plannedMetres", -1) <= row.get("tripBudgetMetres", -2):
                    fail("planned collection exceeds the complete trip budget")
            if name == "delivery_ready" and not 0 < row.get("tourCargo", 0) <= row.get("receivingSlots", -1):
                fail("delivery started without space for the whole cargo")
            if name == "delivery_commit_failed":
                commit_exceptions.add(tour)
            if name == "bike_delivered":
                delivery_stations.setdefault(tour, set()).add(row.get("destination"))
                if len(delivery_stations[tour]) > 1 and tour not in commit_exceptions:
                    fail("local cargo was split across receiving stations without a transfer exception")

        if name == "path_return_ready":
            loan=row.get("loan", "")
            if not loan or loan in path_returns or row.get("bikeExists") or row.get("stationStock") or row.get("nativeRecovery") or row.get("assetState")!=6 or row.get("held",0)<1 or row.get("van")!="0:0" or not row.get("source") or row.get("source")!=row.get("destination"):
                fail("automatic return requires native absence, held custody and its original home")
            path_ready[loan]=row.copy()
        elif name == "path_return_completed":
            loan=row.get("loan", "");before=path_ready.pop(loan,None)
            if loan in path_returns or before is None:
                fail("automatic return lacks unique pre-commit evidence")
            else:
                if row.get("bikeExists") or any(row.get(k)!=before.get(k) for k in ("asset","source","destination","fleet","cargo","sourceFleet","destinationFleet")):
                    fail("automatic return changed asset, home, fleet or cargo")
                for key,delta in (("stored",1),("held",-1),("inbound",-1),("sourceStored",1),("destinationStored",1)):
                    if row.get(key)!=before.get(key,-100)+delta:
                        fail("automatic return must restore one reserved home credit after deletion")
            path_returns.add(loan)

        if name == "bike_missing_ready":
            loan=row.get("loan","")
            if not loan or not asset or row.get("bikeExists") or row.get("stationStock") or row.get("assetState") not in (0,1,2,5,6):
                fail("automatic missing credit lacks confirmed noncargo/nonloading native deletion")
            missing_ready[loan]=row.copy()
        elif name == "bike_missing_reconciled":
            loan=row.get("loan","");before=missing_ready.pop(loan,None)
            if loan in reconciled_missing or before is None:
                fail("missing credit reconciliation lacks unique pre-commit evidence")
            else:
                same=row.get("source")==row.get("destination")
                if row.get("bikeExists") or row.get("asset")!=before.get("asset") or row.get("source")!=before.get("source") or row.get("destination")!=before.get("destination"):
                    fail("missing credit identity or native absence changed")
                if row.get("fleet")!=before.get("fleet") or row.get("stored")!=before.get("stored",-2)+1 or row.get("cargo")!=before.get("cargo"):
                    fail("missing credit must become one stored credit without changing fleet or cargo")
                if row.get("sourceFleet")!=before.get("sourceFleet",-2)-(0 if same else 1) or row.get("destinationFleet")!=before.get("destinationFleet",-2)+(0 if same else 1):
                    fail("missing credit transfer changed station allocation incorrectly")
                if row.get("sourceStored")!=before.get("sourceStored",-2)+(1 if same else 0) or row.get("destinationStored")!=before.get("destinationStored",-2)+1:
                    fail("missing credit transfer did not restore exactly one receiving credit")
            reconciled_missing.add(loan)

        if name in ("loading_started", "bike_loaded", "delivery_ready", "bike_delivered"):
            van = row.get("van", "0:0")
            if not all(_identified(value) for value in (tour, asset, van, row.get("loan"), row.get("source"))):
                fail("missing tour, asset, van, loan or supplying fleet identity")
                continue
            if type(row.get("stationStock")) is not bool:
                fail("missing boolean donor stock classification")
            if tour in tour_vans and tour_vans[tour] != van:
                fail("van changed without a verified cargo recovery")
            else:
                tour_vans[tour] = van
            # A deferred removal confirms the same collector's earlier physical loading intent.
            # It need not re-prove arrival after that van has failed; all other operations do.
            arrival_required=name!="bike_loaded" or row.get("stationStock") or row.get("nativeRecovery")
            if arrival_required and not _native_arrived(row):
                fail("native arrival at the recorded road endpoint was not observed")
        if name in ("delivery_ready", "bike_delivered"):
            if not _identified(row.get("destination")):
                fail("missing receiving fleet identity")
            if not _identified(row.get("target")) or type(row.get("frame")) is not int or row["frame"] < 0:
                fail("missing delivery target or simulation frame")
            if tour in recovery_pending or tour in detached_tours:
                fail("replacement has not physically recovered stranded cargo")
            load = loads.get(asset)
            if load is None or load.get("tour") != tour:
                fail("delivery claims cargo not loaded by this tour")
            else:
                if any(row.get(field) != load.get(field) for field in ("loan", "source", "stationStock")):
                    fail("delivery does not match the loan, source, or donor flag in the loading record")
                if load.get("stationStock") and load.get("source") == row.get("destination"):
                    fail("donor stock was delivered back to its supplying station without redistribution")
        if name == "bike_stranded":
            if row.get("bikeExists") or not row.get("nativeRecovery") or row.get("assetState") not in (2,6) or row.get("recoveryMarker","0:0") == "0:0":
                fail("native loss lacks held custody and its recovery marker")
            stranded[asset] = row.copy()
        if name == "loading_started":
            if "loadingAccessChecked" in row:
                walk=row.get("loadingWalk",-1)
                if (not row.get("loadingAccessChecked") or not row.get("loadingAccessValid") or row.get("loadingHighway") or
                    not isinstance(walk,(int,float)) or not 0<=walk<=200 or
                    row.get("loadingRoad", "0:0") in ("", "0:0") or row.get("loadingLane", "0:0") in ("", "0:0")):
                    fail("loose-bike loading lacks connected local-road walking access")
            if not row.get("bikeExists"): fail("loading began without the recorded parked bicycle")
            if asset in loading or asset in loads:
                fail("asset already has a pending or completed loading")
            loading[asset] = row.copy()
        elif name == "bike_loaded":
            if asset in loads: fail("asset loaded more than once")
            if row["loan"] in loaded_loans: fail("loan loaded more than once")
            loaded_loans.add(row["loan"])
            if row.get("bikeExists"): fail("native bicycle still exists when its credit becomes cargo")
            if row.get("nativeRecovery"):
                before = stranded.get(asset)
                matching_target = before is not None and row.get("target") == before.get("recoveryMarker")
                matching_pickup = before is not None and row.get("pickupTarget") == before.get("recoveryMarker")
                nearby = False
                if before is not None:
                    try:
                        d=math.sqrt(sum((row["van"+axis]-before["recovery"+axis])**2 for axis in ("X","Y","Z")))
                        nearby=0<=d<=30 and abs(d-row.get("pickupDistance",-1))<=0.05
                    except (KeyError,TypeError,ValueError):pass
                if before is None or not (matching_target or matching_pickup) or not nearby or row.get("loan") != before.get("loan"):
                    fail("native-loss loading lacks arrival at its earlier recorded asset marker")
            elif not row.get("stationStock"):
                intent = loading.pop(asset, None)
                if intent is None or any(intent.get(field) != row.get(field)
                                         for field in ("tour", "loan", "source", "van", "stationStock")):
                    fail("loose-bike loading lacks its own collector's earlier deletion intent")
            loads[asset] = row.copy()
            pending_cargo.setdefault(tour, set()).add(asset)
            per_tour[tour] = per_tour.get(tour, 0) + 1
        elif name == "delivery_ready":
            ready[asset] = row.copy()
        elif name == "bike_delivered":
            if asset in delivered: fail("asset delivered more than once")
            before = ready.get(asset)
            if before is None: fail("delivery lacks immediately preceding pre-commit counters")
            else:
                if any(row.get(field) != before.get(field) for field in ("van", "target", "destination", "frame")):
                    fail("delivery must use the collector, receiver, and frame verified before commit")
                same = row.get("source") == row.get("destination")
                if row.get("sourceFleet") != before.get("sourceFleet") - (0 if same else 1):
                    fail("source allocation delta is incorrect")
                if row.get("destinationFleet") != before.get("destinationFleet") + (0 if same else 1):
                    fail("destination allocation delta is incorrect")
                if row.get("sourceStored") != before.get("sourceStored") + (1 if same else 0):
                    fail("source stock was wrongly refunded")
                if row.get("destinationStored") != before.get("destinationStored") + 1:
                    fail("destination did not receive exactly one stock credit")
                if row.get("cargo") != before.get("cargo") - 1 or row.get("stored") != before.get("stored") + 1:
                    fail("cargo-to-stored transition is incorrect")
                if row.get("fleet") != before.get("fleet"):
                    fail("delivery changed the network allocation")
            delivered.add(asset)
            if tour in pending_cargo:
                pending_cargo[tour].discard(asset)
        elif name in ("cargo_recovery_required", "recovery_route_failed",
                      "cargo_parked_at_depot", "cargo_held_without_depot"):
            if not _identified(tour):
                fail("missing detached cargo tour identity")
                continue
            detached_tours.add(tour)
            recovery_pending.pop(tour, None)
        elif name == "recovery_dispatched":
            # Arrival at the saved cargo recovery point must precede cargo reassociation.
            detached_tours.add(tour)
            recovery_pending[tour] = row.copy()
        elif name == "cargo_recovered":
            van = row.get("van", "0:0")
            dispatched = recovery_pending.get(tour)
            if (not _identified(van) or not _identified(row.get("target"))
                    or dispatched is None or dispatched.get("van") not in ("0:0", van)):
                fail("cargo recovery lacks the dispatched replacement identity")
                continue
            elif row.get("target") != dispatched.get("target") or van == tour_vans.get(tour):
                fail("cargo recovery did not reach its recorded rendezvous with a replacement van")
                continue
            if not _native_arrived(row):
                fail("cargo rendezvous lacks physical arrival")
                continue
            tour_vans[tour] = van
            recovery_pending.pop(tour, None)
            detached_tours.discard(tour)
        elif name == "tour_completed":
            if not _identified(tour):
                fail("missing completed tour identity")
            else:
                has_cargo = bool(pending_cargo.get(tour)) or row.get("tourCargo", 0) != 0
                if has_cargo:
                    fail("completed tour retains undelivered cargo")
                has_pending_removal = any(intent.get("tour") == tour for intent in loading.values())
                if has_pending_removal:
                    fail("completed tour has a pending bicycle removal")
                van = row.get("van")
                depot_arrival = (all(_identified(value) for value in (van, row.get("target"), row.get("endpoint")))
                                 and van == tour_vans.get(tour, van) and _native_arrived(row)
                                 and tour not in recovery_pending and tour not in detached_tours)
                if not depot_arrival:
                    fail("tour completion lacks the collector's verified depot arrival")
                closed_tours[tour] = depot_arrival and not (has_cargo or has_pending_removal)
    completed = {tour for tour, unloaded in closed_tours.items() if unloaded and tour not in inherited_tours
                 and (not capture_format or tour in dispatched_tours)}
    completed_deliveries = [ready[a] for a in delivered if a in ready and loads.get(a, {}).get("tour") in completed]
    completed_delivery_tours = {row["tour"] for row in completed_deliveries}
    if required_completed and max((r.get("distance",0) for r in completed_deliveries),default=0)<10:
        errors.append("completed sample lacks a nontrivial observed native journey")
    if len(completed_delivery_tours) < required_completed:
        errors.append(f"requires {required_completed} completed tours with delivery; observed {len(completed_delivery_tours)}")
    completed_bulk=max((sum(a in delivered and load.get("tour")==t for a,load in loads.items()) for t in completed),default=0)
    if required_completed and completed_bulk < minimum_bulk:
        errors.append(f"requires a completed delivery of at least {minimum_bulk} bikes")
    return dict(passed=not errors, errors=errors, session=session, events=len(rows),
                reconciledMissing=len(reconciled_missing),automaticPathReturns=len(path_returns),
                loaded=len(loads)-inherited_cargo_count, inheritedTours=len(inherited_tours), inheritedCargo=inherited_cargo_count,
                delivered=len(delivered), pendingCargo=len(set(loads)-delivered),
                completedTours=len(completed_delivery_tours), maxCompletedDelivery=completed_bulk, maxManifest=max(per_tour.values(),default=0),
                localDispatches=len(local_dispatches),
                fullLocalLoads=sum(r.get("plannedBikes",0)>=r.get("batchTarget",1) for r in local_dispatches.values()),
                incompleteLocalTours=len(set(local_dispatches)-completed),
                splitLocalDeliveries=sum(len(stations)>1 for stations in delivery_stations.values()))

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("journal",type=Path)
    parser.add_argument("--session",required=True)
    parser.add_argument("--completed",type=int,default=1)
    parser.add_argument("--bulk",type=int,default=1)
    parser.add_argument("--restored",type=Path,help="First restored native snapshot from this same session")
    args=parser.parse_args()
    if __name__ == "__main__" and not __package__:
        from journal_segments import read_capture
    else:
        from CityBikes.journal_segments import read_capture
    try:
        selected, rows = read_capture(args.journal, "session", args.session)
        if selected is None:
            raise ValueError("Requested distribution session was not retained.")
        restored = json.loads(args.restored.read_text(encoding="utf-8-sig")) if args.restored else None
        result = verify(rows, args.completed, args.bulk, restored)
    except (OSError, ValueError, TypeError, KeyError) as error:
        result = dict(passed=False, errors=[str(error)])
    print(json.dumps(result,indent=2))
    return 0 if result["passed"] else 1

if __name__=="__main__":
    raise SystemExit(main())
