"""Replay one van feasibility run. Passing requires observed round-trip and cleanup.

This checks the producer's movement and optional cargo-callback observations.
It does not independently establish fleet conservation or service behavior.
Synthetic fixtures exercise the checker and are not gameplay evidence.
"""
import argparse
import json
import math
from pathlib import Path
import re


SEQUENCE = (
    'van_run_started', 'van_path_requested', 'van_path_ready', 'van_spawned',
    'van_departed', 'van_target_arrived', 'van_return_started',
    'van_path_requested', 'van_path_ready', 'van_returned',
    'van_cleanup_requested', 'van_run_completed',
)
PATH_FLAGS = frozenset(('Pending', 'Failed', 'Obsolete', 'Scheduled', 'Append',
                        'Updated', 'Stuck', 'WantsEvent', 'AddDestination', 'Debug',
                        'Divert', 'DivertObsolete', 'CachedObsolete'))


def verify(rows, collect=False):
    """Return passed, incomplete, or failed for exactly one session/run."""
    def fail(reason):
        return dict(status='failed', reason=reason)

    def finite(value):
        return type(value) in (int, float) and math.isfinite(value)

    def entity(value, nullable=False):
        return (nullable and value == '0:0') or (
            isinstance(value, str) and re.fullmatch(r'[1-9][0-9]*:[1-9][0-9]*', value) is not None)

    identity = None
    van_id = None
    previous_frame = -1
    previous_distance = 0
    requests = 0
    request_id = None
    step = 0
    count = 0
    spawn = arrival = None
    spawn_frame = cleanup_frame = None
    arrival_trip = None
    arrival_limit = separation = None
    sequence = SEQUENCE if not collect else SEQUENCE[:6] + ('van_cargo_loaded',) + SEQUENCE[6:10] + ('van_cargo_delivered',) + SEQUENCE[10:]
    returning = False
    cargo = False
    destination = None
    for row in rows:
        if not isinstance(row, dict):
            return fail('Observation must be an object.')
        name = row.get('eventName', '')
        if not isinstance(name, str) or not name.startswith('van_'):
            continue
        count += 1
        if name in ('van_run_failed', 'van_session_reset'):
            return fail('Run failed or its session was reset.')
        if name not in sequence and name != 'van_state':
            return fail('Unknown van observation.')
        if row.get('schema') != 1 or type(row.get('schema')) is not int:
            return fail('Unsupported observation schema.')
        if type(row.get('collect')) is not bool or row['collect'] != collect:
            return fail('Collection flag does not match the requested verification mode.')
        if collect:
            current_destination = row.get('destinationStation')
            if not entity(current_destination) or current_destination == row.get('sourceStation'):
                return fail('Collection requires a different real destination station.')
            if destination is None:
                destination = current_destination
            elif destination != current_destination:
                return fail('Collection destination station changed.')
        if name == 'van_cargo_loaded':
            cargo = True
        elif name == 'van_cargo_delivered':
            cargo = False
        if type(row.get('hasCargo')) is not bool or row['hasCargo'] != cargo:
            return fail('Reported cargo must change only at load and delivery callbacks.')
        current_identity = tuple(row.get(f) for f in ('session', 'runId', 'sourceStation', 'targetBike'))
        if not all(isinstance(v, str) and v for v in current_identity[:2]) or not all(entity(v) for v in current_identity[2:]):
            return fail('Missing session, run, source, or selected bicycle identity.')
        if identity is None:
            identity = current_identity
        elif current_identity != identity:
            return fail('Session, run, source station, or selected bicycle changed.')
        frame = row.get('frame')
        if type(frame) is not int or frame < previous_frame or frame < 0:
            return fail('Invalid or backwards simulation frame.')
        previous_frame = frame
        if not isinstance(row.get('stage'), str) or not row['stage']:
            return fail('Missing native probe stage.')
        for field in ('pathElements', 'pathRequests', 'forcedPositionWrites'):
            if type(row.get(field)) is not int or row[field] < 0:
                return fail('Invalid integer observation: ' + field)
        state = row.get('pathState')
        if not isinstance(state, str) or not state:
            return fail('Invalid native path flags.')
        flags = set() if state == '0' else set(state.split(', '))
        if not flags <= PATH_FLAGS:
            return fail('Unknown native path flags.')
        if flags & {'Failed', 'Stuck'}:
            return fail('Native path failed or became stuck.')
        if name in ('van_path_ready', 'van_target_arrived', 'van_returned') and flags & {
                'Pending', 'Scheduled', 'Obsolete', 'DivertObsolete', 'CachedObsolete'}:
            return fail('Unresolved or obsolete path cannot prove readiness or arrival.')
        if row['forcedPositionWrites'] != 0:
            return fail('Post-spawn position was written by the probe.')
        for field in ('x', 'y', 'z', 'tripDistance', 'arrivalDistance', 'arrivalLimit', 'initialSeparation'):
            if not finite(row.get(field)):
                return fail('Invalid finite observation: ' + field)
        distance = row['tripDistance']
        if distance < previous_distance or row['arrivalDistance'] < -1:
            return fail('Observed travel distance decreased or arrival distance is negative.')
        previous_distance = distance
        if not 0 < row['arrivalLimit'] <= 30 or row['initialSeparation'] < 30:
            return fail('Arrival radius exceeds the bounded limit or trip endpoints are too close.')
        if arrival_limit is None:
            arrival_limit, separation = row['arrivalLimit'], row['initialSeparation']
        elif (arrival_limit, separation) != (row['arrivalLimit'], row['initialSeparation']):
            return fail('Arrival limit or admitted endpoint separation changed.')
        if type(row.get('pathEndReached')) is not bool or type(row.get('vanExists')) is not bool:
            return fail('Missing path-end or entity-existence observation.')
        if not entity(row.get('van'), nullable=True) or not entity(row.get('pathRequest'), nullable=True):
            return fail('Invalid van or path-request entity identity.')
        if row['van'] != '0:0':
            if van_id is not None and van_id != row['van']:
                return fail('Van identity changed.')
            van_id = row['van']
        if name != 'van_state':
            if step >= len(sequence) or name != sequence[step]:
                return fail('Missing, repeated, or out-of-order van lifecycle observation.')
            step += 1
        elif step == 0:
            return fail('State lacks run initialization.')
        if name == 'van_return_started':
            returning = True
        target = destination if collect and returning else identity[2 if returning else 3]
        if row.get('target') != target:
            return fail('Active destination does not match the trip leg.')
        if name == 'van_path_requested':
            requests += 1
            request_id = row['pathRequest']
            if not entity(request_id):
                return fail('Path request lacks a real entity.')
            if returning and request_id != van_id:
                return fail('Return path must belong to the same van.')
        if row['pathRequests'] != requests:
            return fail('Expected exactly one path request for each leg.')
        if name == 'van_path_ready':
            if row['pathRequest'] != request_id or row['pathElements'] <= 0:
                return fail('Resolved path is empty or belongs to a different request.')
        if step >= 4:
            if row['van'] == '0:0' or (name != 'van_run_completed' and step != len(sequence) and not row['vanExists']):
                return fail('Spawned van must remain the same existing entity until cleanup.')
            if step == len(sequence) and row['vanExists']:
                return fail('Observation contradicts confirmed van deletion.')
        elif distance != 0:
            return fail('Physical travel was recorded before spawn.')
        position = tuple(row[f] for f in ('x', 'y', 'z'))
        if name == 'van_spawned':
            if not row['vanExists'] or distance != 0:
                return fail('Spawn must record an existing van before any observed travel.')
            spawn, spawn_frame = position, frame
        elif name == 'van_departed':
            if frame <= spawn_frame or distance < 10 or math.dist(position, spawn) < 10:
                return fail('Outbound departure lacks ten meters of physical movement.')
        elif name in ('van_target_arrived', 'van_returned'):
            if not row['pathEndReached'] or not 0 <= row['arrivalDistance'] <= arrival_limit:
                return fail('Arrival lacks actual path end or bounded proximity.')
            if name == 'van_target_arrived':
                if distance < 10 or math.dist(position, spawn) < 10:
                    return fail('Target arrival lacks outbound physical travel.')
                arrival, arrival_trip = position, distance
            elif distance - arrival_trip < 10 or math.dist(position, arrival) < 10:
                return fail('Return lacks ten meters of observed physical movement.')
        elif name == 'van_cleanup_requested':
            if not row['vanExists']:
                return fail('Cleanup must be requested while the van entity exists.')
            cleanup_frame = frame
        elif name == 'van_run_completed':
            if row['vanExists'] or frame <= cleanup_frame:
                return fail('Completion requires later confirmation that the van entity is gone.')
    if step != len(sequence):
        return dict(status='incomplete', observations=count, reason='Awaiting the rest of one observed van round trip and cleanup.')
    return dict(status='passed', scope='van_movement_and_reported_cargo_callbacks' if collect else 'van_movement', observations=count, session=identity[0], runId=identity[1],
                van=van_id, sourceStation=identity[2], targetBike=identity[3],
                observedDistance=previous_distance, pathRequests=requests,
                reason='Same van reached the selected bike and destination, completed the required callbacks, and was removed; fleet conservation requires separate evidence.' if collect else
                       'Same van physically reached the target, returned, and was confirmed removed; no post-spawn position writes.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('trace', type=Path)
    parser.add_argument('--collect', action='store_true', help='Require reported load and delivery callbacks; does not prove fleet conservation.')
    args = parser.parse_args()
    try:
        result = verify((json.loads(line) for line in args.trace.read_text(encoding='utf-8-sig').splitlines() if line.strip()), collect=args.collect)
    except (ValueError, TypeError, KeyError, OSError) as error:
        result = dict(status='failed', reason=str(error))
    print(json.dumps(result, indent=2))
    raise SystemExit({'passed': 0, 'incomplete': 1, 'failed': 2}[result['status']])
