Current collection-service behavior and validation status: [City Bikes collection and distribution](DISTRIBUTION.md). The original probe instructions below describe the earlier experiments.

# Original pickup prototype

Local, throwaway C# experiment targeting the installed Cities: Skylines II 1.6.2f1 assemblies. The experiment tests whether a citizen can exit a passenger train, obtain a bicycle away from home, park at school or a shop, and retrieve and ride that exact bicycle after the stop.

## Reusable provider prototype

The current build adds City Bikes versions of the native bicycle parking buildings, each with a finite shared fleet, local reuse, persistent rentals, and van collection. Use the City Bikes mod options to configure overnight service, daytime shortage relief and Bikes per van (default 8). See [DISTRIBUTION.md](DISTRIBUTION.md) for current behavior and verification. [PROVIDER.md](PROVIDER.md) records the earlier provider experiments. The original single-passenger diagnostic modes below remain available separately. New rentals use an even random mix of the native City Bicycle and stand-up Electric Scooter, named City Bike and City Scoot. Both use the same finite station fleet and distribution service. Selecting a rental shows its current renter as Owner, its home station and rental status; returned vehicles no longer list their previous renter. Existing rentals retain their model and identity through stops and reloads. Rentals complete only after the rider finishes the home journey and the empty vehicle is stably parked in usable bicycle rack/station parking. School and shop stops keep the vehicle reserved. Shared-rental home queries require a final walking leg, preserving native mode choice and route costs; private vehicles are unaffected. Unexpected native deletion still uses finite-credit recovery, never a collection trip to a missing vehicle. New rentals use an even random mix of the native City Bicycle and stand-up Electric Scooter, named City Bike and City Scoot. Both use the same finite station fleet and distribution service. Selecting a rental shows its current renter as Owner, its home station and rental status; returned vehicles no longer list their previous renter. Existing rentals retain their model and identity through stops and reloads. Rentals complete only after the rider finishes the home journey and the empty vehicle is stably parked in usable bicycle rack/station parking. School and shop stops keep the vehicle reserved. Shared-rental home queries require a final walking leg, preserving native mode choice and route costs; private vehicles are unaffected. Unexpected native deletion still uses finite-credit recovery, never a collection trip to a missing vehicle.

## Earlier pickup verification

The prototype has compiled and completed the official CS2 post-processing pipeline. The independent evidence checker has automated positive and negative tests. A live controlled shop-detour case passed the independent checker on 20 October 2026: train exit, pickup away from home, cycling to a shop, parked retention, and retrieval/riding of the same bike. The shop itinerary and bicycle path requests were controlled. See [PLAYTEST.md](PLAYTEST.md) for observed evidence and remaining implementation work. A later native-replan case also proved physical train-to-bike pickup with an unchanged destination and purpose, one route invalidation, and zero custom path requests; see [AUTONOMOUS_PICKUP.md](AUTONOMOUS_PICKUP.md). Production readiness remains unverified.

## Scope

The experiment normally selects one real train passenger whose existing destination is a school or commercial building. For a controlled mechanics test, the optional controlledShopVisit setting can instead give one returning adult passenger a shop visit via the native ResetTrip event and queue their original homeward trip afterward. It selects a real commercial building with nearby public bike parking; the runtime trace explicitly labels the staged visit. It uses a nearby existing bicycle parking facility as a temporary provider, allocates one unlocked native bicycle, and sets the native citizen/bicycle keeper relationship. It submits a controlled walking-and-cycling path request through the game's pathfinding API, using the selected school/shop destination and purpose. Native systems perform walking, riding, parking, boarding, and the later retrieval. If necessary, a second controlled request asks the departing citizen to use their assigned bicycle.

This single-case mode tests acquisition and retention. It does not establish whole-journey train/bike route comparison, rental fees, persistence, or redistribution. The separate provider mode adds a configurable finite fleet and a cloned building. The runtime only allocates one bicycle per armed attempt and never teleports the citizen or an existing bicycle. The borrowed bike follows native lifecycle behavior after the observations finish.

