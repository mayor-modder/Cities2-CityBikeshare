import copy
import importlib.util
from pathlib import Path
import unittest


PATH = Path(__file__).resolve().parents[1] / 'BikesharePrototype/verify_van_probe.py'
SPEC = importlib.util.spec_from_file_location('van_evidence', PATH)
van = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(van)


def trace():
    """Hand-checked synthetic 100 m outbound and 100 m return; not a live result."""
    rows = []
    def emit(name, x=0, distance=0, **extra):
        row = dict(schema=1, session='session-one', runId='run-one', eventName=name,
                   frame=len(rows)*16, stage='outbound', van='0:0', sourceStation='10:1',
                   targetBike='20:1', target='20:1', pathRequest='30:1', x=x, y=0, z=0,
                   tripDistance=distance, arrivalDistance=100-x, arrivalLimit=20,
                   pathState='0', pathElements=4, pathEndReached=False, pathRequests=0,
                   forcedPositionWrites=0, vanExists=False, initialSeparation=100, note='fixture',
                   collect=False, hasCargo=False, destinationStation='0:0')
        row.update(extra)
        rows.append(row)
    emit('van_run_started')
    emit('van_path_requested', pathRequests=1)
    emit('van_path_ready', pathRequests=1)
    emit('van_spawned', van='40:1', vanExists=True, pathRequests=1)
    emit('van_departed', x=20, distance=20, van='40:1', vanExists=True, pathRequests=1)
    emit('van_target_arrived', x=100, distance=100, van='40:1', vanExists=True,
         pathRequests=1, pathEndReached=True)
    for name in ('van_return_started', 'van_path_requested', 'van_path_ready',
                 'van_returned', 'van_cleanup_requested', 'van_run_completed'):
        returned = name in ('van_returned', 'van_cleanup_requested', 'van_run_completed')
        emit(name, x=0 if returned else 100, distance=200 if returned else 100,
             stage='return', van='40:1', vanExists=name != 'van_run_completed',
             target='10:1', pathRequest='40:1', pathRequests=2 if name != 'van_return_started' else 1,
             arrivalDistance=0 if returned else 100,
             pathEndReached=returned)
    return rows


def collection_trace():
    rows = trace()
    result = []
    for row in rows:
        row.update(collect=True, destinationStation='50:1')
        if row['stage'] == 'return': row['target'] = '50:1'
        row['hasCargo'] = row['stage'] == 'return' and row['eventName'] not in ('van_cleanup_requested', 'van_run_completed')
        result.append(row)
        if row['eventName'] in ('van_target_arrived', 'van_returned'):
            callback = copy.deepcopy(row)
            callback['eventName'] = 'van_cargo_loaded' if row['eventName'] == 'van_target_arrived' else 'van_cargo_delivered'
            callback['hasCargo'] = row['eventName'] == 'van_target_arrived'
            result.append(callback)
    return result


