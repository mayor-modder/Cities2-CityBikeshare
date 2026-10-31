import copy
import importlib.util
from pathlib import Path
import unittest

PATH = Path(__file__).resolve().parents[1] / "BikesharePrototype/verify_custody_probe.py"
SPEC = importlib.util.spec_from_file_location("custody_evidence", PATH)
custody = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(custody)


def trace():
    base = dict(schema=1, session="city-session-a", runId="custody-run-a",
                leaseId="lease-a", bike="10:1", citizen="20:1", actor="30:1",
                keeper="20:1", borrowerBike="10:1", custodian="0:0",
                enabled=True, retain=True, rented=True, returning=False,
                bikeExists=True, deleted=False, parked=True, parkingCorrection=False,
                placementPending=False, ownerPaired=True, borrowerOwnerEnabled=True,
                nativeHomeTarget=True, actorInVehicle=False, passengers=0,
                homewardObserved=True, atHome=True, held=False, custodyIntact=False,
                continuityBroken=False, ownerSweepProven=False,
                home="40:1", currentBuilding="40:1", parkingLane="50:1",
                purpose="GoingHome", blockReason="")
    rows = [dict(base, frame=1000, eventName="custody_state"),
            dict(base, frame=1001, eventName="custody_handoff_requested")]
    retained = dict(base, keeper="60:1", borrowerBike="0:0", custodian="60:1",
                    ownerPaired=False, borrowerOwnerEnabled=False, returning=True,
                    held=True, custodyIntact=True)
    rows.append(dict(retained, frame=1001, eventName="custody_retained"))
    rows.append(dict(retained, frame=9000, eventName="custody_checkpoint", purpose="Sleeping"))
    rows.append(dict(retained, frame=17386, eventName="custody_owner_sweep_survived",
                     purpose="Sleeping", ownerSweepProven=True))
    return rows


class CustodyEvidenceTests(unittest.TestCase):
    def test_completed_single_bike_custody_survives_a_full_owner_sweep(self):
        result = custody.verify(trace())
        self.assertEqual("passed", result["status"])
        self.assertEqual("10:1", result["bike"])

    def test_observation_only_is_not_retention_evidence(self):
        rows = trace()[:2]
        for row in rows:
            row["retain"] = False
            row["eventName"] = "custody_state"
        self.assertEqual("incomplete", custody.verify(rows)["status"])

    def test_armed_retention_cannot_claim_an_observation_only_handoff(self):
        rows = trace()
        rows[1]["retain"] = False
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_missing_retained_event_is_incomplete(self):
        self.assertEqual("incomplete", custody.verify(trace()[:2])["status"])

    def test_retention_without_a_sweep_is_incomplete(self):
        self.assertEqual("incomplete", custody.verify(trace()[:4])["status"])

    def test_sweep_without_a_requested_handoff_is_rejected(self):
        rows = trace()
        del rows[1]
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_school_or_shop_stop_cannot_be_the_handoff(self):
        for field, value in (("atHome", False), ("currentBuilding", "99:1")):
            rows = trace()
            rows[1][field] = value
            self.assertEqual("failed", custody.verify(rows)["status"])

    def test_handoff_must_have_stable_native_parking_and_dismount(self):
        for field, value in (("parked", False), ("nativeHomeTarget", False),
                             ("passengers", 1), ("passengers", -1),
                             ("actorInVehicle", True), ("parkingCorrection", True),
                             ("placementPending", True), ("ownerPaired", False)):
            rows = trace()
            rows[1][field] = value
            self.assertEqual("failed", custody.verify(rows)["status"], field)

    def test_original_borrower_must_no_longer_own_the_retained_bike(self):
        rows = trace()
        rows[2]["borrowerBike"] = rows[2]["bike"]
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_custodian_must_be_distinct_and_match_the_native_keeper(self):
        for field, value in (("custodian", "20:1"), ("keeper", "99:1"),
                             ("custodian", "0:0"), ("custodyIntact", False)):
            rows = trace()
            rows[2][field] = value
            self.assertEqual("failed", custody.verify(rows)["status"], field)

    def test_owner_pair_break_before_proof_invalidates_the_run(self):
        rows = trace()
        rows[3]["keeper"] = "0:0"
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_missing_or_deleted_bike_before_proof_invalidates_the_run(self):
        for field, value in (("bikeExists", False), ("deleted", True)):
            rows = trace()
            rows[3][field] = value
            self.assertEqual("failed", custody.verify(rows)["status"])

    def test_gap_in_runtime_observation_cannot_claim_a_full_sweep(self):
        rows = trace()
        rows[3]["continuityBroken"] = True
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_sweep_must_exceed_16384_frames_after_retention(self):
        rows = trace()
        rows[-1]["frame"] = 17385
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_sweep_must_carry_the_runtime_continuity_assertion(self):
        rows = trace()
        rows[-1]["ownerSweepProven"] = False
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_cross_city_or_cross_run_rows_cannot_complete_each_other(self):
        for field in ("session", "runId"):
            rows = trace()
            rows[-1][field] = "another"
            self.assertEqual("failed", custody.verify(rows)["status"], field)

    def test_lease_bike_and_original_citizen_cannot_change(self):
        for field in ("leaseId", "bike", "citizen"):
            rows = trace()
            rows[3][field] = "different"
            self.assertEqual("failed", custody.verify(rows)["status"], field)

    def test_duplicate_retention_cannot_hide_a_second_handoff(self):
        rows = trace()
        rows.insert(3, copy.deepcopy(rows[2]))
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_frame_order_and_frame_type_are_validated(self):
        for value in (999, True, 1001.5):
            rows = trace()
            rows[3]["frame"] = value
            self.assertEqual("failed", custody.verify(rows)["status"])

    def test_missing_session_is_rejected(self):
        rows = trace()
        del rows[2]["session"]
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_native_custody_failure_event_invalidates_pending_proof(self):
        rows = trace()
        rows[3]["eventName"] = "custody_handoff_failed"
        self.assertEqual("failed", custody.verify(rows)["status"])

    def test_incomplete_trace_cannot_hide_an_observed_ownership_break(self):
        rows = trace()[:4]
        rows[3]["custodyIntact"] = False
        self.assertEqual("failed", custody.verify(rows)["status"])


if __name__ == "__main__":
    unittest.main()