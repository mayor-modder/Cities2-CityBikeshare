"""Verify recorded game observations; synthetic test fixtures are not gameplay proof."""

import argparse
from collections import defaultdict
import json
import math
from pathlib import Path


REQUIRED = ("train_observed", "train_exited", "lease_assigned", "pickup_observed",
            "bike_moving", "stop_observed", "stop_held", "retrieval_observed",
            "retrieved_bike_moving")


def _entity(value):
    if not isinstance(value, str):
        return False
    parts = value.split(":")
    return len(parts) == 2 and all(p.isdigit() and int(p) > 0 for p in parts)


def _number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)


def _verify_case(rows):
    def result(status, reason):
        return dict(status=status, reason=reason, run=rows[0]["run"], caseId=rows[0]["caseId"])

    if any(row.get("eventName") == "case_failed" for row in rows):
        return result("failed", "The runtime recorded a failed case.")
    observed = [row for row in rows if row.get("eventName") in REQUIRED]
    if not observed:
        return result("incomplete", "No journey observations.")
    citizen = observed[0].get("citizen")
    if not _entity(citizen) or any(row.get("citizen") != citizen for row in observed):
        return result("failed", "Citizen identity changed or was missing.")
    frames = [row.get("frame") for row in observed]
    if any(not isinstance(f, int) or isinstance(f, bool) or f < 0 for f in frames):
        return result("failed", "Invalid simulation frame.")
    if any(a > b for a, b in zip(frames, frames[1:])):
        return result("failed", "Observations are out of frame order.")
    if len({row["eventName"] for row in observed}) != len(observed):
        return result("failed", "Duplicate proof events.")
    present = {row["eventName"]: row for row in observed}
    if any(name not in present for name in REQUIRED):
        missing = [name for name in REQUIRED if name not in present]
        return result("incomplete", "Missing observations: " + ", ".join(missing))
    if tuple(row["eventName"] for row in observed) != REQUIRED:
        return result("failed", "Journey stages were not observed in the required order.")
    bike = present["lease_assigned"].get("bike")
    if not _entity(bike) or any(row.get("bike") != bike for row in observed[2:]):
        return result("failed", "Bicycle identity changed or was missing.")
    train = present["train_observed"].get("train")
    if not _entity(train) or present["train_exited"].get("train") != train:
        return result("failed", "The train boarding and exit are not linked.")
    if frames[0] >= frames[1] or present["pickup_observed"]["frame"] >= present["bike_moving"]["frame"]:
        return result("failed", "Train exit and riding require later observations.")
    for earlier, later in (("stop_observed", "stop_held"), ("stop_held", "retrieval_observed"),
                           ("retrieval_observed", "retrieved_bike_moving")):
        if present[earlier]["frame"] >= present[later]["frame"]:
            return result("failed", "The parked stop and resumed ride were not distinct observations.")
    lease, pickup = present["lease_assigned"], present["pickup_observed"]
    if lease.get("awayFromHome") is not True or pickup.get("awayFromHome") is not True:
        return result("failed", "Acquisition away from home was not observed.")
    if not _entity(lease.get("pickup")) or not _entity(lease.get("home")) or lease["pickup"] == lease["home"]:
        return result("failed", "Pickup and household home must be identified and different.")
    if not _number(pickup.get("distance")) or not _number(pickup.get("pickupLimit")):
        return result("failed", "Pickup distance is missing.")
    if not 0 <= pickup["distance"] <= pickup["pickupLimit"] <= 15:
        return result("failed", "The rider was not observed at the pickup point.")
    for name in ("pickup_observed", "bike_moving", "retrieval_observed", "retrieved_bike_moving"):
        if present[name].get("driver") is not True or present[name].get("stillAssigned") is not True:
            return result("failed", "The citizen was not the assigned bicycle driver.")
    for name in ("bike_moving", "retrieved_bike_moving"):
        if not _number(present[name].get("distance")) or present[name]["distance"] < 10:
            return result("failed", "Bicycle movement of at least 10 meters was not observed.")
    for name in ("stop_observed", "stop_held"):
        row = present[name]
        if row.get("purpose") not in ("Shopping", "GoingToSchool", "Studying"):
            return result("failed", "The stop was not a school or shopping destination.")
        if not _entity(row.get("stop")) or row.get("location") != row["stop"]:
            return result("failed", "The citizen was not inside the intended stop building.")
        if row.get("parked") is not True or row.get("stillAssigned") is not True:
            return result("failed", "The stopped bicycle was not parked and reserved for its rider.")
        if not _number(row.get("stopDistance")) or not _number(row.get("stopLimit")) or not 0 <= row["stopDistance"] <= row["stopLimit"] <= 100:
            return result("failed", "The bicycle was not parked within 100 meters of the school/shop.")
        if not _entity(row.get("parkingLane")):
            return result("failed", "The school/shop parking lane is missing.")
    if present["stop_observed"]["stop"] != present["stop_held"]["stop"]:
        return result("failed", "The stop building changed.")
    lane = present["stop_observed"]["parkingLane"]
    if present["stop_held"]["parkingLane"] != lane or present["retrieval_observed"].get("retrievalSourceLane") != lane:
        return result("failed", "The bicycle was not retained and retrieved from the same stop parking.")
    if not _number(present["retrieval_observed"].get("distance")) or not 0 <= present["retrieval_observed"]["distance"] <= 15:
        return result("failed", "The bicycle was not retrieved near its observed stop parking point.")
    proof = result("passed", "Observed train exit, pickup away from home, school/shop stop, and same-bike retrieval and riding.")
    proof.update(citizen=citizen, bike=bike, firstFrame=frames[0], lastFrame=frames[-1])
    return proof


