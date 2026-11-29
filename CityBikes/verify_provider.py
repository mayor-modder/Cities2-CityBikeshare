"""Independently replay provider stock and verify multiple physical native rentals."""
import argparse
from collections import Counter
import json
import math
from pathlib import Path
from datetime import datetime

RECEIPT_STATES = {
    'delivery': (5,),
    'auto_return': (4,),
    'missing': (0, 1, 2, 3, 4),
    'missing_held': (0, 1, 2, 3),
    'orphan': (0, 1, 4),
}


def _restore_baseline(row, pool_key, borrowers, active_bikes):
    states = ('offered', 'rented', 'returning', 'idle', 'returning', 'returning')
    leases = {}
    for item in row['leases']:
        token, state = item['token'], item['state']
        if not token or token in leases or type(state) is not int or not 0 <= state < len(states):
            raise ValueError('Invalid or duplicate fleet baseline entry.')
        citizen, bike, pickup = (item[field] for field in ('citizen', 'bike', 'pickup'))
        station_stock = item.get('stationStock', False)
        if type(station_stock) is not bool or (station_stock and (state not in (4, 5) or bike != '0:0')):
            raise ValueError('Donor stock must be unmaterialized and held or loaded.')
        borrower = item.get('borrower', citizen if state <= 2 else '')
        if state <= 2:
            customer = (row['run'], borrower)
            if borrower in ('', '0:0') or customer in borrowers:
                raise ValueError('Invalid or overlapping borrower in fleet baseline.')
            borrowers[customer] = (pool_key, token)
        elif borrower:
            raise ValueError('A parked or held asset cannot hold a borrower reservation.')
        if bike not in ('', '0:0'):
            bike_key = (row['run'], bike)
            if bike_key in active_bikes:
                raise ValueError('Overlapping bicycle in fleet baseline.')
            active_bikes[bike_key] = (pool_key, token)
        leases[token] = dict(identity=(citizen, bike, pickup), state=states[state], ledgerState=state, moving=False,
                             stationStock=station_stock,
                             borrower=borrower,
                             lane=item.get('lane'), target=item.get('target'), purpose=item.get('purpose'),
                             frame=item.get('offerFrame', row['frame']), boardFrame=item.get('boardFrame', 0),
                             reused=False, localReuse=False, lastRider=None, fromBaseline=True)
    return leases


def _release_borrower(borrowers, pool_key, token, lease):
    customer = (pool_key[0], lease['borrower'])
    if borrowers.get(customer) == (pool_key, token):
        del borrowers[customer]
    lease['borrower'] = ''


