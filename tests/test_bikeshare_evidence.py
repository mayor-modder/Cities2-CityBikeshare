import copy
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest


MODULE_PATH = Path(__file__).resolve().parents[1] / "CityBikes" / "verify_evidence.py"
SPEC = importlib.util.spec_from_file_location("bikeshare_evidence", MODULE_PATH)
evidence = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(evidence)


def observed_journey():
    names = ["train_observed", "train_exited", "lease_assigned", "pickup_observed",
             "bike_moving", "stop_observed", "stop_held", "retrieval_observed",
             "retrieved_bike_moving"]
    rows = []
    for i, name in enumerate(names):
        rows.append(dict(schema=1, run="run-a", caseId="case-a", eventName=name,
                         frame=100 + i * 16, citizen="10:2", bike="20:3",
                         train="30:4", pickup="40:5", home="50:6", stop="60:7",
                         location="60:7" if "stop_" in name else "40:5",
                         purpose="Shopping", awayFromHome=True, driver=True,
                         distance=20.0 if "moving" in name else 2.0,
                         stillAssigned=True, parked="stop_" in name,
                         pickupLimit=15.0, parkingLane="70:8", retrievalSourceLane="70:8",
                         stopDistance=20.0, stopLimit=100.0))
    return rows


class BikeshareEvidenceTests(unittest.TestCase):
    def test_cli_defaults_to_latest_city_and_accepts_explicit_run(self):
        for fixture, mode in ((observed_journey, []), (autonomous_pickup, ["--autonomous-pickup"])):
            with self.subTest(mode=mode), TemporaryDirectory() as directory:
                trace = Path(directory) / "observations.jsonl"
                archive = trace.with_name(trace.name + ".1")
                archive.write_text("".join(json.dumps(row) + "\n" for row in fixture()), encoding="utf-8")
                trace.write_text(json.dumps(dict(schema=1, run="run-b", eventName="city_loaded")) + "\n",
                                 encoding="utf-8")
                command = [sys.executable, str(MODULE_PATH), str(trace), *mode]
                latest = subprocess.run(command, capture_output=True, text=True)
                self.assertEqual(1, latest.returncode, latest.stderr or latest.stdout)
                self.assertEqual("run-b", json.loads(latest.stdout)["run"])
                older = subprocess.run([*command, "--run", "run-a"], capture_output=True, text=True)
                self.assertEqual(0, older.returncode, older.stderr or older.stdout)
                self.assertEqual("run-a", json.loads(older.stdout)["run"])

    def test_observed_train_pickup_stop_and_same_bike_retrieval_pass(self):
        self.assertEqual("passed", evidence.verify_events(observed_journey())["status"])

    def test_spawn_and_assignment_alone_do_not_prove_pickup(self):
        self.assertEqual("incomplete", evidence.verify_events(observed_journey()[:3])["status"])

    def test_riding_a_different_bike_after_stop_fails(self):
        rows = observed_journey()
        rows[-2]["bike"] = rows[-1]["bike"] = "21:3"
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_citizens_cannot_be_combined_into_one_proof(self):
        rows = observed_journey()
        rows[-1]["citizen"] = "11:2"
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_home_pickup_does_not_prove_away_from_home_feature(self):
        rows = observed_journey()
        rows[2]["awayFromHome"] = False
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_teleport_to_stop_without_observed_ride_is_incomplete(self):
        rows = [r for r in observed_journey() if r["eventName"] != "bike_moving"]
        self.assertEqual("incomplete", evidence.verify_events(rows)["status"])

    def test_stop_must_be_at_the_school_or_shop_destination(self):
        rows = observed_journey()
        rows[5]["location"] = "61:7"
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_stop_must_preserve_assignment_and_parked_bike(self):
        for field in ("stillAssigned", "parked"):
            with self.subTest(field=field):
                rows = observed_journey()
                rows[6][field] = False
                self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_bike_parked_far_from_stop_does_not_prove_cycling_to_stop(self):
        rows = observed_journey()
        rows[5]["stopDistance"] = 500.0
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_stop_cannot_change_parking_lanes_while_rider_is_inside(self):
        rows = observed_journey()
        rows[6]["parkingLane"] = "71:8"
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_retrieval_must_be_near_the_observed_stop_parking(self):
        rows = observed_journey()
        rows[-2]["distance"] = 500.0
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_retrieval_must_reference_the_observed_stop_parking_lane(self):
        rows = observed_journey()
        rows[-2]["retrievalSourceLane"] = "71:8"
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_boarding_far_from_provider_is_not_pickup_proof(self):
        rows = observed_journey()
        rows[3]["distance"] = 200.0
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_passenger_or_stationary_boarding_does_not_prove_riding(self):
        for field, value in (("driver", False), ("distance", 0.0)):
            with self.subTest(field=field):
                rows = observed_journey()
                rows[-1][field] = value
                self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_reordered_or_repeated_frames_cannot_pass(self):
        rows = observed_journey()
        rows[-1]["frame"] = rows[5]["frame"]
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_different_runs_and_cases_do_not_share_evidence(self):
        rows = observed_journey()
        for row in rows[5:]:
            row["caseId"] = "case-b"
        self.assertEqual("incomplete", evidence.verify_events(rows)["status"])

    def test_explicit_failure_after_complete_sequence_prevents_pass(self):
        rows = observed_journey()
        failure = copy.deepcopy(rows[-1])
        failure.update(eventName="case_failed", frame=999, note="Bike lost")
        rows.append(failure)
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_train_identity_is_required(self):
        rows = observed_journey()
        rows[0]["train"] = "0:0"
        self.assertEqual("failed", evidence.verify_events(rows)["status"])

    def test_none_or_non_school_shop_purpose_cannot_pass(self):
        rows = observed_journey()
        for row in rows:
            row["purpose"] = "GoingHome"
        self.assertEqual("failed", evidence.verify_events(rows)["status"])