def verify_events(events):
    groups = defaultdict(list)
    for row in events:
        if not isinstance(row, dict) or row.get("schema") != 1:
            return dict(status="failed", reason="Invalid evidence record or unsupported schema.")
        if row.get("eventName") in (*REQUIRED, "case_failed"):
            if not row.get("run") or not row.get("caseId"):
                return dict(status="failed", reason="Proof observations require run and case identities.")
            groups[(row["run"], row["caseId"])].append(row)
    cases = [_verify_case(rows) for rows in groups.values()]
    for status in ("passed", "failed", "incomplete"):
        match = next((case for case in cases if case["status"] == status), None)
        if match:
            return dict(match, cases=cases)
    return dict(status="incomplete", reason="No journey observations.", cases=[])


PICKUP_REQUIRED = REQUIRED[:5]
NATIVE_MODES = ("offerOnly", "nativeReplan")


def _verify_native_pickup(rows):
    def result(status, reason):
        return dict(status=status, reason=reason, run=rows[0]["run"], caseId=rows[0]["caseId"])

    if any(r.get("eventName") in ("case_failed", "native_path_requested", "controlled_shop_visit_requested") for r in rows):
        return result("failed", "Failed case or controlled itinerary/path request cannot prove native choice.")
    mode = rows[0].get("routingMode")
    if mode not in NATIVE_MODES or any(r.get("routingMode") != mode for r in rows):
        return result("failed", "Native routing mode is missing or changed.")
    if any(r.get("itineraryControlled") is not False or type(r.get("explicitPathRequests")) is not int or r["explicitPathRequests"] != 0 for r in rows):
        return result("failed", "The itinerary or path query was controlled, or provenance is missing.")
    replan_rows = [r for r in rows if r.get("eventName") == "native_replan_requested"]
    if mode == "offerOnly" and replan_rows:
        return result("failed", "Offer-only mode must not invalidate the route.")
    for r in rows:
        count = r.get("nativeReplans")
        if type(count) is not int or count < 0 or count > (1 if mode == "nativeReplan" else 0):
            return result("failed", "Invalid or missing route-invalidation count.")
    proof = [r for r in rows if r.get("eventName") in PICKUP_REQUIRED]
    if len({r["eventName"] for r in proof}) != len(proof):
        return result("failed", "Duplicate pickup observations.")
    if any(name not in {r["eventName"] for r in proof} for name in PICKUP_REQUIRED):
        return result("incomplete", "Train exit, physical pickup and subsequent riding are all required.")
    if mode == "nativeReplan" and len(replan_rows) != 1:
        return result("failed", "Native replan mode requires exactly one route-invalidation observation.")
    if tuple(r["eventName"] for r in proof) != PICKUP_REQUIRED:
        return result("failed", "Pickup observations were out of order.")
    frames = [r.get("frame") for r in proof]
    if any(type(f) is not int or f < 0 for f in frames) or any(a > b for a, b in zip(frames, frames[1:])):
        return result("failed", "Invalid or reversed simulation frames.")
    if not frames[0] < frames[1] or not frames[2] < frames[3] < frames[4]:
        return result("failed", "Train exit, allocation, boarding and riding need distinct observations.")
    citizen, train = proof[0].get("citizen"), proof[0].get("train")
    bike, target, purpose = proof[2].get("bike"), proof[2].get("target"), proof[2].get("currentPurpose")
    if not _entity(citizen) or any(r.get("citizen") != citizen for r in proof):
        return result("failed", "Citizen identity changed or is invalid.")
    if not _entity(train) or proof[1].get("train") != train:
        return result("failed", "Train identity is missing or changed.")
    if not _entity(bike) or any(r.get("bike") != bike for r in proof[2:]):
        return result("failed", "Bicycle identity changed or is invalid.")
    if not _entity(target) or purpose not in ("GoingHome", "GoingToWork", "GoingToSchool", "Shopping", "Leisure"):
        return result("failed", "The unchanged native trip destination/purpose is missing.")
    if any(r.get("target") != target or r.get("currentPurpose") != purpose for r in proof):
        return result("failed", "The destination or travel purpose changed.")
    lease, pickup, movement = proof[2:]
    if not _entity(lease.get("home")) or not _entity(lease.get("pickup")) or lease["home"] == lease["pickup"]:
        return result("failed", "Distinct home and pickup provider are required.")
    if lease.get("awayFromHome") is not True or pickup.get("awayFromHome") is not True:
        return result("failed", "Pickup away from home was not observed.")
    if any(r.get("driver") is not True or r.get("stillAssigned") is not True for r in (pickup, movement)):
        return result("failed", "The citizen was not the assigned bicycle driver.")
    if not _number(pickup.get("distance")) or not 0 <= pickup["distance"] <= 15:
        return result("failed", "The citizen did not board at the provider.")
    if not _number(movement.get("distance")) or movement["distance"] < 10:
        return result("failed", "No observed bicycle ride of at least 10 meters.")
    if mode == "nativeReplan":
        if not frames[2] <= replan_rows[0].get("frame", -1) < frames[3] or any(r.get("nativeReplans") != 1 for r in (pickup, movement)):
            return result("failed", "The native replan was not linked to this pickup.")
    return dict(result("passed", "Native route choice produced pickup and riding on an unchanged trip without a custom path query."),
                citizen=citizen, bike=bike, routingMode=mode, firstFrame=frames[0], lastFrame=frames[-1])


