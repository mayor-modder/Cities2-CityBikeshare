"""Independently replay provider stock and verify multiple physical native rentals."""
import argparse
from collections import Counter
import json
import math
from pathlib import Path
from datetime import datetime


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
        if not name.startswith('provider_'):
            continue
        count += 1
        key = (row.get('run'), row.get('poolEpoch'))
        if not all(key) or row.get('schema') != 1:
            return fail('Missing session identity or unsupported schema.')
        if name == 'provider_started':
            if key in pools:
                return fail('Repeated pool initialization.')
            pools[key] = dict(capacity=row['capacity'], frame=-1, leases={}, sourceLane=None, sourceLanes=set(), source=row.get('sourceStation'))
        if key not in pools:
            return fail('Pool observations lack initialization.')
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
                if lease_id in leases or any((v['state'] != 'idle' and v['identity'][0] == identity[0]) or v['identity'][1] == identity[1] for v in leases.values()):
                    return fail('Duplicate borrower, bicycle, or lease.')
                if any(not value or value == '0:0' for value in identity):
                    return fail('Missing borrower, bicycle, or station identity.')
                if not row.get('target') or row['target'] == '0:0' or row.get('currentPurpose') not in purposes:
                    return fail('Missing native trip destination or purpose.')
                leases[lease_id] = dict(identity=identity, state='offered', moving=False,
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
            elif name == 'provider_moving':
                if lease['state'] != 'rented' or frame <= lease['boardFrame'] or row.get('distance', 0) < 10:
                    return fail('Riding at least 10 meters after physical pickup is required.')
                lease['moving'] = True
                rider_leases[(key, lease_id)] = identity[0]
                if lease['reused'] and lease['localReuse'] and lease['previousCitizen'] is not None and lease['previousCitizen'] != identity[0]:
                    reused_riders.add((key, lease_id))
                lease['lastRider'] = identity[0]
            elif name == 'provider_available':
                if lease['state'] not in ('offered', 'rented') or row.get('bikeExists') is not True or row.get('parked') is not True or row.get('driver') is not False or row.get('stillAssigned') is not False:
                    return fail('Only an unassigned parked bicycle may become publicly available.')
                if lease['moving']:
                    if row.get('home') in (None, '', '0:0') or row.get('location') != row['home']:
                        return fail('Completed rental lacks observed home arrival.')
                    completed_home_rides.add((key, lease_id))
                borrowers.pop((row.get('run'), identity[0]), None)
                lease['state'], lease['lane'] = 'idle', row.get('parkingLane')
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
            elif name == 'provider_released':
                borrowers.pop((row.get('run'), identity[0]), None)
                if row.get('bikeExists') is not False:
                    return fail('Credit was restored before its bicycle entity disappeared.')
                if lease['moving']:
                    released_rides.add((key, lease_id))
                    if row.get('home') not in (None, '', '0:0') and row.get('location') == row['home']:
                        completed_home_rides.add((key, lease_id))
                del leases[lease_id]
                active_bikes.pop((row.get('run'), identity[1]), None)
        expected = Counter(v['state'] for v in leases.values())
        expected['stored'] = pool['capacity'] - len(leases)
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


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('trace', type=Path)
    parser.add_argument('--circulation', action='store_true')
    parser.add_argument('--overnight', action='store_true')
    parser.add_argument('--exclude-changed-trips', action='store_true', help='Replay all inventory but exclude changed itineraries from unchanged-trip rider/completion evidence.')
    args = parser.parse_args()
    try:
        result = verify([json.loads(line) for line in args.trace.read_text(encoding='utf-8-sig').splitlines() if line.strip()], require_reuse=args.circulation, require_collection=args.overnight, exclude_changed_trips=args.exclude_changed_trips)
    except (ValueError, TypeError, KeyError, OSError) as error:
        result = dict(status='failed', reason=str(error))
    print(json.dumps(result, indent=2))
    raise SystemExit({'passed': 0, 'incomplete': 1, 'failed': 2}[result['status']])