## Build and local installation

Run these commands from this project directory in PowerShell:

```powershell
dotnet build .\bikeshareprototype.csproj -c Release
.\Install-Local.ps1
```

The CS2 modding toolchain must be installed. The generated template imports its user-configured Mod.props and Mod.targets. The project overrides LocalModsPath to artifacts/local-mods inside this project, so building does not install or replace files in the running game. Install-Local.ps1 refuses installation while Cities2 is running, checks the assembly name, and verifies the copied DLL hash. For an updated build, use Install-Local.ps1 -Replace while the game is closed; it preserves the previous prototype in artifacts/backups before copying the new files.

The installable output is artifacts/local-mods/bikeshareprototype. Only this output belongs in the game's Mods/bikeshareprototype folder; game assemblies are references and are not distributed. After installation, restart the game and enable or confirm the local mod in the active playset if required.

## Prepare the scenario

1. Load a disposable test copy of a city with a working passenger train service. Let the simulation run long enough for a passenger to be observed on a train and then leave it.
2. Put an unlocked bicycle parking building near the arrival station, with a free space and a reachable bicycle network. The current experiment specifically requires a public bicycle GarageLane within 250 meters of the exiting passenger. A small bicycle storage building is the preferred first test; roadside stands are not yet guaranteed to expose the required lane.
3. Provide a school or commercial destination at least 250 meters from the pickup point, with reachable bicycle parking nearby. The experiment waits for a passenger already traveling to that destination; it does not invent a school enrollment; the optional controlledShopVisit mode explicitly stages a shop visit. Eligible citizens must have no live assigned bicycle, no enabled car reservation, and a known home, rented hotel, or commuter outside origin away from the pickup point.
4. Enable or confirm the prototype in the playset. Look for its load message in Logs/Bikeshareprototype.log. Runtime control and evidence are stored under ModsSettings/BikesharePrototype in the CS2 user-data folder.
5. Arm one attempt while the test city is running:

```powershell
.\Set-ProbeArmed.ps1 -Armed $true
```

The optional controlledShopVisit switch defaults to false. Enabling it changes one selected passenger's itinerary for the controlled test; success would prove the bike mechanics, without establishing autonomous trip selection.

The control file also contains pickupRadius, minimumRideDistance, and timeoutFrames. These use meters and simulation frames. The default timeout is 524288 frames. The game polls control.json every two real seconds during simulation updates. Disarming stops candidate selection and allows rearming after a completed or failed case; it does not cancel a rental already being observed.

## Native route-choice experiment

A live nativeReplan case has passed: an unchanged homeward trip produced physical pickup and riding with zero custom path requests. See [AUTONOMOUS_PICKUP.md](AUTONOMOUS_PICKUP.md) for evidence and limits.

Set routingMode in control.json to one of:

- controlled: the original shop/school experiment with explicit bicycle path queries.
- offerOnly: make one nearby parked bicycle available through the native keeper pair; leave the existing route untouched.
- nativeReplan: make the same offer and mark the old route obsolete once. Vanilla ResidentAISystem builds its own replacement query with normal citizen/household weights and transport options. The probe never submits a query in this mode.

For either native mode, set controlledShopVisit=false. The probe accepts existing home, work, school, shopping or leisure trips; it does not change the destination or purpose. It captures both while witnessing the passenger aboard the train, checks them at the offer, and records them through pickup. The current experiment automatically makes a provisional one-bike assignment to an eligible passenger; competition between riders for a finite public fleet is still outside its scope.

Native-choice success requires an observed train exit, boarding the assigned bicycle at the provider away from home, and at least 10 m of driving, with zero explicit path requests and an unchanged trip. It ends after that pickup proof; it does not repeat the earlier shop-stop/retrieval test. A passenger who continues walking is a valid possible native choice, not evidence that every offer must become a rental. Releasing unused offers is still required for production inventory management.

