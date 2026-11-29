import copy
import json
from tempfile import TemporaryDirectory
import importlib.util
from pathlib import Path
from unittest.mock import patch
import unittest
from CityBikes import journal_segments

PATH = Path(__file__).resolve().parents[1] / 'CityBikes/verify_provider.py'
SPEC = importlib.util.spec_from_file_location('provider_evidence', PATH)
provider = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(provider)


def trace():
    rows = []
    def emit(name, case='', state=(20, 0, 0, 0), **extra):
        rows.append(dict(schema=1, run='run', poolEpoch='pool', frame=len(rows)*64,
                         eventName=name, caseId=case, citizen=case+':1', bike=case+':2',
                         pickup='station:1', home='home:1', capacity=20,
                         available=state[0], offered=state[1], rented=state[2], returning=state[3],
                         explicitPathRequests=0, itineraryControlled=False, nativeReplans=1,
                         driver=True, stillAssigned=True, bikeExists=True, distance=0,
                         target='destination:1', currentPurpose='GoingHome', **extra))
    emit('provider_started')
    for customer in ('a', 'b'):
        emit('provider_offered', customer, (19,1,0,0))
        emit('provider_pickup', customer, (19,0,1,0))
        emit('provider_moving', customer, (19,0,1,0))
        rows[-1]['distance'] = 12
        emit('provider_released', customer)
        rows[-1]['bikeExists'] = False
        rows[-1]['location'] = 'home:1'
    return rows


