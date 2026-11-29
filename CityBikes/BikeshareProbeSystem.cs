using System;
using System.Collections.Generic;
using Game;
using Game.Buildings;
using Game.City;
using Game.Citizens;
using Game.Common;
using Game.Creatures;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;
using PersonalCar = Game.Vehicles.PersonalCar;
using Resident = Game.Creatures.Resident;
using ConnectionLane = Game.Net.ConnectionLane;
using Student = Game.Citizens.Student;
using Unspawned = Game.Objects.Unspawned;

namespace Bikeshareprototype;

// Shared mobility service. Historical serialized type identity is retained for existing cities.
public partial class BikeshareProbeSystem : GameSystemBase
{
    private EntityQuery _passengers;
    private EntityQuery _garages;
    private EntityQuery _vehiclePrefabs;
    private EntityQuery _shops;
    private Entity _stagedCitizen;
    private bool _stagedVisit;
    private uint _stagedFrame;
    private SimulationSystem _simulation = null!;
    private PathfindSetupSystem _pathfind = null!;
    private CityConfigurationSystem _cityConfiguration = null!;
    private PersonalCarSelectData _selector;
    private ProbeJournal _journal = null!;
    private readonly Dictionary<Entity, TrainWitness> _witnesses = new Dictionary<Entity, TrainWitness>();
    private ProbeCase? _case;
    private bool _attempted;
    private bool _faulted;
    private uint _lastFrame;
    private uint _lastStatusFrame;
    private int _retiredWitnesses;
    private int _observedExits;
    private bool _parkingSampled;
    private readonly Dictionary<string, int> _rejections = new Dictionary<string, int>();
    private string _waiting = "Waiting for a train passenger traveling to school or a shop.";