Run the independent native-choice checker with:

```powershell
python .\verify_evidence.py $bikeEvidence --autonomous-pickup
```

Case metadata includes routingMode, itineraryControlled, explicitPathRequests, nativeReplans, target, currentPurpose and pathState. This checker rejects a controlled itinerary or explicit bicycle path query. For nativeReplan it requires exactly one recorded route invalidation before physical pickup; offerOnly requires none. Routing mode is captured per case, so editing control.json does not change an already running experiment.

## Read the outcome

Selection diagnostics report distinct passengers rejected by each eligibility rule, with up to three examples per rule and up to 20 bicycle garage lane samples per city load. These are diagnostic records and do not count as journey proof.

The prototype writes status.txt and observations.jsonl under ModsSettings/BikesharePrototype. The JSONL file includes run/case identifiers and full entity index/version pairs. A successful sequence must contain, in order:

1. train_observed and train_exited for the same citizen and train.
2. lease_assigned at a provider away from that citizen's home.
3. pickup_observed as the citizen drives the allocated bicycle within 15 meters of its pickup point.
4. bike_moving after at least 10 meters of observed bicycle movement.
5. stop_observed and stop_held at the intended school/shop on separate simulation frames, with the same bicycle parked within 100 meters, a stable parking lane and position, and both keeper references intact.
6. retrieval_observed within 15 meters of that recorded parking point and retrieved_bike_moving for the same citizen and bicycle, including another 10 meters of movement.

Run the independent checker against the file produced by the running game:

```powershell
$bikeEvidence = Join-Path $env:USERPROFILE 'AppData\LocalLow\Colossal Order\Cities Skylines II\ModsSettings\BikesharePrototype\observations.jsonl'
python .\verify_evidence.py $bikeEvidence
```

Exit code 0 and status passed mean a complete observed case was found. Exit code 1 means incomplete; exit code 2 means failed or invalid evidence. An OBSERVATIONS COMPLETE status from the mod is provisional until the checker accepts the recorded sequence. Tests generate synthetic observations solely to validate the checker; they are not gameplay evidence.

If the case fails or stalls, preserve observations.jsonl, status.txt, Logs/Bikeshareprototype.log, Modding.log if present, and Player.log. Check the named citizen and bicycle with Scene Explorer using their index/version pairs. Typical failure signals are no eligible passenger, no suitable public parking lane, native pathfinding failure, no first ride, loss of the keeper relationship, or no retrieval after the school/shop stop. There is no UI bundle; the localhost:9444 UI debugger is only useful for unrelated game UI errors.

The experiment stops selecting passengers after one attempt. To try another, set armed=false, allow two real seconds of running simulation for the setting to be read, then set armed=true. Loading any city abandons the active diagnostic case and writes armed=false to the control file. Arm explicitly after loading the disposable test city; observations are never joined across saves. Do not use the prototype's test city as evidence that save migration or public release readiness has been validated.

## Verification commands

From the repository root:

```powershell
python -m unittest discover -s tests -p test_bikeshare_prototype_evidence.py -v
python -m unittest discover -s tests -v
```

Runtime failures should use the cities2-mod-debugging workflow. Any public distribution should use cities2-mod-release after the actual journey has been playtested and its evidence reviewed.

Distribution preflights returned-bike loading access before reserving a pickup batch. Racks without a connected local-road loading point within the 200 m walking limit are temporarily skipped together; a failed empty pickup does not impose a receiving-station cooldown. The same road-access restrictions still apply at dispatch and collection.

Stations with an active shortage keep their dispatch capacity focused on their own refill target before helping other stations, unless committed inbound supply already covers that target. Temporary lack of rack space does not waive this priority. Existing tours keep their assigned deliveries. Distribution vehicle inspectors show service status and the delivery destination; empty depot returns are explicitly labelled Returning to depot.
