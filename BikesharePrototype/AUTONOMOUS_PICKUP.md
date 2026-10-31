# Autonomous pickup spike

A live test in Cities: Skylines II 1.6.2f1 passed on 20 October 2026: an existing train passenger collected and rode an offered bicycle on their original homeward trip, using vanilla route choice. The prototype submitted no custom path query and changed no itinerary, path methods, cost weights, or transport restrictions.

## Mechanism

1. Observe an eligible passenger aboard a train and capture their existing destination and travel purpose.
2. After exit, provisionally assign one native bicycle at a nearby public bike parking facility using the BicycleOwner/PersonalCar keeper pair already proven by the earlier experiment.
3. Mark the previously planned route obsolete once. Native CreatureUtils.RequireNewPath and ResidentAISystem.FindNewPath then build the replacement query. Vanilla supplies citizen/household cost weights, walking, available transit/taxi options, and the assigned bicycle.
4. Observe actual boarding at the provider and subsequent bicycle movement. Do not retry a rejected offer with a forced bicycle query.

This is a bike offer implemented through a provisional native ownership assignment. It does not yet let the pathfinder select among unassigned bikes in a city fleet. A production mod must reserve a finite fleet bike safely and release that reservation if it is not used.

## Verified case

| Observation | Evidence |
| --- | --- |
| Citizen and train | Citizen `513824:1`, train `315973:1`; witnessed aboard at frame `41703586` |
| Original trip | `GoingHome`, destination `360357:1`; captured aboard and unchanged through pickup/riding |
| Exit and bike offer | Frame `41706050`; bicycle `314840:15`, provider `336098:1`, away from home |
| Native replan | Exactly one Obsolete flag change at frame `41706050`; vanilla path state Updated at `41706066` |
| Physical pickup | Frame `41718034`; citizen was the assigned bicycle driver at the original parking point, distance 0 m |
| Subsequent ride | Frame `41719138`; same citizen and bicycle, 10.05 m observed movement |
| Custom path requests | Zero throughout the case |
| Controlled itinerary | False throughout the case |

The independent checker and read-only evidence review accepted run `2e7c421cf5004077871be56ca9187670`, case `14b841861867456d8c975ea13361e0ee`. Local records are preserved under `artifacts/playtests/native-replan-1/`, including the full observations, successful-case subset, control settings, status and mod log.

```powershell
python .\verify_evidence.py .\artifacts\playtests\native-replan-1\successful-case.jsonl --autonomous-pickup
```

The native-choice verifier requires the original destination/purpose to match, a physical pickup and ride, zero custom path requests, no controlled itinerary, and exactly one route invalidation for nativeReplan mode. The earlier controlled shop-detour trace cannot satisfy these checks.

## Availability-only control

A separate offerOnly case, `936a9cfc693746f4828f0eef7c3c7f64`, assigned bicycle `310845:57` to train passenger `514417:3` at frame `41724978` without invalidating the existing route. The original home target `653846:1` and GoingHome purpose remained unchanged. Throughout the 16384-frame observation window the trace recorded zero custom queries, zero route invalidations, no boarding, and an unchanged path state. The observation timed out at frame `41741378`; it did not pass the pickup checker.

After pausing, live inspection found the offered bike still at its original provider, while the passenger had progressed hundreds of meters away toward the destination. Records are under `artifacts/playtests/offer-only-1/`, including a case-specific trace so the successful earlier nativeReplan case cannot be mistaken for a passing control.

This was a different passenger and trip, not a matched same-citizen experiment. It shows that availability alone did not trigger pickup within that window, without establishing that every citizen always needs an explicit replan or that bike supply guarantees cycling. Requesting one native replan is the demonstrated working integration point; normal route choice still governs the outcome.

## Scope and next implementation work

The result supports replacing the custom bicycle path request with a normal native replan after making a shared bike available. No Harmony patch or copied native route-building logic was needed for this proof.

It establishes one successful pickup. Arrival home, repeated autonomous choices across many citizens, autonomous same-bike retrieval after an intermediate stop, competition for a finite inventory, unused-offer release, fees, save/load and redistribution are still unverified or unimplemented. The prior controlled shop test separately established physical retention/retrieval, but those results should not be combined into a claim that the entire autonomous rental lifecycle has passed.

Implementation references are the installed game assemblies: ResidentAISystem.FindNewPath considers an existing assigned bicycle away from home; its new personal-bicycle selection is home-gated. CreatureUtils.RequireNewPath accepts Obsolete when no path is pending, failed or stuck. The installed Game.dll SHA256 is `AAEE15C4FA41C130ABAA1183840667E4FAAE531D67E8A9FA7536618EFFA2F86A`.

The tested prototype DLL SHA256 is `2020F69A3F5496185BCED23E17D6CEBF5B1E9FC8A479AC628C86CCC7BC62C02F`. The official postprocessor completed with zero warnings/errors. All 515 repository tests passed, including 27 evidence-checker tests. Automated test fixtures validate the checker; the recorded live trace establishes the gameplay observation.