class ProviderEvidenceTests(unittest.TestCase):
    def test_multiple_native_rentals_and_recycled_supply(self):
        self.assertEqual('passed', provider.verify(trace())['status'])

    def test_credit_cannot_be_returned_while_entity_exists(self):
        rows = trace(); rows[4]['bikeExists'] = True
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_counters_cannot_hide_an_extra_bike(self):
        rows = trace(); rows[2]['available'] = 20
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_balanced_but_wrong_state_counts_fail(self):
        rows = trace(); rows[2]['offered'] = 1; rows[2]['rented'] = 0
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_single_rider_is_incomplete(self):
        self.assertEqual('incomplete', provider.verify(trace()[:5])['status'])

    def test_restored_rental_seeds_inventory_without_counting_as_new_pickup(self):
        rows = trace()
        offered, pickup, moving, released = rows[1:5]
        saved = dict(rows[0], eventName='provider_baseline', available=19, rented=1,
                     fleetSize=20, leases=[dict(token='a', state=1, citizen=offered['citizen'],
                         bike=offered['bike'], pickup=offered['pickup'], target=offered['target'],
                         purpose=offered['currentPurpose'], boardFrame=pickup['frame'])])
        result = provider.verify([saved, moving, released, *rows[5:]])
        self.assertEqual(('incomplete', 1), (result['status'], result.get('riders')))
        self.assertEqual(1, result['completedHomeRentals'])
        reopened = dict(saved, available=20, rented=0, leases=[])
        self.assertEqual('passed', provider.verify([reopened, *rows[1:]])['status'])

    def test_delivery_checkpoint_preserves_prior_observed_rider(self):
        rows = trace()
        delivery = dict(rows[4], eventName='provider_ledger_checkpoint', caseId='',
                        fleetSize=21, leases=[], available=21)
        source = dict(rows[0], poolEpoch='donor', eventName='provider_baseline', available=19, returning=1,
                      fleetSize=20, leases=[dict(token='cargo', state=5, citizen='', bike='0:0', pickup='station:2')])
        receipt = dict(rows[4], poolEpoch='donor', eventName='provider_ledger_receipt', caseId='cargo',
                       destinationEpoch='pool', ledgerAction='delivery', bikeExists=False)
        for row in rows[5:]:
            row['available'] += 1
        result = provider.verify([source, *rows[:5], receipt, delivery, *rows[5:]])
        self.assertEqual(('passed', 2), (result['status'], result.get('riders')))
        self.assertNotEqual('passed', provider.verify([*rows[:5], delivery, *rows[5:]])['status'])

    def test_checkpoint_cannot_drop_a_live_rental(self):
        rows = trace()
        dropped = dict(rows[0], frame=rows[3]['frame'], eventName='provider_ledger_checkpoint',
                       fleetSize=20, leases=[])
        result = provider.verify([*rows[:4], dropped, *rows[5:]])
        self.assertEqual('failed', result['status'])

    def test_checkpoint_cannot_drop_a_parked_bike(self):
        rows = trace()
        parked = dict(rows[4], eventName='provider_returned_available', driver=False,
                      stillAssigned=False, bikeExists=True, parked=True, parkingLane='park:1')
        forged = dict(rows[0], frame=parked['frame'], eventName='provider_ledger_checkpoint',
                      fleetSize=20, leases=[])
        self.assertEqual('failed', provider.verify([*rows[:4], parked, forged, *rows[5:]])['status'])

    def test_checkpoint_can_cancel_unmaterialized_donor_reservation(self):
        rows = trace()
        reserved = dict(rows[0], eventName='provider_baseline', fleetSize=20, available=19,
                        returning=1, leases=[dict(token='donor', state=4, citizen='', bike='0:0',
                                                  pickup='station:1', stationStock=True)])
        canceled = dict(rows[0], eventName='provider_ledger_checkpoint', fleetSize=20, leases=[])
        self.assertEqual('passed', provider.verify([reserved, canceled, *rows[1:]])['status'])

    def test_receipt_requires_the_correct_cargo_state(self):
        for state, action in ((5, 'missing'), (5, 'auto_return'), (4, 'delivery')):
            with self.subTest(state=state, action=action):
                rows = trace()
                held = dict(rows[0], eventName='provider_baseline', poolEpoch='donor', available=19,
                            fleetSize=20, returning=1, leases=[dict(token='held', state=state,
                                citizen='', bike='0:0', pickup='station:2')])
                receipt = dict(rows[4], eventName='provider_ledger_receipt', poolEpoch='donor',
                               caseId='held', destinationEpoch='pool', ledgerAction=action, bikeExists=False)
                for row in rows[5:]:
                    row['available'] += 1
                result = provider.verify([held, *rows[:5], receipt, *rows[5:]])
                self.assertEqual('failed', result['status'])
                self.assertIn('ledger state', result['reason'])

    def test_former_rider_can_borrow_while_previous_bike_is_held(self):
        rows = trace()
        rows[1]['citizen'] = 'a:1'
        held = dict(rows[0], eventName='provider_baseline', available=19, returning=1,
                    fleetSize=20, leases=[dict(token='previous', state=4, citizen='a:1',
                        bike='old:1', pickup='station:1')])
        new_offer = dict(rows[1], available=18, returning=1)
        result = provider.verify([held, new_offer])
        self.assertEqual(('incomplete', 1), (result['status'], result.get('pools')))

    def test_saved_loan_can_have_a_fallback_borrower_identity(self):
        rows = trace()
        saved = dict(rows[0], eventName='provider_baseline', available=19, offered=1,
                     fleetSize=20, leases=[dict(token='loan', state=0, citizen='0:0',
                         borrower='missing:loan', bike='0:0', pickup='station:1')])
        released = dict(rows[4], caseId='loan', citizen='0:0', bike='0:0')
        result = provider.verify([saved, released])
        self.assertEqual(('incomplete', 1), (result['status'], result.get('pools')))

    def test_ordinary_release_cannot_refund_cargo(self):
        rows = trace()
        cargo = dict(rows[0], eventName='provider_baseline', available=19, returning=1,
                     fleetSize=20, leases=[dict(token='cargo', state=5, citizen='',
                         bike='0:0', pickup='station:1', stationStock=True)])
        refunded = dict(rows[4], caseId='cargo', citizen='', bike='0:0')
        self.assertEqual('failed', provider.verify([cargo, refunded])['status'])

    def test_donor_reservation_cannot_become_idle_bike(self):
        rows = trace()
        donor = dict(token='donor', state=4, citizen='', bike='0:0',
                     pickup='station:1', stationStock=True)
        held = dict(rows[0], eventName='provider_baseline', fleetSize=20, available=19,
                    returning=1, leases=[donor])
        idle = dict(rows[0], eventName='provider_ledger_checkpoint', fleetSize=20, idle=1,
                    leases=[dict(donor, state=3)])
        self.assertEqual('failed', provider.verify([held, idle])['status'])

    def test_donor_stock_requires_delivery_to_another_station(self):
        rows = trace()
        for donor in (True, False):
            with self.subTest(donor=donor):
                cargo = dict(rows[0], eventName='provider_baseline', available=19, returning=1,
                             fleetSize=20, leases=[dict(token='cargo', state=5, citizen='',
                                 bike='0:0' if donor else 'old:1', pickup='station:1', stationStock=donor)])
                receipt = dict(rows[0], eventName='provider_ledger_receipt', caseId='cargo',
                               destinationEpoch='pool', ledgerAction='delivery', bikeExists=False)
                expected = 'failed' if donor else 'passed'
                self.assertEqual(expected, provider.verify([cargo, receipt, *rows[1:]])['status'])

    def test_spawn_without_driving_is_not_pickup(self):
        rows = trace(); rows[2]['driver'] = False
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_changed_bike_identity_fails(self):
        rows = trace(); rows[3]['bike'] = 'different:2'
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_forced_route_is_not_native_choice(self):
        rows = trace(); rows[1]['explicitPathRequests'] = 1
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_reversed_observations_fail(self):
        rows = trace(); rows[3]['frame'] = 0
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_truncated_rental_trace_is_incomplete(self):
        self.assertEqual('incomplete', provider.verify(trace()[:3])['status'])

    def test_rotated_old_tail_cannot_mask_a_complete_new_run(self):
        with TemporaryDirectory() as root:
            path = Path(root) / 'observations.jsonl'
            rows = trace()
            old = dict(rows[-1], run='old')
            path.with_suffix('.jsonl.1').write_text(json.dumps(old) + '\n' + json.dumps(rows[0]), encoding='utf-8')
            path.write_text('\n'.join(map(json.dumps, rows[1:])), encoding='utf-8')
            self.assertEqual('passed', provider.verify_journal(path)['status'])
            self.assertEqual('incomplete', provider.verify_journal(path, 'old')['status'])

    def test_recovery_marks_the_interrupted_run_without_poisoning_the_new_run(self):
        with TemporaryDirectory() as root:
            path = Path(root) / 'observations.jsonl'
            previous = trace()
            gap = dict(schema=1, run='run', eventName='journal_interrupted')
            restarted = [dict(row, run='restarted') for row in trace()]
            path.write_text('\n'.join(map(json.dumps, [*previous, gap, *restarted])), encoding='utf-8')
            self.assertEqual('failed', provider.verify_journal(path, 'run')['status'])
            self.assertEqual('passed', provider.verify_journal(path)['status'])

    def test_provider_selects_and_replays_with_one_read(self):
        with TemporaryDirectory() as root:
            path = Path(root) / 'observations.jsonl'
            path.write_text('\n'.join(map(json.dumps, trace())), encoding='utf-8')
            opens = []
            original_open = journal_segments._open_segment

            def counted_open(file):
                opens.append(file)
                return original_open(file)

            with patch.object(journal_segments, '_open_segment', counted_open):
                self.assertEqual('passed', provider.verify_journal(path)['status'])
            self.assertEqual([path], opens)

    def test_zero_length_ride_fails(self):
        rows = copy.deepcopy(trace()); rows[3]['distance'] = 0
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_two_city_loads_cannot_reuse_passing_rental_evidence(self):
        with TemporaryDirectory() as root:
            path = Path(root) / 'observations.jsonl'
            first = trace()
            closed = dict(first[-1], eventName='provider_session_ended', frame=first[-1]['frame'] + 64)
            for new_id in ('run', 'new-run'):
                started = dict(first[0], run=new_id, poolEpoch='new-pool')
                path.write_text('\n'.join(map(json.dumps, first + [closed, started])), encoding='utf-8')
                result = provider.verify_journal(path)
                self.assertEqual(('incomplete', new_id), (result['status'], result['run']))
            path.write_text('\n'.join(map(json.dumps, first + [closed, {'eventName':'city_loaded','run':'empty-city'}])), encoding='utf-8')
            self.assertEqual('incomplete', provider.verify_journal(path)['status'])

    def test_truncated_opening_record_fails_latest_legacy_city_verification(self):
        with TemporaryDirectory() as root:
            path = Path(root) / 'observations.jsonl'
            first = trace()
            closed = dict(first[-1], eventName='provider_session_ended', frame=first[-1]['frame'] + 64)
            current = [dict(row, poolEpoch='new-pool') for row in trace()]
            corrupt = '{"run":"run","eventName":"provider_started","poolEpoch":"other-pool",'
            for prefix in ([], [json.dumps({'run': 'run', 'eventName': 'city_loaded'})]):
                with self.subTest(explicit_city=bool(prefix)):
                    path.write_text('\n'.join([
                        *map(json.dumps, [*first, closed]), *prefix, corrupt, *map(json.dumps, current)
                    ]), encoding='utf-8')
                    with self.assertRaisesRegex(ValueError, 'observations.jsonl line'):
                        provider.verify_journal(path)

    def test_truncated_legacy_pool_closure_belongs_to_the_outgoing_city(self):
        with TemporaryDirectory() as root:
            path = Path(root) / 'observations.jsonl'
            first = trace()
            closed = dict(first[-1], eventName='provider_session_ended', frame=first[-1]['frame'] + 64)
            truncated = '{"run":"run","eventName":"provider_session_ended","poolEpoch":"other-pool",'
            current = [dict(row, poolEpoch='new-pool') for row in trace()]
            for closing_rows in ([], [closed]):
                with self.subTest(valid_close=bool(closing_rows)):
                    prior = '\n'.join([*map(json.dumps, first + closing_rows), truncated])
                    path.write_text(prior, encoding='utf-8')
                    with self.assertRaisesRegex(ValueError, 'observations.jsonl line'):
                        provider.verify_journal(path)
                    path.write_text('\n'.join([prior, *map(json.dumps, current)]), encoding='utf-8')
                    self.assertEqual('passed', provider.verify_journal(path)['status'])

    def test_two_single_rider_sessions_cannot_be_combined(self):
        first = trace()[:5]; second = copy.deepcopy(first)
        for row in second:
            row['poolEpoch'] = 'other-pool'
            row['citizen'] = 'other-' + row['citizen']
            row['bike'] = 'other-' + row['bike']
        self.assertEqual('incomplete', provider.verify(first+second)['status'])

    def test_nonfinite_and_boolean_distances_fail(self):
        for value in (float('nan'), float('inf'), True):
            rows = trace(); rows[3]['distance'] = value
            self.assertEqual('failed', provider.verify(rows)['status'])

    def test_empty_native_trip_metadata_fails(self):
        rows = trace()
        for row in rows:
            row['target'], row['currentPurpose'] = '0:0', ''
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_disappearing_bike_alone_does_not_prove_home_completion(self):
        rows = trace()
        for row in rows:
            row['location'] = '0:0'
        self.assertEqual('incomplete', provider.verify(rows)['status'])