def verify(rows, require_reuse=False, require_collection=False, exclude_changed_trips=False):
    pools = {}
    riders, released_rides = set(), set()
    completed_home_rides = set()
    reused_riders, collections, stocked = set(), set(), set()
    purposes = {'GoingHome', 'GoingToWork', 'GoingToSchool', 'Shopping', 'Leisure', 'Traveling'}
    count = 0
    borrowers = {}
    active_bikes = {}
    changed_trips = set()
    rider_leases = {}
    def fail(reason):
        return dict(status='failed', reason=reason)
    for row in rows:
        name = row.get('eventName', '')
        if name == 'journal_interrupted':
            return fail('This run has a gap in its recorded provider evidence.')
        if not name.startswith('provider_'):
            continue
        count += 1
        key = (row.get('run'), row.get('poolEpoch'))
        if not all(key) or row.get('schema') != 1:
            return fail('Missing session identity or unsupported schema.')
        if name in ('provider_started', 'provider_baseline'):
            if key in pools:
                return fail('Repeated pool initialization.')
            fleet_size = row['capacity']
            leases = {}
            if name == 'provider_baseline':
                fleet_size = row['fleetSize']
                if type(fleet_size) is not int or fleet_size < 0:
                    return fail('Invalid fleet size in baseline.')
                try:
                    leases = _restore_baseline(row, key, borrowers, active_bikes)
                except (KeyError, TypeError, ValueError) as error:
                    return fail('Invalid fleet baseline: ' + str(error))
            pools[key] = dict(capacity=row['capacity'], fleetSize=fleet_size, frame=-1, leases=leases,
                              sourceLane=None, sourceLanes=set(), source=row.get('sourceStation'))
        if key not in pools:
            return dict(status='incomplete', reason='Retained observations lack initialization for this pool.')
        pool = pools[key]
        if pool['source'] is not None and row.get('sourceStation') != pool['source']:
            return fail('Pool changed its source station.')
        if name == 'provider_session_ended':
            borrowers = {customer: loan for customer, loan in borrowers.items() if loan[0] != key}
            active_bikes = {bike: loan for bike, loan in active_bikes.items() if loan[0] != key}
        frame = row.get('frame')
        if type(frame) is not int or frame < pool['frame']:
            return fail('Invalid or reversed simulation frame.')
        pool['frame'] = frame
        if name == 'provider_ledger_funded':
            if pool['fleetSize'] != 0 or row.get('capacity') != pool['capacity'] or pool['leases']:
                return fail('Initial funding requires an empty, unfunded fleet.')
            pool['fleetSize'] = pool['capacity']
            continue
        if name == 'provider_ledger_receipt':
            token = row.get('caseId')
            lease = pool['leases'].get(token)
            action = row.get('ledgerAction')
            if lease is None:
                return fail('Ledger receipt refers to a missing loan.')
            if lease['ledgerState'] not in RECEIPT_STATES.get(action, ()):
                return fail('Receipt action does not match the recorded ledger state.')
            if lease.get('stationStock') and action != 'delivery':
                return fail('Donor cargo requires a delivery receipt.')
            if (action == 'orphan' and (row.get('bikeExists') is not True or row.get('parked') is not True)
                    or action != 'orphan' and row.get('bikeExists') is not False):
                return fail('Native bicycle state does not match the ledger receipt.')
            if action in ('delivery', 'auto_return', 'missing'):
                destination_key = (row['run'], row.get('destinationEpoch'))
                destination = pools.get(destination_key)
                if destination is None or destination['frame'] > frame:
                    return fail('Invalid destination for ledger receipt.')
                if lease.get('stationStock') and destination_key == key:
                    return fail('Donor stock must be delivered to another station.')
                del pool['leases'][token]
                if key != destination_key:
                    pool['fleetSize'] -= 1
                    destination['fleetSize'] += 1
                    destination['frame'] = frame
                active_bikes.pop((row['run'], lease['identity'][1]), None)
            else:
                lease['state'] = 'idle' if action == 'orphan' else 'returning'
                lease['ledgerState'] = 3 if action == 'orphan' else 4
            _release_borrower(borrowers, key, token, lease)
            continue
        if name == 'provider_ledger_checkpoint':
            fleet_size = row['fleetSize']
            if type(fleet_size) is not int or fleet_size != pool['fleetSize']:
                return fail('Fleet size changed without a funding or transfer receipt.')
            borrowers = {customer: loan for customer, loan in borrowers.items() if loan[0] != key}
            active_bikes = {bike: loan for bike, loan in active_bikes.items() if loan[0] != key}
            try:
                updated = _restore_baseline(row, key, borrowers, active_bikes)
            except (KeyError, TypeError, ValueError) as error:
                return fail('Invalid ledger checkpoint: ' + str(error))
            active_before = {token: (entry['ledgerState'], entry['identity'], entry['borrower'])
                             for token, entry in pool['leases'].items() if entry['borrower']}
            active_after = {token: (entry['ledgerState'], entry['identity'], entry['borrower'])
                            for token, entry in updated.items() if entry['borrower']}
            if active_before != active_after:
                return fail('An active loan changed without a provider observation or ledger receipt.')
            for token, previous in pool['leases'].items():
                entry = updated.get(token)
                if entry is None:
                    if (previous.get('stationStock') and previous.get('ledgerState') == 4 and
                            previous['identity'][1] == '0:0'):
                        continue
                    return fail('A parked bike or held credit disappeared without a receipt.')
                if (entry['identity'][1] != previous['identity'][1] or
                        entry['stationStock'] != previous.get('stationStock', False)):
                    return fail('A checkpoint changed a bicycle or donor-stock identity.')
                if previous.get('ledgerState') == 5 and entry['ledgerState'] != 5:
                    return fail('Cargo changed without a delivery receipt.')
            for token, entry in updated.items():
                previous = pool['leases'].get(token)
                if previous is None and (not entry['stationStock'] or entry['ledgerState'] not in (4, 5)
                                         or entry['identity'][1] != '0:0'):
                    return fail('A checkpoint introduced a bicycle without a provider observation.')
                if previous and (previous['state'], previous['identity']) == (entry['state'], entry['identity']):
                    updated[token] = dict(previous, lane=entry['lane'], ledgerState=entry['ledgerState'])
            pool.update(leases=updated, fleetSize=fleet_size, capacity=row['capacity'])
        if name == 'provider_source_lane':
            if row.get('parkingLane') in (None, '', '0:0') or type(row.get('laneCapacity')) is not int or row['laneCapacity'] <= 0:
                return fail('Invalid source parking lane metadata.')
            pool['sourceLanes'].add(row['parkingLane'])
        lease_id = row.get('caseId')
        leases = pool['leases']
        if lease_id:
            identity = (row.get('citizen'), row.get('bike'), row.get('pickup'))
            reused = row.get('reusedFrom', '')
            if name in ('provider_stocked', 'provider_offered'):
                bike_key = (row.get('run'), identity[1])
                previous_loan = active_bikes.get(bike_key)
                if previous_loan is not None and previous_loan != (key, reused):
                    return fail('One bicycle belongs to overlapping station loans.')
                active_bikes[bike_key] = (key, lease_id)
            if name == 'provider_stocked':
                if lease_id in leases or any(v['identity'][1] == identity[1] for v in leases.values()):
                    return fail('Duplicate physical stock identity.')
                if identity[0] != '0:0' or any(not x or x == '0:0' for x in identity[1:]) or row.get('bikeExists') is not True or row.get('parked') is not True or row.get('driver') is not False or row.get('stillAssigned') is not False:
                    return fail('Initial stock must be a parked physical bike without a resident owner.')
                if pool['sourceLane'] is None:
                    pool['sourceLane'] = row.get('parkingLane')
                    if not pool['sourceLanes']:
                        pool['sourceLanes'].add(pool['sourceLane'])
                if not pool['sourceLane'] or pool['sourceLane'] == '0:0' or row.get('parkingLane') not in pool['sourceLanes']:
                    return fail('Physical stock must start in the source garage.')
                leases[lease_id] = dict(identity=identity, state='idle', moving=False, frame=frame,
                                        ledgerState=3, borrower='',
                                        lane=row['parkingLane'], reused=False, lastRider=None,
                                        previousCitizen=None, localReuse=False)
                stocked.add((key, identity[1]))
            if name == 'provider_offered':
                customer = (row.get('run'), identity[0])
                if customer in borrowers:
                    return fail('Citizen has overlapping station loans.')
                borrowers[customer] = (key, lease_id)
                previous = None
                if reused:
                    previous = leases.get(reused)
                    if previous is None or previous['state'] != 'idle' or previous['identity'][1] != identity[1]:
                        return fail('Reused offer is not the same available parked bicycle.')
                    if row.get('parkingLane') != previous.get('lane'):
                        return fail('Returned bicycle moved before local reborrowing.')
                    del leases[reused]
                elif pool['sourceLane'] is None:
                    pool['sourceLane'] = row.get('parkingLane')
                    pool['sourceLanes'].add(pool['sourceLane'])
                if lease_id in leases or any(v['identity'][1] == identity[1] for v in leases.values()):
                    return fail('Duplicate bicycle or lease.')
                if any(not value or value == '0:0' for value in identity):
                    return fail('Missing borrower, bicycle, or station identity.')
                if not row.get('target') or row['target'] == '0:0' or row.get('currentPurpose') not in purposes:
                    return fail('Missing native trip destination or purpose.')
                leases[lease_id] = dict(identity=identity, state='offered', moving=False,
                                        ledgerState=0, borrower=identity[0],
                                        target=row.get('target'), purpose=row.get('currentPurpose'), frame=frame,
                                        reused=bool(previous), previousCitizen=previous.get('lastRider') if previous else None,
                                        lastRider=previous.get('lastRider') if previous else None,
                                        localReuse=previous is not None and previous.get('lane') not in pool['sourceLanes'])
            if lease_id not in leases:
                return fail('Observation refers to an unknown or released lease.')
            lease = leases[lease_id]
            if lease['identity'] != identity:
                return fail('Borrower, bike, or station identity changed.')
            if row.get('explicitPathRequests') != 0 or row.get('itineraryControlled') is not False:
                return fail('Rental used a forced path or itinerary.')
            if name in ('provider_pickup', 'provider_moving'):
                distance = row.get('distance')
                if type(distance) not in (int, float) or not math.isfinite(distance):
                    return fail('Physical distance must be a finite number.')
                if row.get('driver') is not True or row.get('stillAssigned') is not True:
                    return fail('Physical driver and bicycle assignment are required.')
                if row.get('nativeReplans') != 1:
                    return fail('Pickup did not use the single native replan.')
                if row.get('target') != lease['target'] or row.get('currentPurpose') != lease['purpose']:
                    if not exclude_changed_trips:
                        return fail('Destination or purpose changed before the observed ride.')
                    changed_trips.add((key, lease_id))
            if name == 'provider_pickup':
                if lease['state'] != 'offered' or frame <= lease['frame'] or not 0 <= row.get('distance', -1) <= 15:
                    return fail('Pickup did not follow the offer at the station.')
                lease['state'], lease['boardFrame'] = 'rented', frame
                lease['ledgerState'] = 1
            elif name == 'provider_moving':
                if lease['state'] != 'rented' or frame <= lease['boardFrame'] or row.get('distance', 0) < 10:
                    return fail('Riding at least 10 meters after physical pickup is required.')
                lease['moving'] = not lease.get('fromBaseline', False)
                if lease['moving']:
                    rider_leases[(key, lease_id)] = identity[0]
                if lease['reused'] and lease['localReuse'] and lease['previousCitizen'] is not None and lease['previousCitizen'] != identity[0]:
                    reused_riders.add((key, lease_id))
                lease['lastRider'] = identity[0]
            elif name in ('provider_available', 'provider_returned_available', 'provider_reuse_declined'):
                if lease['state'] not in ('offered', 'rented') or row.get('bikeExists') is not True or row.get('parked') is not True or row.get('driver') is not False or row.get('stillAssigned') is not False:
                    return fail('Only an unassigned parked bicycle may become publicly available.')
                if lease['moving']:
                    if row.get('home') in (None, '', '0:0') or row.get('location') != row['home']:
                        return fail('Completed rental lacks observed home arrival.')
                    completed_home_rides.add((key, lease_id))
                _release_borrower(borrowers, key, lease_id, lease)
                lease['state'], lease['lane'] = 'idle', row.get('parkingLane')
                lease['ledgerState'] = 3
                if not lease['lane'] or lease['lane'] == '0:0':
                    return fail('Returned bike lacks a physical parking lane.')
            elif name == 'provider_collected':
                if lease['state'] != 'idle' or row.get('parked') is not True or row.get('bikeExists') is not True or row.get('driver') is not False or row.get('stillAssigned') is not False:
                    return fail('Only idle unreserved bikes can be collected.')
                now = datetime.strptime(row.get('gameTime', ''), '%Y-%m-%d %H:%M')
                if not 3 <= now.hour < 5 or row.get('parkingLane') not in pool['sourceLanes'] or lease.get('lane') in pool['sourceLanes']:
                    return fail('Collection must occur overnight and return the bike to its source lane.')
                collections.add((key, lease_id, now.date()))
                lease['lane'] = row['parkingLane']
            elif name == 'provider_idle_lost':
                if lease['state'] != 'idle' or row.get('bikeExists') is not False:
                    return fail('Idle stock cannot disappear before its native entity does.')
                del leases[lease_id]
                active_bikes.pop((row.get('run'), identity[1]), None)
            elif name == 'provider_return_pending':
                if lease['state'] == 'returning':
                    return fail('Repeated return transition.')
                lease['state'] = 'returning'
                state = row.get('ledgerState', 2)
                if type(state) is not int or state not in (2, 4):
                    return fail('Unexpected pending return ledger state.')
                lease['ledgerState'] = state
                if state == 4:
                    _release_borrower(borrowers, key, lease_id, lease)
            elif name == 'provider_released':
                if lease['ledgerState'] not in (0, 1, 2):
                    return fail('Ordinary release is limited to offered, rented, or cleanup-pending bikes.')
                _release_borrower(borrowers, key, lease_id, lease)
                if row.get('bikeExists') is not False:
                    return fail('Credit was restored before its bicycle entity disappeared.')
                if lease['moving']:
                    released_rides.add((key, lease_id))
                    if row.get('home') not in (None, '', '0:0') and row.get('location') == row['home']:
                        completed_home_rides.add((key, lease_id))
                del leases[lease_id]
                active_bikes.pop((row.get('run'), identity[1]), None)
        expected = Counter(v['state'] for v in leases.values())
        expected['stored'] = pool['fleetSize'] - len(leases)
        expected['available'] = expected['stored'] + expected['idle']
        if not 1 <= pool['capacity'] <= 65535 or row.get('capacity') != pool['capacity']:
            return fail('Invalid or changed fleet capacity.')
        for field in ('available', 'offered', 'rented', 'returning') + tuple(f for f in ('idle', 'stored') if f in row):
            if type(row.get(field)) is not int or row[field] < 0 or row[field] != expected[field]:
                return fail('Stock counters disagree with replayed native leases: '+field)
    # Changed trips still undergo every identity, physical-driver, routing, and inventory check.
    # They cannot substantiate unchanged-trip pickup or completion, even if they changed after moving.
    riders = {(key, citizen) for (key, lease_id), citizen in rider_leases.items() if (key, lease_id) not in changed_trips}
    released_rides.difference_update(changed_trips)
    completed_home_rides.difference_update(changed_trips)
    reused_riders.difference_update(changed_trips)
    passed = any(sum(1 for observed_pool, _ in riders if observed_pool == key) >= 2 and
                 any(observed_pool == key for observed_pool, _ in completed_home_rides) and
                 (not require_reuse or any(k == key for k, _ in reused_riders)) and
                 (not require_collection or any(k == key for k, _, _ in collections)) for key in pools)
    return dict(status='passed' if passed else 'incomplete', observations=count,
                riders=len(riders), excludedChangedTrips=len(changed_trips), stockedBikes=len(stocked), reusedRiders=len(reused_riders), overnightCollections=len(collections), recycledRentals=len(released_rides), completedHomeRentals=len(completed_home_rides), pools=len(pools),
                reason='Multiple physical native rentals and recycled finite stock observed.' if passed else
                       'Need two distinct riders and at least one observed home arrival restoring stock in the same pool.')