class CollectionVanEvidenceTests(unittest.TestCase):
    def assert_collection_failed(self, rows):
        self.assertEqual('failed', van.verify(rows, collect=True)['status'])

    def test_opt_in_collection_proves_only_movement_and_reported_callbacks(self):
        result = van.verify(collection_trace(), collect=True)
        self.assertEqual('passed', result['status'])
        self.assertEqual('van_movement_and_reported_cargo_callbacks', result['scope'])

    def test_default_mode_rejects_cargo_and_collect_flag(self):
        self.assertEqual('failed', van.verify(collection_trace())['status'])
        rows = trace()
        for row in rows: row['collect'] = True
        self.assertEqual('failed', van.verify(rows)['status'])

    def test_collection_mode_requires_collection_flag_on_every_observation(self):
        rows = collection_trace(); rows[4]['collect'] = False
        self.assert_collection_failed(rows)

    def test_load_callback_must_follow_target_arrival(self):
        rows = collection_trace(); rows[5], rows[6] = rows[6], rows[5]
        self.assert_collection_failed(rows)

    def test_cargo_must_be_loaded_before_return_path(self):
        rows = collection_trace(); del rows[6]
        self.assert_collection_failed(rows)

    def test_delivery_callback_must_follow_destination_arrival(self):
        rows = collection_trace(); rows[10], rows[11] = rows[11], rows[10]
        self.assert_collection_failed(rows)

    def test_collection_destination_is_stable_and_different_from_source(self):
        for destination in ('10:1', '0:0'):
            rows = collection_trace()
            for row in rows:
                row['destinationStation'] = destination
                if row['stage'] == 'return': row['target'] = destination
            self.assert_collection_failed(rows)
        rows = collection_trace(); rows[-1].update(destinationStation='51:1', target='51:1')
        self.assert_collection_failed(rows)

    def test_collection_return_target_must_be_destination_station(self):
        rows = collection_trace(); rows[10]['target'] = '10:1'
        self.assert_collection_failed(rows)

    def test_cargo_flag_is_false_then_true_then_false(self):
        for index, value in ((0, True), (5, True), (6, False), (7, False), (10, False), (11, True), (13, True)):
            rows = collection_trace(); rows[index]['hasCargo'] = value
            self.assert_collection_failed(rows)

    def test_delivery_callback_required_before_cleanup(self):
        rows = collection_trace(); del rows[11]
        self.assert_collection_failed(rows)

    def test_collection_callback_cannot_switch_selected_bike(self):
        rows = collection_trace(); rows[6]['targetBike'] = '21:1'
        self.assert_collection_failed(rows)

    def test_partial_collection_prefixes_remain_incomplete(self):
        rows = collection_trace()
        for length in range(len(rows)):
            self.assertEqual('incomplete', van.verify(rows[:length], collect=True)['status'])