    public override int GetUpdateInterval(SystemUpdatePhase phase) => 1;

    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        base.OnGamePreload(purpose, mode);
        // Never join observations from two loaded cities, even if their entity IDs match.
        if (_case != null && _journal != null)
            _journal.Write(new Observation { caseId = _case.Id, eventName = "case_failed", frame = _lastFrame,
                citizen = ProbeJournal.Key(_case.Citizen), bike = ProbeJournal.Key(_case.Bike),
                note = "City loading interrupted the case. Runtime observations were discarded." });
        _case = null; _faulted = false; _saveMetadataRead = false; _cityBicyclePrefab=Entity.Null; _cityScootPrefab=Entity.Null;
        ResetCustodyProbe(_lastFrame);
        ResetCollectionProbe();
        ResetDistribution();
        ResetProviderSession(_lastFrame);
        ResetCustodianCleanup();
        _witnesses.Clear();
        _rejections.Clear();
        _observedExits = _retiredWitnesses = 0;
        _parkingSampled = false;
        _attempted = false;
        _stagedCitizen = Entity.Null;
        _stagedVisit = false;
        _lastFrame = _lastStatusFrame = 0;
        _journal?.DisarmForCityLoad();
    }

    protected override void OnCreate()
    {
        base.OnCreate();
        _simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
        _pathfind = World.GetOrCreateSystemManaged<PathfindSetupSystem>();
        _cityConfiguration = World.GetOrCreateSystemManaged<CityConfigurationSystem>();
        _selector = new PersonalCarSelectData(this);
        _shops = GetEntityQuery(ComponentType.ReadOnly<CommercialProperty>(), ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Transform>(), ComponentType.Exclude<Abandoned>(), ComponentType.Exclude<Destroyed>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        _vehiclePrefabs = GetEntityQuery(PersonalCarSelectData.GetEntityQueryDesc());
        _passengers = GetEntityQuery(ComponentType.ReadOnly<Resident>(), ComponentType.ReadOnly<CurrentVehicle>(),
            ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        _garages = GetEntityQuery(ComponentType.ReadOnly<GarageLane>(), ComponentType.ReadOnly<ConnectionLane>(),
            ComponentType.ReadOnly<Curve>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        _journal = new ProbeJournal();
        InitializeProviderQuery();
        InitializeCustodianCleanup();
        InitializeCustodyProbe();
    }

    protected override void OnUpdate()
    {
        if (_faulted) return;
        try
        {
            try { _journal.Reload(); }
            catch (Exception error) { Mod.Log.Warn($"Control file could not be read: {error.Message}"); }
            var frame = _simulation.frameIndex;
            if (frame < _lastFrame)
            {
                if (_case != null) Fail("Simulation frame moved backward; discard this run and rearm in the new city.", frame);
                _witnesses.Clear();
                _attempted = true;
            }
            _lastFrame = frame;
            UpdateDistributionCapture(frame);
            TickCustodyProbe(frame);
            RestoreSavedOwnership();
            CaptureProviderBaseline(frame);
            TickCustodianCleanup(frame);
            TickReturnedService(frame);
            if ((frame & 15) != 0) return;
            ReadDistribution();
            if (_journal.Configuration.providerEnabled || _providerLeases.Count > 0 || _tours.Count > 0)
            {
                if (_case != null) { _journal.Status("Finish the single-case probe before enabling the provider."); return; }
                Dependency.Complete();
                EntityManager.CompleteAllTrackedJobs();
                if (frame - _lastProviderFrame >= 64)
                {
                    _lastProviderFrame = frame;
                    TickProvider(frame);
                    TickDistributionSafely(frame);
                }
                return;
            }
            if (!CityBikesDiagnostics.DevelopmentBuild) return;
            if (!_journal.Configuration.armed && _case == null)
            {
                _attempted = false;
                _stagedCitizen = Entity.Null;
                _stagedVisit = false;
                _witnesses.Clear();
                return;
            }
            if (_attempted && _case == null) return;
            if (_case == null && _stagedCitizen != Entity.Null &&
                (!Live(_stagedCitizen) || frame - _stagedFrame > 4096))
            {
                _journal.Write(new Observation { eventName = "controlled_visit_aborted", frame = frame,
                    citizen = ProbeJournal.Key(_stagedCitizen), note = "Staged passenger disappeared or was not ready for allocation within 4096 frames; no bicycle allocated." });
                _journal.Status("FAILED: controlled visit did not produce a ready passenger. Disarm and rearm to try another passenger.");
                _stagedCitizen = Entity.Null;
                _attempted = true;
                return;
            }
            // The diagnostic probe intentionally uses synchronous ECS access, restricted to one case.
            Dependency.Complete();
            EntityManager.CompleteAllTrackedJobs();
            if (_case != null) ObserveCase(frame);
            else
            {
                if (!_parkingSampled) SampleParking(frame);
                FindPassenger(frame);
            }
            if (frame - _lastStatusFrame >= 2048 && (_case != null || !_attempted))
            {
                _lastStatusFrame = frame;
                _journal.Status(_case == null ? $"ARMED: {_waiting} Tracked train passengers: {_witnesses.Count}; observed exits: {_observedExits}. Rejections: {RejectionSummary()}." :
                    $"RUNNING: case={_case.Id}, citizen={ProbeJournal.Key(_case.Citizen)}, bike={ProbeJournal.Key(_case.Bike)}, stage={_case.Stage}. See observations.jsonl.");
            }
        }
        catch (Exception error)
        {
            _faulted = true;
            Mod.Log.Error(error, "Bikeshare probe stopped after an exception.");
            if (_case != null) Fail(error.ToString(), _simulation.frameIndex);
            else _journal.Status("ERROR: probe stopped; inspect Bikeshareprototype.log.");
        }
    }

    private bool Live(Entity entity) => entity != Entity.Null && EntityManager.Exists(entity) && !EntityManager.HasComponent<Deleted>(entity);

    private bool IsTrain(Entity vehicle)
    {
        for (var i = 0; i < 3 && Live(vehicle); i++)
        {
            if (EntityManager.HasComponent<PrefabRef>(vehicle))
            {
                var prefab = EntityManager.GetComponentData<PrefabRef>(vehicle).m_Prefab;
                if (EntityManager.HasComponent<PublicTransportVehicleData>(prefab) &&
                    EntityManager.GetComponentData<PublicTransportVehicleData>(prefab).m_TransportType == TransportType.Train)
                    return true;
            }
            if (!EntityManager.HasComponent<Controller>(vehicle)) break;
            vehicle = EntityManager.GetComponentData<Controller>(vehicle).m_Controller;
        }
        return false;
    }

    private void FindPassenger(uint frame)
    {
        using (var actors = _passengers.ToEntityArray(Allocator.Temp))
        {
            foreach (var actor in actors)
            {
                var vehicle = EntityManager.GetComponentData<CurrentVehicle>(actor).m_Vehicle;
                if (!IsTrain(vehicle)) continue;
                var citizen = EntityManager.GetComponentData<Resident>(actor).m_Citizen;
                if (!_witnesses.TryGetValue(actor, out var witness))
                {
                    if (_witnesses.Count >= 512) continue;
                    witness = new TrainWitness { Actor = actor, Citizen = citizen, Train = vehicle, FirstFrame = frame };
                    if (EntityManager.HasComponent<Target>(actor) && EntityManager.HasComponent<TravelPurpose>(citizen))
                    {
                        witness.OriginalTarget = Property(EntityManager.GetComponentData<Target>(actor).m_Target);
                        witness.OriginalPurpose = EntityManager.GetComponentData<TravelPurpose>(citizen).m_Purpose;
                        witness.TripCaptured = true;
                    }
                    _witnesses.Add(actor, witness);
                }
                witness.LastFrame = frame;
            }
        }
        foreach (var actor in new List<Entity>(_witnesses.Keys))
        {
            var witness = _witnesses[actor];
            if (!Live(actor) || !Live(witness.Citizen) || frame - witness.LastFrame > 8192)
            {
                _witnesses.Remove(actor);
                continue;
            }
            // A cached entity can survive native archetype changes after a train trip.
            // Existence alone does not make its former Resident component readable.
            if (!EntityManager.HasComponent<Resident>(actor) || !EntityManager.HasComponent<Citizen>(witness.Citizen))
            {
                _witnesses.Remove(actor);
                if (_retiredWitnesses++ < 5)
                    _journal.Write(new Observation { eventName = "passenger_witness_retired", frame = frame,
                        actor = ProbeJournal.Key(actor), citizen = ProbeJournal.Key(witness.Citizen),
                        note = "A tracked passenger/citizen no longer has its required native component; skipped without reading it." });
                continue;
            }
            var resident = EntityManager.GetComponentData<Resident>(actor);
            if (resident.m_Citizen != witness.Citizen)
            {
                _witnesses.Remove(actor);
                continue;
            }
            if (EntityManager.HasComponent<CurrentVehicle>(actor) ||
                (resident.m_Flags & ResidentFlags.InVehicle) != 0)
                continue;
            if (frame <= witness.FirstFrame) continue;
            if (!witness.ExitObserved) { witness.ExitObserved = true; _observedExits++; }
            if (TryBegin(witness, frame)) return;
        }
    }

    private Entity Property(Entity entity)
    {
        if (Live(entity) && EntityManager.HasComponent<PropertyRenter>(entity))
            return EntityManager.GetComponentData<PropertyRenter>(entity).m_Property;
        return entity;
    }

    private Entity Home(Entity citizen)
    {
        if (!EntityManager.HasComponent<HouseholdMember>(citizen)) return Entity.Null;
        var household = EntityManager.GetComponentData<HouseholdMember>(citizen).m_Household;
        if (!Live(household)) return Entity.Null;
        if (EntityManager.HasComponent<PropertyRenter>(household)) return Property(household);
        if (EntityManager.HasComponent<TouristHousehold>(household))
        {
            var hotel = EntityManager.GetComponentData<TouristHousehold>(household).m_Hotel;
            return Live(hotel) && EntityManager.HasComponent<PropertyRenter>(hotel) ? Property(hotel) : Entity.Null;
        }
        if (EntityManager.HasComponent<CommuterHousehold>(household))
            return EntityManager.GetComponentData<CommuterHousehold>(household).m_OriginalFrom;
        if (EntityManager.HasComponent<HomelessHousehold>(household))
            return EntityManager.GetComponentData<HomelessHousehold>(household).m_TempHome;
        return Entity.Null;
    }

    private Entity Provider(Entity lane)
    {
        for (var i = 0; i < 12 && Live(lane); i++)
        {
            if (EntityManager.HasComponent<Game.Routes.BicycleParking>(lane) ||
                EntityManager.HasComponent<BicycleParkingFacility>(lane)) return lane;
            if (!EntityManager.HasComponent<Owner>(lane)) break;
            lane = EntityManager.GetComponentData<Owner>(lane).m_Owner;
        }
        return Entity.Null;
    }

    private bool FindPickup(float3 position, Entity home, out Entity lane, out Entity provider, out float3 pickupPosition)
    {
        lane = provider = Entity.Null;
        pickupPosition = default;
        var best = _journal.Configuration.pickupRadius * _journal.Configuration.pickupRadius;
        using var lanes = _garages.ToEntityArray(Allocator.Temp);
        foreach (var candidate in lanes)
        {
            var connection = EntityManager.GetComponentData<ConnectionLane>(candidate);
            var garage = EntityManager.GetComponentData<GarageLane>(candidate);
            // Native public garages retain their building as AccessRestriction.
            // The entry/exit flags express public access; null restriction is not required.
            var publicAccess = ConnectionLaneFlags.AllowEnter | ConnectionLaneFlags.AllowExit;
            if ((connection.m_RoadTypes & RoadTypes.Bicycle) == 0 ||
                (connection.m_Flags & ConnectionLaneFlags.Disabled) != 0 ||
                (connection.m_Flags & publicAccess) != publicAccess ||
                garage.m_VehicleCapacity == 0 || garage.m_VehicleCount >= garage.m_VehicleCapacity) continue;
            var owner = Provider(candidate);
            if (!Live(owner) || owner == home) continue;
            var candidatePosition = VehicleUtils.CalculateTransform(EntityManager.GetComponentData<Curve>(candidate), 0.5f).m_Position;
            var distance = math.distancesq(position, candidatePosition);
            if (distance >= best) continue;
            best = distance;
            lane = candidate;
            provider = owner;
            pickupPosition = candidatePosition;
        }
        return lane != Entity.Null;
    }

    private bool TryBegin(TrainWitness witness, uint frame)
    {
        var citizen = witness.Citizen;
        var actor = witness.Actor;
        if (!EntityManager.HasComponent<BicycleOwner>(citizen) ||
            !EntityManager.HasComponent<TravelPurpose>(citizen) ||
            !EntityManager.HasComponent<HumanCurrentLane>(actor) ||
            !EntityManager.HasComponent<PathOwner>(actor) ||
            !EntityManager.HasComponent<Target>(actor) ||
            !EntityManager.HasComponent<Transform>(actor) ||
            EntityManager.HasComponent<Unspawned>(actor)) return Reject(witness, "missing_walk_components", frame,
                $"BicycleOwner={EntityManager.HasComponent<BicycleOwner>(citizen)}, TravelPurpose={EntityManager.HasComponent<TravelPurpose>(citizen)}, HumanCurrentLane={EntityManager.HasComponent<HumanCurrentLane>(actor)}, PathOwner={EntityManager.HasComponent<PathOwner>(actor)}, Target={EntityManager.HasComponent<Target>(actor)}, Transform={EntityManager.HasComponent<Transform>(actor)}, Unspawned={EntityManager.HasComponent<Unspawned>(actor)}");
        if (Live(EntityManager.GetComponentData<BicycleOwner>(citizen).m_Bicycle) ||
            (EntityManager.HasComponent<CarKeeper>(citizen) && EntityManager.IsComponentEnabled<CarKeeper>(citizen))) return Reject(witness, "already_has_vehicle", frame);
        if (EntityManager.GetComponentData<Citizen>(citizen).GetAge() == CitizenAge.Child) return Reject(witness, "child", frame);
        var purpose = EntityManager.GetComponentData<TravelPurpose>(citizen).m_Purpose;
        if (_stagedCitizen != Entity.Null && citizen != _stagedCitizen) return false;
        var nativeChoice = _journal.Configuration.routingMode != "controlled";
        var allowedPurpose = purpose == Purpose.Shopping || purpose == Purpose.GoingToSchool ||
            (nativeChoice && (purpose == Purpose.GoingHome || purpose == Purpose.GoingToWork || purpose == Purpose.Leisure));
        if (!allowedPurpose)
        {
            if (!nativeChoice && _journal.Configuration.controlledShopVisit && !_stagedVisit && purpose == Purpose.GoingHome)
                StageShopVisit(witness, frame);
            return Reject(witness, "purpose_" + purpose, frame);
        }
        var home = Home(citizen);
        var stop = Property(EntityManager.GetComponentData<Target>(actor).m_Target);
        if (!Live(home) || !EntityManager.HasComponent<Transform>(home) ||
            !(EntityManager.HasComponent<Building>(home) || EntityManager.HasComponent<Game.Objects.OutsideConnection>(home)))
            return Reject(witness, "unknown_home", frame, $"home={ProbeJournal.Key(home)}");
        if (!Live(stop) || (!nativeChoice && stop == home) || !EntityManager.HasComponent<Building>(stop) || !EntityManager.HasComponent<Transform>(stop))
            return Reject(witness, "invalid_stop", frame, $"home={ProbeJournal.Key(home)}, stop={ProbeJournal.Key(stop)}");
        if (nativeChoice && (!witness.TripCaptured || witness.OriginalTarget != stop || witness.OriginalPurpose != purpose))
            return Reject(witness, "trip_changed_since_train_witness", frame);
        // Require a real school or commercial building, not just an arbitrary trip label.
        if (purpose == Purpose.GoingToSchool && !EntityManager.HasComponent<Game.Buildings.School>(stop)) return Reject(witness, "stop_not_school", frame);
        if (purpose == Purpose.Shopping && !EntityManager.HasComponent<CommercialProperty>(stop)) return Reject(witness, "stop_not_shop", frame);
        var position = EntityManager.GetComponentData<Transform>(actor).m_Position;
        if (math.distance(position, EntityManager.GetComponentData<Transform>(home).m_Position) < 25) return Reject(witness, "near_home", frame);
        if (!FindPickup(position, home, out var lane, out var provider, out var pickupPosition))
        {
            _waiting = "A passenger exited, but no free public bicycle garage lane was found within pickupRadius. Place a bicycle parking building beside the station.";
            return Reject(witness, "no_pickup_lane", frame);
        }
        if (math.distance(pickupPosition, EntityManager.GetComponentData<Transform>(stop).m_Position) < _journal.Configuration.minimumRideDistance)
            return Reject(witness, "stop_too_close", frame);
        var pathState = EntityManager.GetComponentData<PathOwner>(actor).m_State;
        if ((pathState & (PathFlags.Pending | (nativeChoice ? PathFlags.Failed | PathFlags.Stuck : 0))) != 0)
            return Reject(witness, "path_not_ready", frame);
        if (nativeChoice && EntityManager.HasComponent<Divert>(actor)) return Reject(witness, "active_diversion", frame);

        _case = new ProbeCase { Citizen = citizen, Actor = actor, Train = witness.Train, Pickup = provider,
            PickupLane = lane, Home = home, Stop = stop, StopPurpose = purpose, StartFrame = frame, PickupPosition = pickupPosition,
            WitnessTarget = witness.OriginalTarget, WitnessPurpose = witness.OriginalPurpose, WitnessTripCaptured = witness.TripCaptured,
            RoutingMode = _journal.Configuration.routingMode,
            ItineraryControlled = _stagedVisit && _stagedCitizen == citizen };
        _attempted = true;
        Emit("train_observed", witness.FirstFrame);
        Emit("train_exited", frame);
        _case.Bike = CreateBicycle(citizen, lane, frame);
        EntityManager.SetComponentData(citizen, new BicycleOwner { m_Bicycle = _case.Bike });
        EntityManager.SetComponentEnabled<BicycleOwner>(citizen, true);
        Emit("lease_assigned", frame, note: "One bicycle allocated at a public parking facility away from the household home.");
        BeginRouting(actor, frame);
        _witnesses.Clear();
        _journal.Status($"RUNNING: citizen={ProbeJournal.Key(citizen)}, bicycle={ProbeJournal.Key(_case.Bike)}. Waiting for physical pickup.");
        return true;
    }

    private bool OperatingShop(Entity building)
    {
        if (!EntityManager.HasBuffer<Renter>(building)) return false;
        foreach (var entry in EntityManager.GetBuffer<Renter>(building))
        {
            var renter = entry.m_Renter;
            if (Live(renter) && EntityManager.HasComponent<Game.Companies.ServiceAvailable>(renter) &&
                EntityManager.GetComponentData<Game.Companies.ServiceAvailable>(renter).m_ServiceAvailable > 0)
                return true;
        }
        return false;
    }

    private void StageShopVisit(TrainWitness witness, uint frame)
    {
        var citizen = witness.Citizen;
        var actor = witness.Actor;
        if (EntityManager.GetComponentData<Citizen>(citizen).GetAge() != CitizenAge.Adult ||
            !EntityManager.HasBuffer<TripNeeded>(citizen) || EntityManager.HasComponent<Divert>(actor)) return;
        var home = Home(citizen);
        if (!Live(home) || !EntityManager.HasComponent<Transform>(home)) return;
        var position = EntityManager.GetComponentData<Transform>(actor).m_Position;
        if (!FindPickup(position, home, out _, out _, out var pickupPosition)) return;
        if ((EntityManager.GetComponentData<PathOwner>(actor).m_State & PathFlags.Pending) != 0) return;
        var stop = Entity.Null;
        var best = 2500f;
        using var shops = _shops.ToEntityArray(Allocator.Temp);
        foreach (var shop in shops)
        {
            if (shop == home || !OperatingShop(shop)) continue;
            var shopPosition = EntityManager.GetComponentData<Transform>(shop).m_Position;
            var distance = math.distance(pickupPosition, shopPosition);
            if (distance < _journal.Configuration.minimumRideDistance || distance >= best) continue;
            if (!FindPickup(shopPosition, home, out _, out _, out var parkingPosition) || math.distance(parkingPosition, shopPosition) > 100) continue;
            best = distance;
            stop = shop;
        }
        if (stop == Entity.Null) { Reject(witness, "no_controlled_shop_with_parking", frame); return; }
        // Native SetTarget uses this event to update purpose, destination, and path state.
        // Native TripResetSystem also queues the original homeward trip after the visit.
        var originalTarget = EntityManager.GetComponentData<Target>(actor).m_Target;
        var reset = EntityManager.CreateEntity(typeof(Game.Common.Event), typeof(ResetTrip));
        EntityManager.SetComponentData(reset, new ResetTrip { m_Creature = actor, m_Target = stop,
            m_TravelPurpose = Purpose.Shopping, m_NextPurpose = Purpose.GoingHome, m_NextTarget = originalTarget });
        _stagedCitizen = citizen;
        _stagedVisit = true;
        _stagedFrame = frame;
        _journal.Write(new Observation { eventName = "controlled_shop_visit_requested", frame = frame,
            citizen = ProbeJournal.Key(citizen), actor = ProbeJournal.Key(actor), train = ProbeJournal.Key(witness.Train),
            stop = ProbeJournal.Key(stop), home = ProbeJournal.Key(home),
            note = "Controlled mechanics test: native ResetTrip requests a shop visit before the existing homeward destination. No arrival or movement is fabricated." });
    }

    // Count each rejection reason once per witnessed passenger, not once per polling tick.
    private bool Reject(TrainWitness witness, string reason, uint frame, string detail = "")
    {
        if (!witness.Rejections.Add(reason)) return false;
        _rejections.TryGetValue(reason, out var count);
        _rejections[reason] = ++count;
        if (count <= 3)
            _journal.Write(new Observation { eventName = "candidate_rejected", frame = frame,
                citizen = ProbeJournal.Key(witness.Citizen), actor = ProbeJournal.Key(witness.Actor),
                train = ProbeJournal.Key(witness.Train), note = reason + ": " + detail });
        return false;
    }

    private string RejectionSummary()
    {
        var entries = new List<string>();
        foreach (var entry in _rejections) entries.Add(entry.Key + "=" + entry.Value);
        return string.Join(", ", entries);
    }

    private void SampleParking(uint frame)
    {
        _parkingSampled = true;
        var count = 0;
        using var lanes = _garages.ToEntityArray(Allocator.Temp);
        foreach (var lane in lanes)
        {
            var connection = EntityManager.GetComponentData<ConnectionLane>(lane);
            if ((connection.m_RoadTypes & RoadTypes.Bicycle) == 0) continue;
            var provider = Provider(lane);
            if (!Live(provider)) continue;
            var garage = EntityManager.GetComponentData<GarageLane>(lane);
            if (count++ < 20)
                _journal.Write(new Observation { eventName = "pickup_lane_diagnostic", frame = frame,
                    pickup = ProbeJournal.Key(provider), parkingLane = ProbeJournal.Key(lane),
                    note = $"flags={connection.m_Flags}, restriction={ProbeJournal.Key(connection.m_AccessRestriction)}, occupied={garage.m_VehicleCount}, capacity={garage.m_VehicleCapacity}" });
        }
        _journal.Write(new Observation { eventName = "pickup_lane_summary", frame = frame,
            note = $"Found {count} bicycle garage lanes with a bicycle parking provider; sampled at most 20." });
    }

    private Entity _cityBicyclePrefab,_cityScootPrefab;
    private Entity CityBicyclePrefab()=>SharedRentalPrefab(false);
    private Entity SharedRentalPrefab(bool scooter)
    {
        var cached=scooter?_cityScootPrefab:_cityBicyclePrefab;
        if(Live(cached))return cached;
        var prefabs=World.GetOrCreateSystemManaged<PrefabSystem>();
        using var candidates=_vehiclePrefabs.ToEntityArray(Allocator.Temp);
        foreach(var entity in candidates)
        {
            var source=prefabs.GetPrefab<PrefabBase>(entity);
            if(source==null||!source.isBuiltin)continue;
            var wanted=scooter?"ElectricScooter01":"Bicycle03";
            if(!string.Equals(source.name,wanted,StringComparison.Ordinal))continue;
            if(!EntityManager.HasComponent<MovingObjectData>(entity)||!EntityManager.HasComponent<CarData>(entity))continue;
            if(scooter)_cityScootPrefab=entity;else _cityBicyclePrefab=entity;
            Mod.Log.Info("City Bikes selected native rental model: "+source.name);return entity;
        }
        return Entity.Null;
    }
    private void NameSharedRental(Entity bike)
    {
        if(!Live(bike)||!EntityManager.HasComponent<PrefabRef>(bike))return;
        var prefab=EntityManager.GetComponentData<PrefabRef>(bike).m_Prefab;
        var source=World.GetOrCreateSystemManaged<PrefabSystem>().GetPrefab<PrefabBase>(prefab);
        if(source==null)return;
        var name=source.name=="ElectricScooter01"?"City Scoot":"City Bike";
        World.GetOrCreateSystemManaged<Game.UI.NameSystem>().SetCustomName(bike,name);
    }
    internal IEnumerable<Entity> SharedBikeEntities
    {
        get
        {
            foreach(var lease in _providerLeases.Values)
            {
                if(!Live(lease.Bike)||!EntityManager.HasComponent<PersonalCar>(lease.Bike))continue;
                var keeper=EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper;
                if((keeper==lease.Citizen||keeper==lease.Custodian)&&Live(keeper)&&
                    EntityManager.HasComponent<BicycleOwner>(keeper)&&EntityManager.GetComponentData<BicycleOwner>(keeper).m_Bicycle==lease.Bike)
                    yield return lease.Bike;
            }
        }
    }
    private Entity CreateBicycle(Entity citizen, Entity lane, uint frame, Action<Entity>? onAllocated = null)
    {
        var random = new Unity.Mathematics.Random(math.max(1u, frame ^ (uint)citizen.Index));
        var prefab=SharedRentalPrefab(random.NextBool());
        if(!Live(prefab))throw new InvalidOperationException("Requested native rental model is unavailable; shared rentals will not substitute another model.");
        // Same stopped archetype and fields used by native PersonalCarSelectData.CreateVehicle.
        var archetype = EntityManager.GetComponentData<MovingObjectData>(prefab).m_StoppedArchetype;
        using var allocated = new NativeArray<Entity>(1, Allocator.Temp);
        EntityManager.CreateEntity(archetype, allocated);
        var bicycle = allocated[0];
        onAllocated?.Invoke(bicycle);
        if (_case != null) _case.Bike = bicycle; // Preserve the entity identity in exception evidence.
        EntityManager.SetComponentData(bicycle, new PrefabRef(prefab));
        NameSharedRental(bicycle);
        EntityManager.SetComponentData(bicycle, VehicleUtils.CalculateTransform(EntityManager.GetComponentData<Curve>(lane), 0.5f));
        EntityManager.SetComponentData(bicycle, new PersonalCar(citizen, 0));
        EntityManager.SetComponentData(bicycle, new PseudoRandomSeed(ref random));
        EntityManager.SetComponentData(bicycle, new ParkedCar(lane, 0.5f));
        if (!EntityManager.HasComponent<Unspawned>(bicycle)) EntityManager.AddComponent<Unspawned>(bicycle);
        if (!EntityManager.HasComponent<PathfindUpdated>(lane)) EntityManager.AddComponent<PathfindUpdated>(lane);
        return bicycle;
    }

    private void RequestBikePath(Entity actor, uint frame)
    {
        var probe = _case!;
        if (!EntityManager.HasComponent<ParkedCar>(probe.Bike)) return;
        var parked = EntityManager.GetComponentData<ParkedCar>(probe.Bike);
        var bikePrefab = EntityManager.GetComponentData<PrefabRef>(probe.Bike).m_Prefab;
        var actorPrefab = EntityManager.GetComponentData<PrefabRef>(actor).m_Prefab;
        var geometry = EntityManager.GetComponentData<ObjectGeometryData>(bikePrefab);
        var creature = EntityManager.GetComponentData<CreatureData>(actorPrefab);
        var parameters = new PathfindParameters {
            m_MaxSpeed = new float2(EntityManager.GetComponentData<CarData>(bikePrefab).m_MaxSpeed, 277.77777f),
            m_WalkSpeed = EntityManager.GetComponentData<HumanData>(actorPrefab).m_WalkSpeed,
            m_Weights = new PathfindWeights(1, 1, 1, 1),
            m_Methods = PathMethod.Pedestrian | PathMethod.Bicycle | PathMethod.BicycleParking,
            m_ParkingTarget = parked.m_Lane, m_ParkingDelta = parked.m_CurvePosition,
            m_ParkingSize = VehicleUtils.GetParkingSize(geometry, out _),
            m_IgnoredRules = VehicleUtils.GetIgnoredPathfindRulesBicycleDefaults(),
            m_MaxCost = CitizenBehaviorSystem.kMaxPathfindCost,
            m_Authorization1 = probe.Home,
            m_PathfindFlags = PathfindFlags.ParkingReset
        };
        if (EntityManager.HasComponent<Student>(probe.Citizen))
            parameters.m_Authorization2 = Property(EntityManager.GetComponentData<Student>(probe.Citizen).m_School);
        var origin = new SetupQueueTarget { m_Type = SetupTargetType.CurrentLocation, m_Methods = PathMethod.Pedestrian };
        var destination = new SetupQueueTarget { m_Type = SetupTargetType.CurrentLocation,
            m_Methods = PathMethod.Pedestrian, m_Entity = EntityManager.GetComponentData<Target>(actor).m_Target,
            m_ActivityMask = creature.m_SupportedActivities };
        // Match native bicycle arrival at home, including homes with no public rack.
        if (Property(destination.m_Entity) == probe.Home)
        {
            destination.m_Methods |= PathMethod.Bicycle;
            destination.m_RoadTypes |= RoadTypes.Bicycle;
        }
        var currentLane = EntityManager.GetComponentData<HumanCurrentLane>(actor);
        var pathOwner = EntityManager.GetComponentData<PathOwner>(actor);
        var queue = _pathfind.GetQueue(this, 64).AsParallelWriter();
        CreatureUtils.SetupPathfind(ref currentLane, ref pathOwner, queue, new SetupQueueItem(actor, parameters, origin, destination));
        EntityManager.SetComponentData(actor, currentLane);
        EntityManager.SetComponentData(actor, pathOwner);
        _pathfind.AddQueueWriter(default);
        probe.ExplicitPathRequests++;
        Emit("native_path_requested", frame, note: "Controlled bicycle/walking query preserves the citizen's existing destination and purpose.");
    }

    private bool Assigned(ProbeCase probe) => Live(probe.Bike) && Live(probe.Citizen) &&
        EntityManager.HasComponent<BicycleOwner>(probe.Citizen) && EntityManager.IsComponentEnabled<BicycleOwner>(probe.Citizen) &&
        EntityManager.GetComponentData<BicycleOwner>(probe.Citizen).m_Bicycle == probe.Bike &&
        EntityManager.HasComponent<PersonalCar>(probe.Bike) &&
        EntityManager.GetComponentData<PersonalCar>(probe.Bike).m_Keeper == probe.Citizen;

    private Entity Actor(ProbeCase probe)
    {
        if (!EntityManager.HasComponent<CurrentTransport>(probe.Citizen)) return Entity.Null;
        var actor = EntityManager.GetComponentData<CurrentTransport>(probe.Citizen).m_CurrentTransport;
        return Live(actor) && EntityManager.HasComponent<Resident>(actor) &&
            EntityManager.GetComponentData<Resident>(actor).m_Citizen == probe.Citizen ? actor : Entity.Null;
    }

    private bool Driving(Entity actor, Entity bicycle) => Live(actor) && EntityManager.HasComponent<CurrentVehicle>(actor) &&
        EntityManager.GetComponentData<CurrentVehicle>(actor).m_Vehicle == bicycle &&
        (EntityManager.GetComponentData<CurrentVehicle>(actor).m_Flags & CreatureVehicleFlags.Driver) != 0 &&
        !EntityManager.HasComponent<ParkedCar>(bicycle);

    private void ObserveCase(uint frame)
    {
        var probe = _case!;
        if (probe.RoutingMode != "controlled") { ObserveNativePickup(frame); return; }
        if (frame - probe.StartFrame > _journal.Configuration.timeoutFrames) { Fail("Case timed out before all physical observations.", frame); return; }
        if (!Assigned(probe)) { Fail("Citizen or bicycle disappeared, was deleted, or lost its paired keeper assignment.", frame); return; }
        var actor = Actor(probe);
        if (actor != Entity.Null) probe.Actor = actor;
        var driving = Driving(actor, probe.Bike);
        var bicyclePosition = EntityManager.GetComponentData<Transform>(probe.Bike).m_Position;
        if (probe.Stage == 0 && driving)
        {
            var distance = math.distance(bicyclePosition, probe.PickupPosition);
            Emit("pickup_observed", frame, distance);
            if (distance > 15) { Fail("First observed bicycle boarding was farther than 15 meters from the provider.", frame); return; }
            probe.FirstRidePosition = bicyclePosition;
            probe.BoardFrame = frame;
            probe.Stage = 1;
        }
        else if (probe.Stage == 1 && driving && frame > probe.BoardFrame && math.distance(bicyclePosition, probe.FirstRidePosition) >= 10)
        {
            Emit("bike_moving", frame, math.distance(bicyclePosition, probe.FirstRidePosition));
            probe.Stage = 2;
        }
        else if (probe.Stage == 2 && AtStop(probe) && EntityManager.HasComponent<ParkedCar>(probe.Bike) && !driving)
        {
            var stopDistance = math.distance(bicyclePosition, EntityManager.GetComponentData<Transform>(probe.Stop).m_Position);
            if (stopDistance > 100) { Fail("The bicycle parked more than 100 meters from the school/shop; this does not prove cycling to the stop.", frame); return; }
            probe.StopParkingLane = EntityManager.GetComponentData<ParkedCar>(probe.Bike).m_Lane;
            if (!Live(probe.StopParkingLane)) { Fail("The stopped bicycle has no valid parking lane.", frame); return; }
            probe.StopParkedPosition = bicyclePosition;
            Emit("stop_observed", frame);
            probe.StopFrame = frame;
            probe.Stage = 3;
        }
        else if (probe.Stage == 3 && frame > probe.StopFrame && AtStop(probe) && EntityManager.HasComponent<ParkedCar>(probe.Bike) && !driving)
        {
            if (!SameStopParking(probe)) { Fail("The bicycle moved to different parking while its rider was stopped.", frame); return; }
            Emit("stop_held", frame);
            probe.Stage = 4;
        }
        else if (probe.Stage == 4)
        {
            if (EntityManager.HasComponent<ParkedCar>(probe.Bike) && !SameStopParking(probe))
            { Fail("The bicycle changed parking before its rider retrieved it.", frame); return; }
            if (driving)
            {
                var distance = math.distance(bicyclePosition, probe.StopParkedPosition);
                Emit("retrieval_observed", frame, distance);
                if (distance > 15) { Fail("Retrieval was not observed near the school/shop parking point.", frame); return; }
                probe.SecondRidePosition = bicyclePosition;
                probe.BoardFrame = frame;
                probe.Stage = 5;
            }
            else if (actor != Entity.Null && !AtStop(probe) && !probe.RetrievalPathRequested &&
                     EntityManager.HasComponent<HumanCurrentLane>(actor) && EntityManager.HasComponent<Target>(actor) &&
                     EntityManager.HasComponent<PathOwner>(actor) &&
                     (EntityManager.GetComponentData<PathOwner>(actor).m_State & PathFlags.Pending) == 0)
            {
                RequestBikePath(actor, frame);
                probe.RetrievalPathRequested = true;
            }
        }
        else if (probe.Stage == 5 && driving && frame > probe.BoardFrame && math.distance(bicyclePosition, probe.SecondRidePosition) >= 10)
        {
            Emit("retrieved_bike_moving", frame, math.distance(bicyclePosition, probe.SecondRidePosition));
            _journal.Status($"OBSERVATIONS COMPLETE: case={probe.Id}, citizen={ProbeJournal.Key(probe.Citizen)}, bike={ProbeJournal.Key(probe.Bike)}. Run verify_evidence.py against observations.jsonl. Synthetic tests are not gameplay proof.");
            _case = null;
        }
        if (actor != Entity.Null && EntityManager.HasComponent<PathOwner>(actor) &&
            (EntityManager.GetComponentData<PathOwner>(actor).m_State & PathFlags.Failed) != 0 && _case != null)
            Fail("The native pathfinder failed; inspect the pickup lane, school/shop parking, and bicycle network.", frame);
    }

    private bool AtStop(ProbeCase probe) => EntityManager.HasComponent<CurrentBuilding>(probe.Citizen) &&
        EntityManager.GetComponentData<CurrentBuilding>(probe.Citizen).m_CurrentBuilding == probe.Stop;

    private bool SameStopParking(ProbeCase probe) =>
        EntityManager.GetComponentData<ParkedCar>(probe.Bike).m_Lane == probe.StopParkingLane &&
        math.distance(EntityManager.GetComponentData<Transform>(probe.Bike).m_Position, probe.StopParkedPosition) <= 2;

    private void Emit(string name, uint frame, float distance = 0, string note = "")
    {
        var probe = _case!;
        var actor = Actor(probe);
        var target = Live(actor) && EntityManager.HasComponent<Target>(actor) ?
            Property(EntityManager.GetComponentData<Target>(actor).m_Target) : Entity.Null;
        var currentPurpose = EntityManager.HasComponent<TravelPurpose>(probe.Citizen) ?
            EntityManager.GetComponentData<TravelPurpose>(probe.Citizen).m_Purpose.ToString() : "None";
        if (name == "train_observed" && probe.WitnessTripCaptured)
        {
            target = probe.WitnessTarget;
            currentPurpose = probe.WitnessPurpose.ToString();
        }
        var pathState = Live(actor) && EntityManager.HasComponent<PathOwner>(actor) ?
            EntityManager.GetComponentData<PathOwner>(actor).m_State.ToString() : "No actor path";
        var location = EntityManager.HasComponent<CurrentBuilding>(probe.Citizen) ?
            EntityManager.GetComponentData<CurrentBuilding>(probe.Citizen).m_CurrentBuilding : Entity.Null;
        var parked = Live(probe.Bike) && EntityManager.HasComponent<ParkedCar>(probe.Bike);
        var parkingLane = parked ? EntityManager.GetComponentData<ParkedCar>(probe.Bike).m_Lane : Entity.Null;
        var stopDistance = Live(probe.Bike) && Live(probe.Stop) && EntityManager.HasComponent<Transform>(probe.Stop) ?
            math.distance(EntityManager.GetComponentData<Transform>(probe.Bike).m_Position,
                EntityManager.GetComponentData<Transform>(probe.Stop).m_Position) : -1;
        var away = probe.Pickup != probe.Home;
        if (Live(probe.Bike) && Live(probe.Home) && EntityManager.HasComponent<Transform>(probe.Home))
            away &= math.distance(EntityManager.GetComponentData<Transform>(probe.Bike).m_Position,
                EntityManager.GetComponentData<Transform>(probe.Home).m_Position) >= 25;
        _journal.Write(new Observation { caseId = probe.Id, eventName = name, frame = frame,
            citizen = ProbeJournal.Key(probe.Citizen), actor = ProbeJournal.Key(probe.Actor), bike = ProbeJournal.Key(probe.Bike),
            train = ProbeJournal.Key(probe.Train), pickup = ProbeJournal.Key(probe.Pickup), home = ProbeJournal.Key(probe.Home),
            stop = ProbeJournal.Key(probe.Stop), location = ProbeJournal.Key(location), purpose = probe.StopPurpose.ToString(),
            routingMode = probe.RoutingMode, itineraryControlled = probe.ItineraryControlled,
            explicitPathRequests = probe.ExplicitPathRequests, nativeReplans = probe.NativeReplans,
            target = ProbeJournal.Key(target), currentPurpose = currentPurpose, pathState = pathState,
            parkingLane = ProbeJournal.Key(parkingLane), retrievalSourceLane = ProbeJournal.Key(probe.StopParkingLane), stopDistance = stopDistance,
            awayFromHome = away, driver = Driving(actor, probe.Bike), stillAssigned = Assigned(probe),
            parked = parked, distance = distance, note = note });
    }

    private void Fail(string reason, uint frame)
    {
        if (_case == null) return;
        Emit("case_failed", frame, note: reason);
        _journal.Status($"FAILED: {_case.Id}: {reason}. Set armed=false, then true to select another passenger.");
        _case = null;
        _attempted = true;
    }
}