class MultipleStationEvidenceTests(unittest.TestCase):
    def test_independent_station_pools_replay_together(self):
        first = trace(); second = copy.deepcopy(trace())
        for row in first:
            row['sourceStation'] = 'station:1'
        for row in second:
            row.update(poolEpoch='pool-two', pickup='station:2', sourceStation='station:2',
                       citizen='other-' + row['citizen'], bike='other-' + row['bike'])
        verdict = provider.verify(first + second)
        self.assertEqual('passed', verdict['status'])
        self.assertEqual(2, verdict['pools'])

    def test_one_citizen_cannot_have_two_station_loans(self):
        first = trace()[:4]; second = copy.deepcopy(first)
        for row in second:
            row.update(poolEpoch='pool-two', pickup='station:2', bike='other-' + row['bike'])
        self.assertEqual('failed', provider.verify(first + second)['status'])

    def test_one_bike_cannot_belong_to_two_station_accounts(self):
        first = trace(); second = copy.deepcopy(first)
        for row in second:
            row.update(poolEpoch='pool-two', pickup='station:2', citizen='other-' + row['citizen'])
        self.assertEqual('failed', provider.verify(sorted(first + second, key=lambda row: row['frame']))['status'])

    def test_pool_cannot_silently_switch_source_station(self):
        rows = trace()
        for row in rows:
            row['sourceStation'] = 'station:1'
        rows[-1]['sourceStation'] = 'station:2'
        self.assertEqual('failed', provider.verify(rows)['status'])


