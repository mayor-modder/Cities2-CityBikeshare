"""Replay one opt-in custody probe without treating synthetic traces as gameplay evidence.

The log is intentionally sparse. This checker validates recorded transitions, identities,
and the runtime observer's continuity assertion; it cannot independently observe unlogged
simulation frames or prove that the game scheduled its owner system.
"""
import argparse
import json
from pathlib import Path
import re

_ENTITY = re.compile(r"[1-9][0-9]*:[1-9][0-9]*\Z")
_EVENTS = {
    "custody_target_missing", "custody_state", "custody_checkpoint",
    "custody_handoff_requested", "custody_hold_rejected", "custody_handoff_failed",
    "custody_retained", "custody_owner_sweep_survived", "custody_city_unloaded",
    "custody_loading_completed",
}


def _entity(value):
    return isinstance(value, str) and _ENTITY.fullmatch(value) is not None


def _borrower_reference(value):
    return value == "0:0" or _entity(value)


def _handoff_errors(row):
    errors = []
    for field in ("enabled", "retain", "rented", "bikeExists", "parked",
                  "ownerPaired", "nativeHomeTarget", "homewardObserved", "atHome"):
        if row.get(field) is not True:
            errors.append(f"Handoff requires {field}=true.")
    for field in ("returning", "deleted", "parkingCorrection", "placementPending",
                  "actorInVehicle", "held"):
        if row.get(field) is not False:
            errors.append(f"Handoff requires {field}=false.")
    if type(row.get("passengers")) is not int or row["passengers"] != 0:
        errors.append("Handoff requires an observed empty passenger buffer.")
    if not _entity(row.get("parkingLane")):
        errors.append("Handoff has no valid recorded parking lane.")
    if not _entity(row.get("home")) or row.get("currentBuilding") != row["home"]:
        errors.append("Handoff was not recorded at the rider's home.")
    if row.get("keeper") != row.get("citizen") or row.get("borrowerBike") != row.get("bike"):
        errors.append("Handoff's original borrower/bicycle pair is inconsistent.")
    if row.get("blockReason") != "":
        errors.append("Handoff still reports a mutation block.")
    return errors


def _retained_errors(row, custodian):
    errors = []
    for field in ("bikeExists", "parked", "held", "custodyIntact"):
        if row.get(field) is not True:
            errors.append(f"Before sweep proof retained custody requires {field}=true.")
    for field in ("deleted", "parkingCorrection", "ownerPaired", "continuityBroken"):
        if row.get(field) is not False:
            errors.append(f"Before sweep proof retained custody requires {field}=false.")
    if type(row.get("passengers")) is not int or row["passengers"] != 0:
        errors.append("The retained bicycle is no longer observed empty.")
    if not _entity(row.get("parkingLane")):
        errors.append("The retained bicycle lost its recorded parking lane.")
    if not _entity(custodian) or custodian == row.get("citizen"):
        errors.append("Custodian must be a distinct non-null recorded entity.")
    if row.get("custodian") != custodian or row.get("keeper") != custodian:
        errors.append("The retained bicycle's custodian/keeper identity changed.")
    borrower_bike = row.get("borrowerBike")
    if not _borrower_reference(borrower_bike) or borrower_bike == row.get("bike"):
        errors.append("Original borrower still references the retained bicycle or restoration is unrecorded.")
    return errors