def autonomous_pickup():
    rows = observed_journey()[:5]
    for row in rows:
        row.update(routingMode="nativeReplan", itineraryControlled=False,
                   explicitPathRequests=0, nativeReplans=1 if row["eventName"] in ("pickup_observed", "bike_moving") else 0,
                   target="50:6", currentPurpose="GoingHome", purpose="GoingHome")
    replan = copy.deepcopy(rows[2])
    replan.update(eventName="native_replan_requested", nativeReplans=1)
    rows.insert(3, replan)
    return rows


class AutonomousPickupEvidenceTests(unittest.TestCase):
    def test_native_choice_on_unchanged_trip_passes(self):
        self.assertEqual("passed", evidence.verify_autonomous_pickup(autonomous_pickup())["status"])

    def test_explicit_bike_path_request_cannot_prove_native_choice(self):
        rows = autonomous_pickup()
        forced = copy.deepcopy(rows[2])
        forced.update(eventName="native_path_requested")
        rows.insert(3, forced)
        self.assertEqual("failed", evidence.verify_autonomous_pickup(rows)["status"])

    def test_controlled_itinerary_cannot_prove_natural_pickup(self):
        rows = autonomous_pickup()
        rows[-1]["itineraryControlled"] = True
        self.assertEqual("failed", evidence.verify_autonomous_pickup(rows)["status"])

    def test_changed_destination_or_purpose_fails(self):
        for key, value in (("target", "51:6"), ("currentPurpose", "Shopping")):
            with self.subTest(key=key):
                rows = autonomous_pickup()
                rows[-1][key] = value
                self.assertEqual("failed", evidence.verify_autonomous_pickup(rows)["status"])

    def test_bike_assignment_without_boarding_is_incomplete(self):
        self.assertEqual("incomplete", evidence.verify_autonomous_pickup(autonomous_pickup()[:3])["status"])

    def test_a_different_bicycle_or_non_driver_cannot_pass(self):
        for key, value in (("bike", "21:3"), ("driver", False), ("distance", 0.0)):
            with self.subTest(key=key):
                rows = autonomous_pickup()
                rows[-1][key] = value
                self.assertEqual("failed", evidence.verify_autonomous_pickup(rows)["status"])

    def test_missing_replan_event_cannot_pass_replan_mode(self):
        rows = [r for r in autonomous_pickup() if r["eventName"] != "native_replan_requested"]
        self.assertEqual("failed", evidence.verify_autonomous_pickup(rows)["status"])

    def test_offer_only_passes_without_path_invalidation(self):
        rows = [r for r in autonomous_pickup() if r["eventName"] != "native_replan_requested"]
        for row in rows:
            row.update(routingMode="offerOnly", nativeReplans=0)
        self.assertEqual("passed", evidence.verify_autonomous_pickup(rows)["status"])


if __name__ == "__main__":
    unittest.main()