class ChangedTripEvidenceTests(unittest.TestCase):
    def test_changed_trip_is_rejected_by_default(self):
        rows = trace(); rows[2]['currentPurpose'] = 'None'
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_changed_trip_may_be_excluded_without_discarding_inventory(self):
        rows = trace(); rows[2]['currentPurpose'] = 'None'
        verdict = provider.verify(rows, exclude_changed_trips=True)
        self.assertEqual('incomplete', verdict['status'])
        self.assertEqual(1, verdict['riders'])
        self.assertEqual(1, verdict['excludedChangedTrips'])

    def test_excluding_changed_trip_does_not_hide_stock_error(self):
        rows = trace(); rows[2]['currentPurpose'] = 'None'; rows[2]['available'] = 20
        self.assertEqual('failed', provider.verify(rows, exclude_changed_trips=True)['status'])


def circulation_trace():
    rows = trace()
    first, second = rows[1:5], rows[5:9]
    for row in rows:
        row['sourceStation'] = 'station:1'
        row['parkingLane'] = 'source-lane:1'
    first[-1].update(eventName='provider_available', bikeExists=True, parked=True, driver=False,
                     stillAssigned=False, idle=1, stored=19, parkingLane='return-lane:1')
    for row in second:
        row.update(bike='a:2', pickup='other-parking:1', reusedFrom='a', previousCitizen='a:1',
                   parkingLane='return-lane:1')
    second[-1].update(eventName='provider_available', bikeExists=True, parked=True, driver=False,
                      stillAssigned=False, idle=1, stored=19)
    collected = dict(second[-1], eventName='provider_collected', frame=600,
                     parkingLane='source-lane:1', gameTime='2027-01-10 03:00')
    rows.append(collected)
    return rows