def verify(rows):
    issues = []
    session_run = None
    identity = None
    previous_frame = None
    requested_frame = None
    retained_frame = None
    proof_frame = None
    custodian = None
    row_count = 0

    for number, row in enumerate(rows, 1):
        row_count += 1
        if not isinstance(row, dict):
            issues.append(f"Row {number} is not an object.")
            continue
        prefix = f"Row {number}: "
        if type(row.get("schema")) is not int or row["schema"] != 1:
            issues.append(prefix + "Unsupported or missing custody schema.")
        event = row.get("eventName")
        if not isinstance(event, str) or event not in _EVENTS:
            issues.append(prefix + "Unknown custody event.")
        pair = (row.get("session"), row.get("runId"))
        if any(not isinstance(value, str) or not value.strip() for value in pair):
            issues.append(prefix + "Session and runId must both be present.")
        elif session_run is None:
            session_run = pair
        elif pair != session_run:
            issues.append(prefix + "Rows from different city sessions or probe runs cannot be combined.")
        frame = row.get("frame")
        if type(frame) is not int or frame < 0 or frame > 0xFFFFFFFF:
            issues.append(prefix + "Frame must be an unsigned integer, not a boolean or floating-point number.")
            continue
        if previous_frame is not None and frame < previous_frame:
            issues.append(prefix + "Simulation frames moved backward.")
        previous_frame = frame

        if event == "custody_target_missing":
            if identity is not None:
                issues.append(prefix + "Target became missing after a recorded rental was selected.")
            continue

        row_identity = (row.get("leaseId"), row.get("bike"), row.get("citizen"))
        if (not isinstance(row_identity[0], str) or not row_identity[0].strip()
                or not _entity(row_identity[1]) or not _entity(row_identity[2])):
            issues.append(prefix + "Lease, bicycle and original citizen identities must be valid.")
        elif identity is None:
            identity = row_identity
        elif row_identity != identity:
            issues.append(prefix + "A run must describe exactly one lease, native bike and original citizen.")

        if event in ("custody_handoff_failed", "custody_hold_rejected"):
            issues.append(prefix + "The native custody transition failed or accounting refused it.")
        if event == "custody_city_unloaded" and retained_frame is not None and proof_frame is None:
            issues.append(prefix + "City unloading interrupted the unproven custody interval.")
        if event == "custody_loading_completed" and proof_frame is None:
            issues.append(prefix + "Loading occurred before the custody owner-sweep proof.")

        if event == "custody_handoff_requested":
            if requested_frame is not None:
                issues.append(prefix + "More than one handoff was requested in this run.")
            requested_frame = frame
            issues.extend(prefix + message for message in _handoff_errors(row))

        if event == "custody_retained":
            if requested_frame is None:
                issues.append(prefix + "Retention has no preceding permitted handoff.")
            if retained_frame is not None:
                issues.append(prefix + "More than one retention transition was recorded.")
            retained_frame = frame
            custodian = row.get("custodian")

        if retained_frame is not None and proof_frame is None:
            issues.extend(prefix + message for message in _retained_errors(row, custodian))

        if event == "custody_owner_sweep_survived":
            if proof_frame is not None:
                issues.append(prefix + "Duplicate owner-sweep proof.")
            if retained_frame is None:
                issues.append(prefix + "Owner-sweep proof has no preceding retained bicycle.")
            elif frame - retained_frame <= 16384:
                issues.append(prefix + "Owner-sweep proof must exceed 16,384 frames after retention.")
            if row.get("ownerSweepProven") is not True or row.get("continuityBroken") is not False:
                issues.append(prefix + "Owner-sweep proof lacks the runtime continuity assertion.")
            proof_frame = frame

    if issues:
        status = "failed"
    elif requested_frame is not None and retained_frame is not None and proof_frame is not None:
        status = "passed"
    else:
        status = "incomplete"
    return {
        "status": status, "issues": issues, "rows": row_count,
        "session": session_run[0] if session_run else "",
        "runId": session_run[1] if session_run else "",
        "leaseId": identity[0] if identity else "",
        "bike": identity[1] if identity else "",
        "citizen": identity[2] if identity else "",
        "custodian": custodian or "",
        "requestedFrame": requested_frame, "retainedFrame": retained_frame, "proofFrame": proof_frame,
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("observations", type=Path)
    parser.add_argument("--session", help="Select one city-session GUID from an appended journal.")
    parser.add_argument("--run-id", help="Select one explicitly named probe run.")
    args = parser.parse_args(argv)
    rows = []
    try:
        with args.observations.open(encoding="utf-8-sig") as stream:
            for number, line in enumerate(stream, 1):
                if not line.strip():
                    continue
                row = json.loads(line)
                if args.session and isinstance(row, dict) and row.get("session") != args.session:
                    continue
                if args.run_id and isinstance(row, dict) and row.get("runId") != args.run_id:
                    continue
                rows.append(row)
        result = verify(rows)
    except (OSError, ValueError) as error:
        result = {"status": "failed", "issues": [str(error)]}
    print(json.dumps(result, indent=2))
    return {"passed": 0, "failed": 1, "incomplete": 2}[result["status"]]


if __name__ == "__main__":
    raise SystemExit(main())