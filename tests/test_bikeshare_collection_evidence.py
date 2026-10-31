import copy
import importlib.util
from pathlib import Path
import unittest

PATH = Path(__file__).resolve().parents[1] / "BikesharePrototype/verify_collection_probe.py"
SPEC = importlib.util.spec_from_file_location("collection_evidence", PATH)
collection = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(collection)


def trace():
    base = dict(schema=1, session="city-session-a", transferId="transfer-a",
                bike="10:1", van="0:0", sourceStation="20:1", destinationStation="30:1",
                bikeExists=True, ownerSweepProven=True, pathEndReached=False,
                arrivalDistance=-1, sourceFleet=10, sourceStored=6, sourceHeld=1,
                sourceCargo=0, destinationFleet=5, destinationStored=2)
    rows = [dict(base, eventName="collection_admitted", state="Admitted", frame=1000)]
    pickup = dict(base, van="40:1", pathEndReached=True, arrivalDistance=12)
    rows.append(dict(pickup, eventName="collection_loading_requested", state="Admitted", frame=2000))
    cargo = dict(pickup, bikeExists=False, ownerSweepProven=False,
                 sourceHeld=0, sourceCargo=1, sourceStored=7, arrivalDistance=-1)
    rows.append(dict(cargo, eventName="collection_loaded", state="Cargo", frame=2001))
    ready = dict(cargo, destinationStored=1, arrivalDistance=8)
    rows.append(dict(ready, eventName="collection_delivery_ready", state="Cargo", frame=3000))
    rows.append(dict(ready, eventName="collection_delivered", state="Delivered", frame=3000,
                     sourceFleet=9, sourceCargo=0, destinationFleet=6, destinationStored=2))
    return rows


class CollectionEvidenceTests(unittest.TestCase):
    def test_verified_loading_and_atomic_cross_station_delivery_pass(self):
        result = collection.verify(trace())
        self.assertEqual("passed", result["status"])
        self.assertEqual("40:1", result["van"])

    def test_unfinished_valid_transfer_is_incomplete(self):
        self.assertEqual("incomplete", collection.verify(trace()[:3])["status"])

    def test_admission_requires_retained_physical_bike_and_owner_sweep(self):
        for field, value in (("bikeExists", False), ("ownerSweepProven", False), ("sourceHeld", 0)):
            rows = trace()
            rows[0][field] = value
            self.assertEqual("failed", collection.verify(rows)["status"], field)

    def test_loading_rechecks_owner_sweep_and_native_arrival(self):
        for field, value in (("ownerSweepProven", False), ("pathEndReached", False),
                             ("arrivalDistance", 30.01), ("arrivalDistance", -1),
                             ("arrivalDistance", float("nan")), ("arrivalDistance", True)):
            rows = trace()
            rows[1][field] = value
            self.assertEqual("failed", collection.verify(rows)["status"], field)

    def test_loaded_cargo_requires_native_bike_to_be_gone(self):
        rows = trace()
        rows[2]["bikeExists"] = True
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_loading_requires_a_later_native_deletion_observation(self):
        rows = trace()
        rows[2]["frame"] = rows[1]["frame"]
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_credit_stays_consumed_as_held_then_cargo(self):
        for index, field, value in ((1, "sourceCargo", 1), (2, "sourceHeld", 1), (2, "sourceCargo", 0)):
            rows = trace()
            rows[index][field] = value
            self.assertEqual("failed", collection.verify(rows)["status"], field)

    def test_virtual_stock_cannot_include_the_cargo_credit(self):
        rows = trace()
        rows[2]["sourceStored"] = 10
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_unrelated_rentals_may_change_stored_counts_before_delivery(self):
        rows = trace()
        rows[1]["sourceStored"] = 4
        rows[2]["sourceStored"] = 3
        rows[2]["destinationStored"] = 4
        self.assertEqual("passed", collection.verify(rows)["status"])

    def test_loading_cannot_change_fleet_allocations(self):
        rows = trace()
        rows[2]["sourceFleet"] = 11
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_delivery_requires_a_native_arrival_within_thirty_meters(self):
        for field, value in (("pathEndReached", False), ("arrivalDistance", 31)):
            rows = trace()
            rows[3][field] = value
            self.assertEqual("failed", collection.verify(rows)["status"], field)

    def test_delivered_event_requires_immediately_preceding_same_frame_ready_event(self):
        rows = trace()
        rows[-1]["frame"] += 1
        self.assertEqual("failed", collection.verify(rows)["status"])
        self.assertEqual("failed", collection.verify(trace()[:3] + trace()[4:])["status"])

    def test_delivery_moves_exactly_one_allocation_and_one_stored_credit(self):
        for field, value in (("sourceFleet", 10), ("destinationFleet", 5),
                             ("destinationStored", 1), ("sourceStored", 8), ("sourceCargo", 1)):
            rows = trace()
            rows[-1][field] = value
            self.assertEqual("failed", collection.verify(rows)["status"], field)

    def test_repeated_delivery_cannot_mint_a_second_credit(self):
        rows = trace()
        rows.append(copy.deepcopy(rows[-1]))
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_transfer_id_session_bike_van_and_station_identities_cannot_change(self):
        for field in ("session", "transferId", "bike", "van", "sourceStation", "destinationStation"):
            rows = trace()
            rows[2][field] = "another" if field in ("session", "transferId") else "99:1"
            self.assertEqual("failed", collection.verify(rows)["status"], field)

    def test_admission_may_have_only_the_one_initial_unbound_van(self):
        rows = trace()
        rows[1]["van"] = "0:0"
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_delivery_to_origin_is_not_the_cross_station_proof(self):
        rows = trace()
        for row in rows:
            row["destinationStation"] = row["sourceStation"]
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_phase_order_and_reported_states_must_agree(self):
        rows = trace()
        rows[2]["state"] = "Delivered"
        self.assertEqual("failed", collection.verify(rows)["status"])
        rows = trace()
        rows[1], rows[2] = rows[2], rows[1]
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_missing_admission_cannot_be_inferred_from_later_success(self):
        self.assertEqual("failed", collection.verify(trace()[1:])["status"])

    def test_failed_transfer_cannot_pass_even_if_delivery_is_later_claimed(self):
        rows = trace()
        failed = dict(rows[2], eventName="collection_failed", state="Failed")
        rows.insert(3, failed)
        self.assertEqual("failed", collection.verify(rows)["status"])

    def test_invalid_counter_and_frame_types_are_rejected(self):
        for field, value in (("sourceCargo", True), ("sourceStored", -1), ("frame", 100.5)):
            rows = trace()
            rows[2][field] = value
            self.assertEqual("failed", collection.verify(rows)["status"], field)

    def test_delivery_cannot_reintroduce_a_native_bike(self):
        rows = trace()
        rows[-1]["bikeExists"] = True
        self.assertEqual("failed", collection.verify(rows)["status"])


if __name__ == "__main__":
    unittest.main()