class CirculationEvidenceTests(unittest.TestCase):
    def test_native_building_capacity_above_100_is_supported(self):
        rows = trace()
        for row in rows:
            row['capacity'] = 452
            row['available'] += 432
        self.assertEqual('passed', provider.verify(rows)['status'])

    def test_same_returned_bike_is_borrowed_elsewhere_and_collected_overnight(self):
        result = provider.verify(circulation_trace(), require_reuse=True, require_collection=True)
        self.assertEqual('passed', result['status'])
        self.assertEqual(1, result['reusedRiders'])
        self.assertEqual(1, result['overnightCollections'])

    def test_new_bike_cannot_be_claimed_as_reused(self):
        rows = circulation_trace(); rows[5]['bike'] = 'fresh:2'
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_in_use_bike_cannot_be_collected(self):
        rows = circulation_trace(); rows.pop(-2)
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_collection_outside_overnight_window_is_rejected(self):
        rows = circulation_trace(); rows[-1]['gameTime'] = '2027-01-10 12:00'
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_reusing_bike_does_not_restore_virtual_stock_too(self):
        rows = circulation_trace(); rows[4]['stored'] = 20
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_return_does_not_prove_local_reborrowing(self):
        rows = circulation_trace()[:5]
        self.assertEqual('incomplete', provider.verify(rows, require_reuse=True)['status'])


    def test_collection_must_move_a_bike_from_elsewhere(self):
        rows = circulation_trace(); rows[-2]['parkingLane'] = 'source-lane:1'
        self.assertEqual('failed', provider.verify(rows)['status'])

    def test_declined_offer_does_not_change_last_physical_rider(self):
        rows = circulation_trace()
        rejected = dict(rows[8], frame=384)
        repeat = [dict(r, caseId='c', citizen='a:1', frame=448+i*64, reusedFrom='b')
                  for i, r in enumerate(rows[5:8])]
        result = provider.verify(rows[:6]+[rejected]+repeat, require_reuse=True)
        self.assertEqual(0, result['reusedRiders'])


    def test_initial_physical_stock_needs_no_citizen_owner(self):
        rows = [dict(schema=1, run='seed', poolEpoch='pool', frame=0,
                     eventName='provider_started', caseId='', capacity=452,
                     available=452, stored=452, idle=0, offered=0, rented=0, returning=0)]
        for i in range(452):
            rows.append(dict(schema=1, run='seed', poolEpoch='pool', frame=64,
                             eventName='provider_stocked', caseId='stock-'+str(i),
                             citizen='0:0', bike=str(i+1)+':1', pickup='station:1',
                             parkingLane='source-lane:1', capacity=452, available=452,
                             stored=451-i, idle=i+1, offered=0, rented=0, returning=0,
                             bikeExists=True, parked=True, driver=False, stillAssigned=False,
                             explicitPathRequests=0, itineraryControlled=False))
        result = provider.verify(rows)
        self.assertEqual('incomplete', result['status'])
        self.assertEqual(452, result['stockedBikes'])
