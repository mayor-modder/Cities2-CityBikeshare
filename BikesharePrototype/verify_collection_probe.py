"""Replay one isolated collection attempt using recorded native arrivals and ledger deltas.

Exact stored-count comparisons are made only across the synchronous delivery-ready and
delivered pair. Other rentals may change stored counts during the drive or loading wait.
This log records admission assertions; empty-van and custody journals remain separate
prerequisite evidence.
"""
import argparse
import json
import math
from pathlib import Path
import re

_ENTITY = re.compile(r"[1-9][0-9]*:[1-9][0-9]*\Z")
_PHASES = (
    ("collection_admitted", "Admitted"),
    ("collection_loading_requested", "Admitted"),
    ("collection_loaded", "Cargo"),
    ("collection_delivery_ready", "Cargo"),
    ("collection_delivered", "Delivered"),
)
_COUNTERS = ("sourceFleet", "sourceStored", "sourceHeld", "sourceCargo",
             "destinationFleet", "destinationStored")


def _entity(value):
    return isinstance(value, str) and _ENTITY.fullmatch(value) is not None


def _arrival_errors(row):
    errors = []
    if row.get("pathEndReached") is not True:
        errors.append("Native road endpoint arrival is not recorded.")
    distance = row.get("arrivalDistance")
    if (type(distance) not in (int, float) or not math.isfinite(distance)
            or distance < 0 or distance > 30):
        errors.append("Arrival distance must be finite and between zero and 30 meters.")
    return errors