def verify_autonomous_pickup(events):
    groups = defaultdict(list)
    for row in events:
        if not isinstance(row, dict) or row.get("schema") != 1:
            return dict(status="failed", reason="Invalid evidence record or unsupported schema.")
        if row.get("run") and row.get("caseId"):
            groups[(row["run"], row["caseId"])].append(row)
    cases = [_verify_native_pickup(rows) for rows in groups.values()
             if any(r.get("routingMode") in NATIVE_MODES for r in rows)]
    for status in ("passed", "failed", "incomplete"):
        match = next((case for case in cases if case["status"] == status), None)
        if match:
            return dict(match, cases=cases)
    return dict(status="incomplete", reason="No native-choice pickup cases.", cases=[])


def main():
    if __name__ == "__main__" and not __package__:
        from journal_segments import read_capture
    else:
        from CityBikes.journal_segments import read_capture
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trace", type=Path, help="observations.jsonl written by the development build")
    parser.add_argument("--autonomous-pickup", action="store_true", help="Verify native choice without explicit bike path requests")
    parser.add_argument("--run", help="City run ID. Defaults to the latest retained run.")
    args = parser.parse_args()
    try:
        run, selected = read_capture(args.trace, "run", args.run)
        if any(row.get("eventName") == "journal_interrupted" for row in selected):
            raise ValueError("This run has a gap in its recorded journey evidence.")
        verify = verify_autonomous_pickup if args.autonomous_pickup else verify_events
        verdict = dict(verify(selected), run=run)
    except (OSError, ValueError, TypeError, KeyError) as error:
        verdict = dict(status="failed", reason=str(error))
    print(json.dumps(verdict, indent=2))
    return {"passed": 0, "incomplete": 1, "failed": 2}[verdict["status"]]


if __name__ == "__main__":
    raise SystemExit(main())
