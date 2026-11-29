# Autonomous pickup spike

A live test in Cities: Skylines II 1.6.2f1 passed on 20 October 2026: an existing train passenger collected and rode an offered bicycle on their original homeward trip, using vanilla route choice. The development build submitted no custom path query and changed no itinerary, path methods, cost weights, or transport restrictions.

## Mechanism

1. Observe an eligible passenger aboard a train and capture their existing destination and travel purpose.
2. After exit, provisionally assign one native bicycle at a nearby public bike parking facility using the BicycleOwner/PersonalCar keeper pair already proven by the earlier experiment.
3. Mark the previously planned route obsolete once. Native CreatureUtils.RequireNewPath and ResidentAISystem.FindNewPath then build the replacement query. Vanilla supplies citizen/household cost weights, walking, available transit/taxi options, and the assigned bicycle.
4. Observe actual boarding at the provider and subsequent bicycle movement. Do not retry a rejected offer with a forced bicycle query.

This is a bike offer implemented through a provisional native ownership assignment. It does not yet let the pathfinder select among unassigned bikes in a city fleet. A production mod must reserve a finite fleet bike safely and release that reservation if it is not used.

## Verified case

| Observation | Evidence |
| --- | --- |
| Citizen and train | Citizen `1:1`, train `2:1`; witnessed aboard at frame `41703586` |
| Original trip | `GoingHome`, destination `3:1`; captured aboard and unchanged through pickup/riding |
| Exit and bike offer | Frame `41706050`; bicycle `4:1`, provider `5:1`, away from home |
| Native replan | Exactly one Obsolete flag change at frame `41706050`; vanilla path state Updated at `41706066` |
| Physical pickup | Frame `41718034`; citizen was the assigned bicycle driver at the original parking point, distance 0 m |
| Subsequent ride | Frame `41719138`; same citizen and bicycle, 10.05 m observed movement |
| Custom path requests | Zero throughout the case |
| Controlled itinerary | False throughout the case |

The independent checker and read-only evidence review accepted the native-replan case.

```powershell
python .\verify_evidence.py .\artifacts\playtests\native-replan-1\successful-case.jsonl --autonomous-pickup
```

The native-choice verifier requires the original destination/purpose to match, a physical pickup and ride, zero custom path requests, no controlled itinerary, and exactly one route invalidation for nativeReplan mode. The earlier controlled shop-detour trace cannot satisfy these checks.

## Availability-only control

A separate offerOnly case assigned a bicycle to a train passenger without invalidating the existing route. The original home target and GoingHome purpose remained unchanged. Over 16,384 frames the trace recorded zero custom queries, zero route invalidations, an unchanged path state, and no boarding. The case timed out.

Live inspection found the offered bike still at its original provider while the passenger had progressed hundreds of metres toward the original destination.

This was a different passenger and trip, not a matched same-citizen experiment. It shows that availability alone did not trigger pickup within that window, without establishing that every citizen always needs an explicit replan or that bike supply guarantees cycling. Requesting one native replan is the demonstrated working integration point; normal route choice still governs the outcome.

## Scope and next implementation work

The result supports replacing the custom bicycle path request with a normal native replan after making a shared bike available. No Harmony patch or copied native route-building logic was needed for this proof.

It establishes one successful pickup. Arrival home, repeated autonomous choices across many citizens, autonomous same-bike retrieval after an intermediate stop, competition for a finite inventory, unused-offer release, fees, save/load and redistribution are still unverified or unimplemented. The prior controlled shop test separately established physical retention/retrieval, but those results should not be combined into a claim that the entire autonomous rental lifecycle has passed.

Implementation references are the installed game assemblies: ResidentAISystem.FindNewPath considers an existing assigned bicycle away from home; its new personal-bicycle selection is home-gated. CreatureUtils.RequireNewPath accepts Obsolete when no path is pending, failed or stuck. The official postprocessor completed with zero warnings or errors. All 515 repository tests passed, including 27 evidence-checker tests. The live trial established the gameplay observation.