def verify_journal(path, run=None, **options):
    # Select by run before checking any pool transitions. Rotation may leave only
    # the tail of older runs alongside complete evidence for the current city.
    if __package__:
        from .journal_segments import read_capture
    elif __name__ == '__main__':
        from journal_segments import read_capture
    else:
        from CityBikes.journal_segments import read_capture

    def provider_event(row):
        event = row.get('eventName', '')
        return event in ('city_loaded', 'capture_started', 'journal_interrupted') or event.startswith('provider_')

    # Older builds reused a run ID across city loads and closed each pool before
    # writing the first provider record for the next city.
    selected, rows = read_capture(path, 'run', run, include=provider_event, legacy_close='provider_session_ended')
    if selected is None:
        return dict(status='incomplete', reason='No provider run found in the retained journal.')
    result = verify(rows, **options)
    result['run'] = selected
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('trace', type=Path)
    parser.add_argument('--run', help='Provider run ID. Defaults to the latest retained provider run.')
    parser.add_argument('--circulation', action='store_true')
    parser.add_argument('--overnight', action='store_true')
    parser.add_argument('--exclude-changed-trips', action='store_true', help='Replay all inventory but exclude changed itineraries from unchanged-trip rider/completion evidence.')
    args = parser.parse_args()
    try:
        result = verify_journal(args.trace, args.run, require_reuse=args.circulation, require_collection=args.overnight, exclude_changed_trips=args.exclude_changed_trips)
    except (ValueError, TypeError, KeyError, OSError) as error:
        result = dict(status='failed', reason=str(error))
    print(json.dumps(result, indent=2))
    raise SystemExit({'passed': 0, 'incomplete': 1, 'failed': 2}[result['status']])