def verify(rows):
    issues = []
    identity = None
    van = None
    previous_frame = None
    phase = 0
    admitted = None
    loading_requested = None
    delivery_ready = None
    row_count = 0

    for number, row in enumerate(rows, 1):
        row_count += 1
        if not isinstance(row, dict):
            issues.append(f"Row {number} is not an object.")
            continue
        prefix = f"Row {number}: "
        if type(row.get("schema")) is not int or row["schema"] != 1:
            issues.append(prefix + "Unsupported or missing collection schema.")
        current_identity = tuple(row.get(key) for key in
                                 ("session", "transferId", "bike", "sourceStation", "destinationStation"))
        if (any(not isinstance(value, str) or not value.strip() for value in current_identity[:2])
                or any(not _entity(value) for value in current_identity[2:])):
            issues.append(prefix + "Session, transfer, bicycle and station identities must be valid.")
        elif identity is None:
            identity = current_identity
        elif current_identity != identity:
            issues.append(prefix + "Session, transfer, bike or station identity changed.")
        if row.get("sourceStation") == row.get("destinationStation"):
            issues.append(prefix + "Cross-station proof requires distinct source and destination accounts.")
        frame = row.get("frame")
        if type(frame) is not int or frame < 0 or frame > 0xFFFFFFFF:
            issues.append(prefix + "Frame must be an unsigned integer.")
            continue
        if previous_frame is not None and frame < previous_frame:
            issues.append(prefix + "Simulation frames moved backward.")
        previous_frame = frame
        if any(type(row.get(key)) is not int or row[key] < 0 for key in _COUNTERS):
            issues.append(prefix + "Fleet counters must be nonnegative integers, not booleans.")
            continue
        if row["sourceStored"] + row["sourceHeld"] + row["sourceCargo"] > row["sourceFleet"]:
            issues.append(prefix + "Stored plus held/cargo credits exceed source allocation.")
        if row["destinationStored"] > row["destinationFleet"]:
            issues.append(prefix + "Destination storage exceeds its allocated fleet.")

        event = row.get("eventName")
        if event == "collection_failed":
            issues.append(prefix + "The collection attempt failed.")
            continue
        if phase >= len(_PHASES) or event != _PHASES[phase][0]:
            issues.append(prefix + "Collection phases are missing, duplicated or out of order.")
            continue
        if row.get("state") != _PHASES[phase][1]:
            issues.append(prefix + "Reported state disagrees with the collection event.")

        if phase == 0:
            admitted = row
            if row.get("van") != "0:0":
                issues.append(prefix + "Admission must precede binding the arriving collection van.")
        else:
            if not _entity(row.get("van")):
                issues.append(prefix + "Collection requires one identified native van.")
            elif van is None:
                van = row["van"]
            elif row["van"] != van:
                issues.append(prefix + "The collecting van identity changed.")

        if phase in (0, 1):
            if row.get("bikeExists") is not True or row.get("ownerSweepProven") is not True:
                issues.append(prefix + "Admission/loading requires the physical retained bike and completed owner sweep.")
            if row["sourceHeld"] != 1 or row["sourceCargo"] != 0:
                issues.append(prefix + "The selected credit must remain held until native removal is observed.")
        else:
            if row.get("bikeExists") is not False:
                issues.append(prefix + "Loaded or delivered cargo cannot coexist with its native parked bike.")
            expected_cargo = 0 if phase == 4 else 1
            if row["sourceHeld"] != 0 or row["sourceCargo"] != expected_cargo:
                issues.append(prefix + "The selected credit must transition once from held to cargo to delivered.")

        if phase in (1, 3, 4):
            issues.extend(prefix + message for message in _arrival_errors(row))
        if phase == 1:
            loading_requested = row
        if phase == 2 and loading_requested is not None and frame <= loading_requested["frame"]:
            issues.append(prefix + "Native bike removal must be observed on a later update than loading request.")

        if phase < 4 and admitted is not None:
            if (row["sourceFleet"] != admitted["sourceFleet"]
                    or row["destinationFleet"] != admitted["destinationFleet"]):
                issues.append(prefix + "Fleet allocation changed before confirmed delivery.")
        if phase == 3:
            delivery_ready = row
        if phase == 4:
            if delivery_ready is None or frame != delivery_ready["frame"]:
                issues.append(prefix + "Delivery must follow its readiness snapshot in the same simulation frame.")
            else:
                expected = {
                    "sourceFleet": delivery_ready["sourceFleet"] - 1,
                    "destinationFleet": delivery_ready["destinationFleet"] + 1,
                    "destinationStored": delivery_ready["destinationStored"] + 1,
                    "sourceStored": delivery_ready["sourceStored"],
                    "sourceHeld": delivery_ready["sourceHeld"],
                    "sourceCargo": delivery_ready["sourceCargo"] - 1,
                }
                for key, value in expected.items():
                    if row[key] != value:
                        issues.append(prefix + f"Atomic delivery has an incorrect {key} delta.")
        phase += 1

    status = "failed" if issues else "passed" if phase == len(_PHASES) else "incomplete"
    return {
        "status": status, "issues": issues, "rows": row_count, "completedPhases": phase,
        "session": identity[0] if identity else "",
        "transferId": identity[1] if identity else "",
        "bike": identity[2] if identity else "",
        "sourceStation": identity[3] if identity else "",
        "destinationStation": identity[4] if identity else "",
        "van": van or "",
        "accountingScope": "Exact synchronous delivery delta; allocation and held/cargo bounds during loading.",
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("observations", type=Path)
    parser.add_argument("--session", help="Select one city-session GUID.")
    parser.add_argument("--transfer-id", help="Select one explicitly admitted transfer.")
    args = parser.parse_args(argv)
    rows = []
    try:
        with args.observations.open(encoding="utf-8-sig") as stream:
            for line in stream:
                if not line.strip():
                    continue
                row = json.loads(line)
                if args.session and isinstance(row, dict) and row.get("session") != args.session:
                    continue
                if args.transfer_id and isinstance(row, dict) and row.get("transferId") != args.transfer_id:
                    continue
                rows.append(row)
        result = verify(rows)
    except (OSError, ValueError) as error:
        result = {"status": "failed", "issues": [str(error)]}
    print(json.dumps(result, indent=2))
    return {"passed": 0, "failed": 1, "incomplete": 2}[result["status"]]


if __name__ == "__main__":
    raise SystemExit(main())