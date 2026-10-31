"""Check an observed garage pickup; passing proves departure, not a complete return."""
import argparse
import json
import math
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument('trace', type=Path)
parser.add_argument('run_id')
args = parser.parse_args()
rows = [json.loads(line) for line in args.trace.read_text(encoding='utf-8-sig').splitlines() if line.strip()]
rows = [row for row in rows if row.get('runId') == args.run_id]
boarding = next((r for r in rows if r.get('actorInVehicle') and r.get('currentVehicle') == r.get('bike')), None)
assert boarding is not None, 'No observed boarding; test is incomplete'
start = tuple(boarding[k] for k in ('x', 'y', 'z'))
moved = False
for row in rows:
    if row['frame'] < boarding['frame']:
        continue
    if row.get('bikeExists') and not row.get('deleted') and row.get('currentVehicle') == row.get('bike'):
        if math.dist(start, tuple(row[k] for k in ('x', 'y', 'z'))) >= 10:
            moved = True
    if not moved and ('Disembarking' in row.get('personalCarState', '') or row.get('atHome')):
        raise AssertionError(f"Rider disembarked or reached home before riding 10m: frame {row['frame']}")
assert moved, 'No observed departure of at least 10m; test is incomplete'
print('PASS: rider and same bike departed the garage by at least 10m before disembarking')
