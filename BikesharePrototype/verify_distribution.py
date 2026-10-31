"""Independently validate one service session's observable inventory and native delivery evidence."""
import argparse
import json
import math
from pathlib import Path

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
    errors, loads, delivered, ready, loading, tour_vans, completed = [], {}, set(), {}, {}, {}, set()
    recovery_pending, stranded = {}, {}
    missing_ready, reconciled_missing = {}, set()
    if restored is not None and rows and restored.get("session")==rows[0].get("session"):
        for a in restored.get("assets",[]):
            if (a.get("nativeRecovery") and a.get("state") in (2,6) and a.get("inventoryState")==4 and
                a.get("recoveryKnown") and a.get("recoveryMarker") and not a.get("exists") and a.get("custodian","0:0")!="0:0"):
                stranded[a["asset"]]=dict(asset=a["asset"],loan=a["loan"],recoveryMarker=a["custodian"],
                    recoveryX=a["recoveryX"],recoveryY=a["recoveryY"],recoveryZ=a["recoveryZ"])
    last_fleet = None
    session = None
    per_tour = {}
    for index, row in enumerate(rows):
        name = row.get("eventName", "")
        asset, tour = row.get("asset", ""), row.get("tour", "")
        def fail(message):
            errors.append(f"row {index + 1} {name}: {message}")
        if session is None: session = row.get("session")
        if row.get("session") != session:
            fail("mixed sessions; select one session before replay")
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
            if not tour or not asset or van == "0:0":
                fail("missing tour, asset or actual van identity")
            elif tour in tour_vans and tour_vans[tour] != van:
                fail("van changed without a verified cargo recovery")
            else:
                tour_vans[tour] = van
            # A deferred removal confirms the same collector's earlier physical loading intent.
            # It need not re-prove arrival after that van has failed; all other operations do.
            arrival_required=name!="bike_loaded" or row.get("stationStock") or row.get("nativeRecovery")
            if arrival_required and (not row.get("pathEnd") or not 0 <= row.get("endpointDistance", -1) <= 30):
                fail("native arrival at the recorded road endpoint was not observed")
        if name in ("delivery_ready", "bike_delivered") and tour in recovery_pending:
            fail("replacement has not physically recovered stranded cargo")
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
            loading[asset] = row.copy()
        elif name == "bike_loaded":
            if asset in loads or asset in delivered: fail("asset loaded more than once")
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
                intent = loading.get(asset)
                if intent is None or intent.get("tour") != tour or intent.get("loan") != row.get("loan") or intent.get("van") != row.get("van"):
                    fail("loose-bike loading lacks its own collector's earlier deletion intent")
            loads[asset] = row.copy()
            per_tour[tour] = per_tour.get(tour, 0) + 1
        elif name == "delivery_ready":
            if asset not in loads or loads[asset].get("tour") != tour:
                fail("arrival claims cargo not loaded by this tour")
            ready[asset] = row.copy()
        elif name == "bike_delivered":
            if asset in delivered: fail("asset delivered more than once")
            before = ready.get(asset)
            if before is None: fail("delivery lacks immediately preceding pre-commit counters")
            else:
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
            if asset not in loads: fail("delivery has no loading evidence")
            delivered.add(asset)
        elif name == "recovery_dispatched":
            # Arrival at the saved cargo recovery point must precede cargo reassociation.
            recovery_pending[tour] = row.copy()
        elif name == "cargo_recovered":
            van = row.get("van", "0:0")
            dispatched = recovery_pending.get(tour)
            if dispatched is None or van == "0:0" or (dispatched.get("van") not in ("0:0", van)):
                fail("cargo recovery lacks the dispatched replacement identity")
            elif row.get("target") != dispatched.get("target") or van == tour_vans.get(tour):
                fail("cargo recovery did not reach its recorded rendezvous with a replacement van")
            if not row.get("pathEnd") or not 0 <= row.get("endpointDistance", -1) <= 30:
                fail("cargo rendezvous lacks physical arrival")
            tour_vans[tour] = van
            recovery_pending.pop(tour, None)
        elif name == "tour_completed":
            completed.add(tour)
    completed_deliveries=[ready[a] for a in delivered if a in ready and loads.get(a,{}).get("tour") in completed]
    for a,load in loads.items():
        if load.get("tour") in completed and a not in delivered:
            errors.append("completed tour retains undelivered loaded asset: "+a)
    if required_completed and max((r.get("distance",0) for r in completed_deliveries),default=0)<10:
        errors.append("completed sample lacks a nontrivial observed native journey")
    if len(completed) < required_completed:
        errors.append(f"requires {required_completed} completed tours; observed {len(completed)}")
    completed_bulk=max((sum(a in delivered and load.get("tour")==t for a,load in loads.items()) for t in completed),default=0)
    if required_completed and completed_bulk < minimum_bulk:
        errors.append(f"requires a completed delivery of at least {minimum_bulk} bikes")
    return dict(passed=not errors, errors=errors, session=session, events=len(rows),
                reconciledMissing=len(reconciled_missing),loaded=len(loads), delivered=len(delivered), pendingCargo=len(set(loads)-delivered),
                completedTours=len(completed), maxCompletedDelivery=completed_bulk, maxManifest=max(per_tour.values(),default=0))

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("journal",type=Path)
    parser.add_argument("--session",required=True)
    parser.add_argument("--completed",type=int,default=1)
    parser.add_argument("--bulk",type=int,default=1)
    parser.add_argument("--restored",type=Path,help="First restored native snapshot from this same session")
    args=parser.parse_args()
    with args.journal.open(encoding="utf-8-sig") as stream:
        rows=[row for line in stream if line.strip() for row in [json.loads(line)] if row.get("session")==args.session]
    restored=json.loads(args.restored.read_text(encoding="utf-8-sig")) if args.restored else None
    result=verify(rows,args.completed,args.bulk,restored)
    print(json.dumps(result,indent=2))
    return 0 if result["passed"] else 1

if __name__=="__main__":
    raise SystemExit(main())