class VanEvidenceTests(unittest.TestCase):
    def assert_failed(self, rows):
        self.assertEqual('failed', van.verify(rows)['status'])

    def test_complete_same_van_round_trip_and_cleanup_passes(self):
        self.assertEqual('passed', van.verify(trace())['status'])

    def test_every_unfinished_prefix_is_incomplete(self):
        rows = trace()
        for length in range(len(rows)):
            with self.subTest(length=length):
                self.assertEqual('incomplete', van.verify(rows[:length])['status'])

    def test_van_identity_swap_is_rejected(self):
        rows = trace(); rows[5]['van'] = '41:1'
        self.assert_failed(rows)

    def test_station_or_selected_bike_swap_is_rejected(self):
        for field in ('sourceStation', 'targetBike'):
            rows = trace(); rows[5][field] = '99:1'
            self.assert_failed(rows)

    def test_active_destination_must_match_leg(self):
        rows = trace(); rows[9]['target'] = '20:1'
        self.assert_failed(rows)

    def test_no_path_end_cannot_prove_either_arrival(self):
        for index in (5, 9):
            rows = trace(); rows[index]['pathEndReached'] = False
            self.assert_failed(rows)

    def test_path_ready_requires_nonempty_resolved_path(self):
        rows = trace(); rows[2]['pathElements'] = 0
        self.assert_failed(rows)

    def test_path_ready_cannot_switch_request_entity(self):
        rows = trace(); rows[2]['pathRequest'] = '31:1'
        self.assert_failed(rows)

    def test_return_requires_its_own_ready_path(self):
        rows = trace(); del rows[8]
        self.assert_failed(rows)

    def test_both_arrivals_must_be_within_bounded_radius(self):
        for index in (5, 9):
            rows = trace(); rows[index]['arrivalDistance'] = 21
            self.assert_failed(rows)

    def test_arrival_radius_cannot_exceed_thirty_meters(self):
        rows = trace()
        for row in rows: row['arrivalLimit'] = 1000
        self.assert_failed(rows)

    def test_cumulative_counter_cannot_replace_physical_departure(self):
        rows = trace(); rows[4]['x'] = 0
        self.assert_failed(rows)

    def test_return_requires_physical_movement_and_distance_growth(self):
        for changes in ({'x':100}, {'tripDistance':100}):
            rows = trace(); rows[9].update(changes)
            self.assert_failed(rows)

    def test_completion_without_return_is_rejected(self):
        rows = trace(); del rows[6:10]
        self.assert_failed(rows)

    def test_cleanup_must_be_requested_before_completion(self):
        rows = trace(); del rows[-2]
        self.assert_failed(rows)

    def test_completion_requires_entity_confirmed_gone(self):
        rows = trace(); rows[-1]['vanExists'] = True
        self.assert_failed(rows)

    def test_forced_postspawn_position_write_is_rejected(self):
        rows = trace(); rows[8]['forcedPositionWrites'] = 1
        self.assert_failed(rows)

    def test_run_or_session_mixing_is_rejected(self):
        for field in ('runId', 'session'):
            rows = trace(); rows[5][field] = 'other'
            self.assert_failed(rows)

    def test_backwards_frames_are_rejected(self):
        rows = trace(); rows[6]['frame'] = 1
        self.assert_failed(rows)

    def test_decreasing_observed_distance_is_rejected(self):
        rows = trace(); rows[6]['tripDistance'] = 99
        self.assert_failed(rows)

    def test_failure_or_reset_invalidates_even_completed_trace(self):
        for name in ('van_run_failed', 'van_session_reset'):
            rows = trace(); row = copy.deepcopy(rows[-1]); row['eventName'] = name
            rows.append(row)
            self.assert_failed(rows)

    def test_nonfinite_and_boolean_measurements_are_rejected(self):
        for field in ('x', 'tripDistance', 'arrivalDistance', 'arrivalLimit'):
            for value in (float('nan'), float('inf'), True):
                rows = trace(); rows[5][field] = value
                self.assert_failed(rows)

    def test_duplicate_completion_or_started_event_is_rejected(self):
        for index in (0, -1):
            rows = trace(); rows.insert(index if index == 0 else len(rows), copy.deepcopy(rows[index]))
            self.assert_failed(rows)

    def test_spawned_van_must_exist(self):
        rows = trace(); rows[3]['vanExists'] = False
        self.assert_failed(rows)

    def test_null_required_identity_is_rejected(self):
        for field in ('sourceStation', 'targetBike'):
            rows = trace()
            for row in rows: row[field] = '0:0'
            self.assert_failed(rows)

    def test_invalid_schema_and_counter_types_are_rejected(self):
        for field, value in (('schema', 2), ('frame', True), ('pathRequests', True),
                             ('pathElements', -1), ('forcedPositionWrites', False),
                             ('pathState', True)):
            rows = trace(); rows[4][field] = value
            self.assert_failed(rows)

    def test_each_leg_requires_exactly_one_path_request(self):
        rows = trace(); rows[8]['pathRequests'] = 3
        self.assert_failed(rows)

    def test_close_source_and_target_cannot_prove_van_trip(self):
        rows = trace()
        for row in rows: row['initialSeparation'] = 5
        self.assert_failed(rows)

    def test_unknown_event_cannot_hide_invalid_transition(self):
        rows = trace(); rows[9]['eventName'] = 'van_fake_arrival'
        self.assert_failed(rows)

    def test_departure_requires_ten_observed_meters(self):
        rows = trace(); rows[4]['tripDistance'] = 9
        self.assert_failed(rows)

    def test_native_updated_state_and_prearrival_sentinel_are_supported(self):
        rows = trace()
        for index in (0, 1, 2, 3, 6, 7, 8): rows[index]['arrivalDistance'] = -1
        for index in (2, 5, 8, 9): rows[index]['pathState'] = 'Updated'
        self.assertEqual('passed', van.verify(rows)['status'])

    def test_unresolved_or_failed_path_cannot_prove_ready_or_arrival(self):
        for index in (2, 5, 8, 9):
            for state in ('Pending', 'Scheduled', 'Failed', 'Stuck', 'Obsolete', 'Updated, CachedObsolete'):
                rows = trace(); rows[index]['pathState'] = state
                self.assert_failed(rows)

    def test_negative_arrival_sentinel_cannot_prove_arrival(self):
        rows = trace(); rows[5]['arrivalDistance'] = -1
        self.assert_failed(rows)

    def test_later_state_cannot_contradict_confirmed_deletion(self):
        rows = trace(); row = copy.deepcopy(rows[-1])
        row.update(eventName='van_state', frame=row['frame']+16, vanExists=True)
        rows.append(row)
        self.assert_failed(rows)


if __name__ == '__main__':
    unittest.main()
