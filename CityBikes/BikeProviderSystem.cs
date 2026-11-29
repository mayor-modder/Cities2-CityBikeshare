using System;
using System.Collections.Generic;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Creatures;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using PersonalCar = Game.Vehicles.PersonalCar;
using Resident = Game.Creatures.Resident;
using ConnectionLane = Game.Net.ConnectionLane;
using Transform = Game.Objects.Transform;
using Unspawned = Game.Objects.Unspawned;

namespace Bikeshareprototype;

// Finite saved fleets; native routing decides whether a nearby pedestrian uses an offer.
public partial class BikeshareProbeSystem
{
    private EntityQuery _providerPedestrians;
    private EntityQuery _allParkedVehicles;
    private EntityQuery _sourceParkingLanes;
    private readonly Dictionary<Entity, ProviderStation> _stations = new Dictionary<Entity, ProviderStation>();
    private readonly ProviderFleetBook _fleets = new ProviderFleetBook();
    private readonly Dictionary<string, ProviderLease> _providerLeases = new Dictionary<string, ProviderLease>();
    private readonly ProviderOfferHistory<Entity> _offerHistory = new ProviderOfferHistory<Entity>();
    private readonly ProviderOfferBudget<Entity> _offerBudget = new ProviderOfferBudget<Entity>();
    private bool _providerOfferBudgetLimited;
    private double _providerOfferMilliseconds;
    private readonly Dictionary<Entity, int> _parkingOccupancy = new Dictionary<Entity, int>();
    private readonly Dictionary<int2, List<Tuple<ProviderStation, ProviderPickup>>> _pickupGrid = new Dictionary<int2, List<Tuple<ProviderStation, ProviderPickup>>>();
    private uint _lastProviderFrame;
    private uint _lastProviderStatus;
    private uint _lastStationRefresh;
    private int _providerCursor;
    private readonly ProviderSearchBudget _offerWork=new ProviderSearchBudget();
    private readonly SpatialCandidateIndex<ProviderLease> _returnedGrid=new SpatialCandidateIndex<ProviderLease>(250);
    private long _providerScanTicks;
    private int _providerScanSamples,_providerActorCount,_providerParkedCount;
    private double _providerScanMaxMs;
    private string? _providerCaptureRun;
    private uint _providerCaptureRevision;


    private void InitializeProviderQuery()
    {
        _sourceParkingLanes = GetEntityQuery(ComponentType.ReadOnly<Game.Net.ParkingLane>(), ComponentType.ReadOnly<PrefabRef>(),
            ComponentType.ReadOnly<Curve>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Game.Tools.Temp>());
        _allParkedVehicles = GetEntityQuery(ComponentType.ReadOnly<ParkedCar>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Game.Tools.Temp>());
        // Native group followers do not run ResidentAISystem.FindNewPath; they follow their leader.
        // Only independent route owners can evaluate an individual bike offer. Existing leases
        // remain observed separately, including rentals whose rider later joins a group.
        _providerPedestrians = GetEntityQuery(ComponentType.ReadOnly<Resident>(), ComponentType.ReadOnly<HumanCurrentLane>(),
            ComponentType.ReadOnly<Target>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PathOwner>(),
            ComponentType.Exclude<GroupMember>(), ComponentType.Exclude<CurrentVehicle>(), ComponentType.Exclude<Unspawned>(),
            ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Game.Tools.Temp>());
    }
    private void ResetProviderSession(uint frame)
    {
        foreach (var station in _stations.Values)
            ProviderEvent("provider_session_ended", null, frame, "Session accounts ended on city load.", station);
        _providerLeases.Clear(); _offerHistory.Clear(); _stations.Clear(); _fleets.Clear();_returnedLeaseBuffer.Clear();
        _parkingOccupancy.Clear(); _pickupGrid.Clear();_returnedGrid.Clear(250);_stationReturns.Clear();_offerWork.Reset();
        _providerScanTicks=0;_providerScanSamples=_providerActorCount=_providerParkedCount=0;_providerScanMaxMs=0;_returnScanTicks=0;_returnScanSamples=0;_returnScanMaxMs=0;_returnFullChecks=0;_returnFullChecksTotal=0;_returnLeasesTotal=0;
        _restoreOwnership = false; _legacyScanPending = true; _legacyStations.Clear(); _unresolvedLegacyBuildings.Clear();
        _lastProviderFrame = _lastProviderStatus = _lastStationRefresh = 0; _providerCursor = 0;
    }
    private void TickProvider(uint frame)
    {
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{TickProviderCore(frame);}
        finally
        {
            var elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-started;
            _providerScanTicks+=elapsed;_providerScanSamples++;
            _providerScanMaxMs=Math.Max(_providerScanMaxMs,elapsed*1000.0/System.Diagnostics.Stopwatch.Frequency);
        }
    }
    private void TickProviderCore(uint frame)
    {
        _offerWork.Reset();
        foreach (var lease in new List<ProviderLease>(_providerLeases.Values)) ObserveProviderLease(lease, frame);
        // Display/reuse location follows parked custody even when new lending is disabled.
        RebuildReturnedGrid();
        // Returns and delivery still need a fresh physical count when new lending is disabled.
        _parkingOccupancy.Clear();
        using (var parked = _allParkedVehicles.ToComponentDataArray<ParkedCar>(Allocator.Temp))
        {
            _providerParkedCount=parked.Length;
            foreach (var car in parked)
            { _parkingOccupancy.TryGetValue(car.m_Lane, out var count); _parkingOccupancy[car.m_Lane] = count + 1; }
        }
        // Saved accounts need readiness restored even when the user disables new offers.
        if (_lastStationRefresh == 0 || frame - _lastStationRefresh >= 1024)
        { RefreshStations(frame); _lastStationRefresh = frame; }
        _offerBudget.Reset(); _providerOfferBudgetLimited=false; _providerOfferMilliseconds=0;
        if (_journal.Configuration.providerEnabled)
        {
            RebuildPickupGrid();
            using var actors = _providerPedestrians.ToEntityArray(Allocator.Temp);
            _providerActorCount=actors.Length;
            // Budget only new-offer work, excluding inventory observation and grid construction.
            _offerBudget.Reset();
            for (var checkedActors = 0; checkedActors < actors.Length && _offerWork.CanContinue && _offerBudget.TryActor() && _offerWork.TryActor(); checkedActors++)
            {
                _providerCursor %= actors.Length;
                var actor = actors[_providerCursor++];
                TryProviderOffer(actor, frame);
            }
            _providerOfferBudgetLimited=!_offerBudget.CanContinue;
            _providerOfferMilliseconds=_offerBudget.ElapsedMilliseconds;
        }
        if (frame - _lastProviderStatus >= 2048)
        {
            _lastProviderStatus = frame;
            var status = new System.Text.StringBuilder("PROVIDER: finite saved fleets; enabled=" + _journal.Configuration.providerEnabled);
            foreach (var station in _stations.Values)
                status.Append($"\n{station.Prefab} source={ProbeJournal.Key(station.Building)}, capacity={station.Inventory.Capacity}, available={station.Inventory.Available}, offered={station.Inventory.Offered}, rented={station.Inventory.Rented}, cleanup={station.Inventory.Returning}, held={station.Inventory.Held}, ready={station.Ready}");
            _journal.Status(status.ToString());
            _offerHistory.RemoveWhere(actor => !Live(actor) || !EntityManager.HasComponent<Resident>(actor));
        }
    }
    private Entity BikeshareProvider(Entity lane)
    {
        var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
        for (var depth = 0; depth < 12 && Live(lane); depth++)
        {
            if (TryResolveProviderPrefab(lane,out var prefab) &&
                BikeshareStationPrefabSystem.IsBikeshare(prefab.name))
                return lane;
            if (!EntityManager.HasComponent<Owner>(lane)) break;
            lane = EntityManager.GetComponentData<Owner>(lane).m_Owner;
        }
        return Entity.Null;
    }
    private void RefreshStations(uint frame)
    {
        DiscoverLegacyStations();
        var grouped = new Dictionary<Entity, List<ProviderPickup>>();
        using (var lanes = _garages.ToEntityArray(Allocator.Temp))
            foreach (var lane in lanes)
            {
                var connection = EntityManager.GetComponentData<ConnectionLane>(lane);
                var garage = EntityManager.GetComponentData<GarageLane>(lane);
                var access = ConnectionLaneFlags.AllowEnter | ConnectionLaneFlags.AllowExit;
                if ((connection.m_RoadTypes & RoadTypes.Bicycle) == 0 || (connection.m_Flags & ConnectionLaneFlags.Disabled) != 0 ||
                    (connection.m_Flags & access) != access || garage.m_VehicleCapacity == 0) continue;
                AddPickup(grouped, lane, garage.m_VehicleCapacity, true);
            }
        foreach (var station in _stations.Values) { station.Ready = false; station.Pickups.Clear(); }
        var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
        foreach (var pair in grouped)
        {
            if (!_stations.TryGetValue(pair.Key, out var station))
            {
                if(!TryResolveProviderPrefab(pair.Key,out var prefab))continue;
                var capacity = StationParking(pair.Key).IndoorCapacity;
                if (capacity < 1 || capacity > 65535) continue;
                station = new ProviderStation { Building = pair.Key,
                    Prefab = prefab.name,
                    Fleet = OpenStationFleet(pair.Key, capacity) };
                station.LegacyQuarantined = _legacyStations.Contains(pair.Key)||_unresolvedLegacyBuildings.Contains(pair.Key);
                _stations.Add(pair.Key, station);
                ServiceEvent("fleet_created", null, null, $"Registered {station.Fleet.Epoch}; initial allocation={station.Inventory.FleetSize}");
                WriteProviderLedger(station, frame, "provider_baseline");
                foreach (var pickup in pair.Value)
                    _journal.Write(new Observation { eventName = "provider_source_lane", frame = frame, poolEpoch = station.Fleet.Epoch,
                        sourceStation = ProbeJournal.Key(pair.Key), pickup = ProbeJournal.Key(pair.Key), parkingLane = ProbeJournal.Key(pickup.Lane),
                        laneCapacity = pickup.Capacity, capacity = capacity, available = station.Inventory.Available, stored = station.Inventory.Stored,
                        note = pickup.Garage ? "Garage" : "Surface bicycle parking" });
            }
            var currentCapacity = StationParking(pair.Key).IndoorCapacity;
            if (currentCapacity < 1 || currentCapacity > 65535) continue;
            if (currentCapacity != station.Inventory.Capacity)
            {
                station.Inventory.ResizeDockCapacity(currentCapacity);
                WriteProviderLedger(station, frame, "provider_ledger_checkpoint");
                ServiceEvent("dock_capacity_changed", null, null, $"Account {station.Fleet.Epoch}: docking={currentCapacity}, finite allocation={station.Inventory.FleetSize}");
            }
            station.Pickups.AddRange(pair.Value); station.Ready = true;
        }
    }
    private void AddPickup(Dictionary<Entity, List<ProviderPickup>> grouped, Entity lane, int capacity, bool garage)
    {
        var building = BikeshareProvider(lane);
        if (!Live(building) || !EntityManager.HasComponent<Transform>(building) ||
            EntityManager.HasComponent<Abandoned>(building) || EntityManager.HasComponent<Destroyed>(building)) return;
        if (!grouped.TryGetValue(building, out var pickups))
        { pickups = new List<ProviderPickup>(); grouped.Add(building, pickups); }
        pickups.Add(new ProviderPickup { Lane = lane, Capacity = capacity, Garage = garage,
            Position = VehicleUtils.CalculateTransform(EntityManager.GetComponentData<Curve>(lane), 0.5f).m_Position });
    }
    private int SourceOccupancy(Entity lane)
    {
        if (!Live(lane)) return int.MaxValue;
        _parkingOccupancy.TryGetValue(lane, out var count);
        return EntityManager.HasComponent<GarageLane>(lane) ? Math.Max(count, EntityManager.GetComponentData<GarageLane>(lane).m_VehicleCount) : count;
    }
    private void RebuildPickupGrid()
    {
        _pickupGrid.Clear();
        foreach (var station in _stations.Values)
        {
            if (!station.Ready || station.Inventory.Stored == 0 || !Live(station.Building)) continue;
            // Keep the proven garage pickup where a facility has both garage and surface lanes.
            var freeGarage = station.Pickups.Exists(p => p.Garage && SourceOccupancy(p.Lane) < p.Capacity);
            foreach (var pickup in station.Pickups)
            {
                if ((freeGarage && !pickup.Garage) || SourceOccupancy(pickup.Lane) >= pickup.Capacity) continue;
                var cell = (int2)math.floor(pickup.Position.xz / _journal.Configuration.pickupRadius);
                if (!_pickupGrid.TryGetValue(cell, out var list))
                { list = new List<Tuple<ProviderStation, ProviderPickup>>(); _pickupGrid.Add(cell, list); }
                list.Add(Tuple.Create(station, pickup));
            }
        }
    }
    private bool ClosestPickup(float3 position, out ProviderStation station, out ProviderPickup pickup)
    {
        station = null!; pickup = null!;
        var best = _journal.Configuration.pickupRadius * _journal.Configuration.pickupRadius;
        var cell = (int2)math.floor(position.xz / _journal.Configuration.pickupRadius);
        for (var dx = -1; dx <= 1; dx++)
        for (var dz = -1; dz <= 1; dz++)
        {
            if (!_pickupGrid.TryGetValue(cell + new int2(dx, dz), out var nearby)) continue;
            foreach (var candidate in nearby)
            {
                if(!_offerWork.TryPickup())return station!=null;
                if (candidate.Item1.Inventory.Stored == 0 || !Live(candidate.Item1.Building) || SourceOccupancy(candidate.Item2.Lane) >= candidate.Item2.Capacity) continue;
                var distance = math.distancesq(position, candidate.Item2.Position);
                if (distance > best) continue;
                best = distance; station = candidate.Item1; pickup = candidate.Item2;
            }
        }
        return station != null;
    }

    private bool TryProviderOffer(Entity actor, uint frame)
    {
        var resident = EntityManager.GetComponentData<Resident>(actor);
        var citizen = resident.m_Citizen;
        if ((resident.m_Flags & ResidentFlags.InVehicle) != 0 || !Live(citizen) ||
            !EntityManager.HasComponent<Citizen>(citizen) || !EntityManager.HasComponent<BicycleOwner>(citizen) ||
            !EntityManager.HasComponent<TravelPurpose>(citizen) || !EntityManager.HasComponent<HouseholdMember>(citizen) ||
            EntityManager.HasComponent<Divert>(actor)) return false;
        if (EntityManager.GetComponentData<Citizen>(citizen).GetAge() == CitizenAge.Child) return false;
        var household = EntityManager.GetComponentData<HouseholdMember>(citizen).m_Household;
        if (!Live(household) || !EntityManager.HasComponent<Household>(household)) return false;
        if (_fleets.HasBorrower(ProbeJournal.Key(citizen))) return false;
        var previous = EntityManager.GetComponentData<BicycleOwner>(citizen);
        if (Live(previous.m_Bicycle) ||
            (EntityManager.HasComponent<CarKeeper>(citizen) && EntityManager.IsComponentEnabled<CarKeeper>(citizen))) return false;
        var purpose = EntityManager.GetComponentData<TravelPurpose>(citizen).m_Purpose;
        if (purpose != Purpose.GoingHome && purpose != Purpose.GoingToWork && purpose != Purpose.GoingToSchool &&
            purpose != Purpose.Shopping && purpose != Purpose.Leisure && purpose != Purpose.Traveling) return false;
        var position = EntityManager.GetComponentData<Transform>(actor).m_Position;
        var hasStation = ClosestPickup(position, out var station, out var parking);
        var returned = ClosestReturned(position);
        if (!hasStation && returned == null) return false;
        if (returned != null && (!hasStation || math.distancesq(position, EntityManager.GetComponentData<Transform>(returned.Bike).m_Position) <
            math.distancesq(position, parking.Position)))
        {
            station = returned.Station;
            parking = new ProviderPickup { Lane = EntityManager.GetComponentData<ParkedCar>(returned.Bike).m_Lane,
                Position = EntityManager.GetComponentData<Transform>(returned.Bike).m_Position, Capacity = 1, Garage = true };
        }
        else returned = null;
        var lane = parking.Lane;
        var pickup = parking.Position;
        var destination = Property(EntityManager.GetComponentData<Target>(actor).m_Target);
        if (!Live(destination) || !EntityManager.HasComponent<Transform>(destination) ||
            math.distance(pickup, EntityManager.GetComponentData<Transform>(destination).m_Position) < _journal.Configuration.minimumRideDistance) return false;
        var owner = EntityManager.GetComponentData<PathOwner>(actor);
        if ((owner.m_State & (PathFlags.Pending | PathFlags.Failed | PathFlags.Stuck)) != 0) return false;
        var home = Home(citizen);
        if (Live(home) && EntityManager.HasComponent<Transform>(home) &&
            math.distance(pickup, EntityManager.GetComponentData<Transform>(home).m_Position) < 25) return false;
        if (!_offerHistory.CanOffer(actor,lane,destination,position.x,position.z,pickup.x,pickup.z,frame) ||
            !_offerBudget.TryBegin(lane)) return false;
        if (returned != null)
        {
            if(!OfferReturned(returned, actor, citizen, home, destination, purpose, previous, owner, frame))return false;
            _offerHistory.Record(actor,lane,destination,position.x,position.z,pickup.x,pickup.z,frame);
            return true;
        }
        if (!_fleets.TryReserve(station.Fleet, ProbeJournal.Key(citizen), out var token)) return false;
        var lease = new ProviderLease { Id = token, PlacementPending = !parking.Garage, NativeReplans = parking.Garage ? 1 : 0, Citizen = citizen, Actor = actor, Station = station,
            Provider = station.Building, PickupLane = lane, Home = home, Destination = destination, Purpose = purpose,
            PickupPosition = pickup, StartFrame = frame, PreviousOwner = previous,
            PreviousOwnerEnabled = EntityManager.IsComponentEnabled<BicycleOwner>(citizen) };
        _providerLeases.Add(token, lease);
        _offerHistory.Record(actor,lane,destination,position.x,position.z,pickup.x,pickup.z,frame);
        try
        {
            lease.Bike = CreateBicycle(citizen, lane, frame, bike => lease.Bike = bike);
            if (!parking.Garage)
            {
                // Native parking correction registers the visible bicycle in a free surface slot.
                EntityManager.RemoveComponent<Unspawned>(lease.Bike);
                EntityManager.AddComponentData(lease.Bike, new FixParkingLocation(Entity.Null, lease.Bike));
                if (!EntityManager.HasComponent<Updated>(lease.Bike)) EntityManager.AddComponent<Updated>(lease.Bike);
            }
            _parkingOccupancy[lane] = SourceOccupancy(lane) + 1;
            EntityManager.SetComponentData(citizen, new BicycleOwner { m_Bicycle = lease.Bike });
            // PersonalCarOwnerSystem reads the pair even when disabled. ResidentAI only reads enabled ownership.
            // Keep surface bikes unavailable to native routing until their corrected slot is valid.
            EntityManager.SetComponentEnabled<BicycleOwner>(citizen, parking.Garage);
            if (parking.Garage)
            {
                owner.m_State |= PathFlags.Obsolete;
                EntityManager.SetComponentData(actor, owner);
            }
            ProviderEvent("provider_offered", lease, frame, parking.Garage ? "Nearby pedestrian offered one finite-stock garage bike with one native replan." : "Surface stock reserved; routing ownership remains disabled until native parking correction completes.");
        }
        catch
        {
            // Preserve a partially allocated bike's credit until the entity is actually gone.
            if (lease.Bike == Entity.Null || !EntityManager.Exists(lease.Bike))
            { _fleets.Release(station.Fleet, token); _providerLeases.Remove(token); }
            else BeginProviderReturn(lease, frame, "Allocation failed; reclaiming only the new shared bicycle.");
            throw;
        }
        return true;
    }

    private Entity LeaseActor(ProviderLease lease)
    {
        if (Live(lease.Citizen) && EntityManager.HasComponent<CurrentTransport>(lease.Citizen))
        {
            var actor = EntityManager.GetComponentData<CurrentTransport>(lease.Citizen).m_CurrentTransport;
            if (Live(actor) && EntityManager.HasComponent<Resident>(actor) &&
                EntityManager.GetComponentData<Resident>(actor).m_Citizen == lease.Citizen) return actor;
        }
        return Live(lease.Actor) && EntityManager.HasComponent<Resident>(lease.Actor) &&
            EntityManager.GetComponentData<Resident>(lease.Actor).m_Citizen == lease.Citizen ? lease.Actor : Entity.Null;
    }

    private void ObserveProviderLease(ProviderLease lease, uint frame)
    {
        if (IsCustodyProbeHeld(lease) || lease.ServiceState != 0) return;
        if (!EntityManager.Exists(lease.Bike))
        {
            if (DistributionPolicy.RequiresPhysicalRecovery(lease.Rented,lease.ReusedFrom.Length>0)) { StrandNativeBike(lease, frame); return; }
            RestoreProviderBorrower(lease);
            _fleets.Release(lease.Station.Fleet, lease.Id);
            RemoveCustodian(lease);
            _providerLeases.Remove(lease.Id);
            ProviderEvent("provider_released", lease, frame, "Native bike entity is gone; exactly one stock credit restored.");
            return;
        }
        if (lease.Returning || !Live(lease.Bike)) return;
        var actor = LeaseActor(lease);
        if (actor != Entity.Null) lease.Actor = actor;
        if (lease.PlacementPending)
        {
            if (frame - lease.StartFrame > 2048)
            { BeginProviderReturn(lease, frame, "Surface placement timed out; reclaiming the unoffered bike."); return; }
            if (EntityManager.HasComponent<FixParkingLocation>(lease.Bike)) return;
            var validBorrower = Live(lease.Citizen) && EntityManager.HasComponent<BicycleOwner>(lease.Citizen) &&
                EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle == lease.Bike &&
                EntityManager.HasComponent<TravelPurpose>(lease.Citizen) &&
                EntityManager.GetComponentData<TravelPurpose>(lease.Citizen).m_Purpose == lease.Purpose;
            if (!validBorrower || actor == Entity.Null || !EntityManager.HasComponent<PathOwner>(actor) ||
                EntityManager.HasComponent<CurrentVehicle>(actor) || EntityManager.HasComponent<Divert>(actor) ||
                !EntityManager.HasComponent<Target>(actor) || Property(EntityManager.GetComponentData<Target>(actor).m_Target) != lease.Destination ||
                !EntityManager.HasComponent<ParkedCar>(lease.Bike))
            { BeginProviderReturn(lease, frame, "Borrower moved on before surface placement completed."); return; }
            var actual = EntityManager.GetComponentData<ParkedCar>(lease.Bike);
            if (!Live(actual.m_Lane) || BikeshareProvider(actual.m_Lane) != lease.Provider ||
                EntityManager.HasComponent<Unspawned>(lease.Bike))
            { BeginProviderReturn(lease, frame, "Native correction could not retain a legal slot at the source station."); return; }
            lease.PickupLane = actual.m_Lane;
            lease.PickupPosition = EntityManager.GetComponentData<Transform>(lease.Bike).m_Position;
            EntityManager.SetComponentEnabled<BicycleOwner>(lease.Citizen, true);
            var path = EntityManager.GetComponentData<PathOwner>(actor);
            path.m_State |= PathFlags.Obsolete;
            EntityManager.SetComponentData(actor, path);
            lease.NativeReplans = 1; lease.PlacementPending = false;
            ProviderEvent("provider_placement_ready", lease, frame, "Native surface placement completed; corrected pickup captured, ownership enabled, one native replan.");
            return;
        }
        var driving = Driving(actor, lease.Bike);
        var parked = EntityManager.HasComponent<ParkedCar>(lease.Bike);
        var building = Live(lease.Citizen) && EntityManager.HasComponent<CurrentBuilding>(lease.Citizen) ?
            EntityManager.GetComponentData<CurrentBuilding>(lease.Citizen).m_CurrentBuilding : Entity.Null;
        if (lease.Rented && !driving && parked && building != Entity.Null && building == lease.Home &&
            EntityManager.HasComponent<PersonalCar>(lease.Bike))
        {
            // Parking relocation may have cleared the keeper before home arrival was recorded.
            var keeper = EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper;
            if (keeper == lease.Citizen || keeper == Entity.Null)
            { return; } // The per-frame custody service owns all completed-rental transitions.
        }
        var paired = Live(lease.Citizen) && EntityManager.HasComponent<BicycleOwner>(lease.Citizen) &&
            EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle == lease.Bike &&
            EntityManager.HasComponent<PersonalCar>(lease.Bike) &&
            EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper == lease.Citizen;
        if (!paired)
        {
            // Reclaim only an idle bike whose keeper is still this recorded borrower.
            if (!lease.Rented && parked && EntityManager.HasComponent<PersonalCar>(lease.Bike) &&
                EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper == lease.Citizen)
                BeginProviderReturn(lease, frame, "Unused offer no longer held by its borrower.");
            return;
        }
        if (!lease.Rented && parked && (frame - lease.StartFrame > _journal.Configuration.providerOfferTimeout ||
            (actor == Entity.Null && building != Entity.Null)))
        {
            BeginProviderReturn(lease, frame, "Unused offer expired or borrower arrived without collecting it.");
            if (actor != Entity.Null && EntityManager.HasComponent<PathOwner>(actor))
            {
                var expiredPath = EntityManager.GetComponentData<PathOwner>(actor);
                expiredPath.m_State |= PathFlags.Obsolete;
                EntityManager.SetComponentData(actor, expiredPath);
                lease.NativeReplans++;
                ProviderEvent("provider_cleanup_replan", lease, frame, "Withdrawn offer removed from native route options.");
            }
            return;
        }
        var position = EntityManager.GetComponentData<Transform>(lease.Bike).m_Position;
        if (driving && !lease.Rented)
        {
            lease.Rented = true;
            lease.RideStart = position;
            lease.BoardFrame = frame;
            lease.Station.Inventory.MarkRented(lease.Id);
            ProviderEvent("provider_pickup", lease, frame, "Physical boarding observed through the citizen's native vehicle link.");
        }
        if (driving && lease.Rented && !lease.MovementObserved && frame > lease.BoardFrame && math.distance(position, lease.RideStart) >= 10)
        {
            lease.MovementObserved = true;
            ProviderEvent("provider_moving", lease, frame, "Same citizen and bicycle observed riding at least 10 meters.");
        }
        if (driving && lease.StopObserved && !lease.WasDriving)
            ProviderEvent("provider_retrieval", lease, frame, "Same reserved bicycle retrieved after an intermediate stop; vanilla departure routing.");
        lease.WasDriving = driving;
        if (lease.Rented)
        {
            if (!driving && parked && building != Entity.Null && building != lease.Home && !lease.StopObserved)
            {
                lease.StopObserved = true;
                ProviderEvent("provider_intermediate_stop", lease, frame, "Rental retained while citizen is inside an intermediate building.");
            }
            if (!driving && parked && building != Entity.Null && building == lease.Home)
                return; // Await the strict custody/dismount gate, never refund a still parked rental.
            return;
        }
        if (!parked || actor == Entity.Null) return;
        if (EntityManager.HasComponent<PathOwner>(actor))
        {
            var path = EntityManager.GetComponentData<PathOwner>(actor);
            if ((path.m_State & (PathFlags.Pending | PathFlags.Scheduled | PathFlags.Obsolete | PathFlags.DivertObsolete | PathFlags.CachedObsolete)) != 0) return;
            var includesPickup = EntityManager.HasComponent<HumanCurrentLane>(actor) &&
                EntityManager.GetComponentData<HumanCurrentLane>(actor).m_Lane == lease.PickupLane;
            if (EntityManager.HasBuffer<PathElement>(actor))
            {
                var elements = EntityManager.GetBuffer<PathElement>(actor);
                for (var i = math.max(0, path.m_ElementIndex); i < elements.Length; i++)
                    includesPickup |= elements[i].m_Target == lease.PickupLane;
            }
            if (!includesPickup)
            { BeginProviderReturn(lease, frame, "Vanilla route did not select this bike; unused offer withdrawn. Path state: " + path.m_State + "; remaining targets: " + RemainingPathTargets(actor, path)); return; }
            if (!lease.RouteAccepted)
            {
                lease.RouteAccepted = true;
                ProviderEvent("provider_route_selected", lease, frame, "Vanilla's resolved route includes the offered bicycle's parking lane.");
            }

        }
    }

    private string RemainingPathTargets(Entity actor, PathOwner path)
    {
        if (!EntityManager.HasBuffer<PathElement>(actor)) return "none";
        var elements = EntityManager.GetBuffer<PathElement>(actor);
        var targets = new List<string>();
        for (var i = math.max(0, path.m_ElementIndex); i < elements.Length && targets.Count < 16; i++)
            targets.Add(ProbeJournal.Key(elements[i].m_Target));
        return string.Join(",", targets);
    }

    private void RestoreProviderBorrower(ProviderLease lease)
    {
        if (!Live(lease.Citizen) || !EntityManager.HasComponent<BicycleOwner>(lease.Citizen) ||
            EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle != lease.Bike) return;
        EntityManager.SetComponentData(lease.Citizen, lease.PreviousOwner);
        EntityManager.SetComponentEnabled<BicycleOwner>(lease.Citizen, lease.PreviousOwnerEnabled);
    }

    private void BeginProviderReturn(ProviderLease lease, uint frame, string reason)
    {
        if (lease.ServiceState != 0 || lease.Returning || !EntityManager.HasComponent<ParkedCar>(lease.Bike)) return;
        if (!EntityManager.HasBuffer<Passenger>(lease.Bike)||EntityManager.GetBuffer<Passenger>(lease.Bike).Length!=0)return;
        if (!lease.Rented && lease.ReusedFrom.Length > 0) { ReturnDeclinedReuse(lease, frame); return; }
        RestoreProviderBorrower(lease);
        var lane = EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane;
        if (Live(lane) && !EntityManager.HasComponent<PathfindUpdated>(lane)) EntityManager.AddComponent<PathfindUpdated>(lane);
        if (!EntityManager.HasComponent<Deleted>(lease.Bike)) EntityManager.AddComponent<Deleted>(lease.Bike);
        lease.Returning = true;
        lease.Station.Inventory.MarkReturning(lease.Id);
        ProviderEvent("provider_return_pending", lease, frame, reason);
    }

    private bool TryHoldProviderRental(ProviderLease lease)
    {
        if (!_fleets.MarkHeld(lease.Station.Fleet, lease.Id)) return false;
        lease.Returning = true;
        return true;
    }

    private void RecordCustodyProviderHold(ProviderLease lease)
    {
        ProviderEvent("provider_return_pending", lease, _simulation.frameIndex,
            "Completed rental held for the collection probe; borrower freed, source credit remains unavailable.");
    }

    private void CaptureProviderBaseline(uint frame)
    {
        if (!CityBikesDiagnostics.Enabled) return;
        var revision = CityBikesDiagnostics.PreferenceRevision;
        if (_providerCaptureRun == _journal.Run && _providerCaptureRevision == revision &&
            !_journal.ObservationInterrupted) return;
        if (!_journal.ObservationRetryReady) return;

        // Start a fresh evidence run after a city load or a gap in recording.
        if (!_journal.RestartCapture()) return;

        foreach (var station in _stations.Values)
            if (!WriteProviderLedger(station, frame, "provider_baseline")) return;
        _journal.CompleteCaptureBaseline();
        _providerCaptureRun = _journal.Run;
        _providerCaptureRevision = revision;
    }

    private bool WriteProviderLedger(ProviderStation station, uint frame, string name)
    {
        if (!CityBikesDiagnostics.Enabled || !_journal.ObservationRetryReady) return false;
        var inventory = station.Inventory;
        var entries = inventory.Snapshot().Entries;
        var items = new ProviderBaselineLease[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var item = new ProviderBaselineLease
            {
                token = entry.Token, state = entry.State, citizen = entry.Customer, borrower = entry.Customer
            };
            if (_providerLeases.TryGetValue(entry.Token, out var lease))
            {
                item.citizen = ProbeJournal.Key(lease.Citizen);
                item.stationStock = lease.StationStock;
                item.bike = ProbeJournal.Key(lease.Bike);
                item.pickup = ProbeJournal.Key(lease.Provider);
                item.target = ProbeJournal.Key(lease.Destination);
                item.purpose = lease.Purpose.ToString();
                item.offerFrame = lease.StartFrame;
                item.boardFrame = lease.BoardFrame;
                if (Live(lease.Bike) && EntityManager.HasComponent<ParkedCar>(lease.Bike))
                    item.lane = ProbeJournal.Key(EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane);
            }
            items[i] = item;
        }
        return _journal.Write(new Observation
        {
            eventName = name, frame = frame, poolEpoch = station.Fleet.Epoch,
            sourceStation = ProbeJournal.Key(station.Building), capacity = inventory.Capacity,
            fleetSize = inventory.FleetSize, available = inventory.Available, stored = inventory.Stored, idle = inventory.Idle,
            offered = inventory.Offered, rented = inventory.Rented, returning = inventory.Returning, leases = items,
        });
    }

    private void ProviderEvent(string name, ProviderLease? lease, uint frame, string note, ProviderStation? station = null)
    {
        if (!CityBikesDiagnostics.Enabled) return;
        station = station ?? lease?.Station;
        var inventory = station?.Inventory;
        var bike = lease?.Bike ?? Entity.Null;
        var actor = lease == null ? Entity.Null : LeaseActor(lease);
        var driver = lease != null && Live(bike) && Driving(actor, bike);
        var target = Live(actor) && EntityManager.HasComponent<Target>(actor) ? Property(EntityManager.GetComponentData<Target>(actor).m_Target) : Entity.Null;
        var purpose = lease != null && Live(lease.Citizen) && EntityManager.HasComponent<TravelPurpose>(lease.Citizen) ?
            EntityManager.GetComponentData<TravelPurpose>(lease.Citizen).m_Purpose.ToString() : "None";
        var location = lease != null && Live(lease.Citizen) && EntityManager.HasComponent<CurrentBuilding>(lease.Citizen) ?
            EntityManager.GetComponentData<CurrentBuilding>(lease.Citizen).m_CurrentBuilding : Entity.Null;
        var parkingLane = Live(bike) && EntityManager.HasComponent<ParkedCar>(bike) ?
            EntityManager.GetComponentData<ParkedCar>(bike).m_Lane : Entity.Null;
        var position = Live(bike) && EntityManager.HasComponent<Transform>(bike) ? EntityManager.GetComponentData<Transform>(bike).m_Position : default;
        if (lease != null && (name == "provider_offered" || name == "provider_available" || name == "provider_route_selected"))
        {
            if (Live(actor))
            {
                note += "; group leader: " + (EntityManager.HasComponent<GroupMember>(actor) ?
                    ProbeJournal.Key(EntityManager.GetComponentData<GroupMember>(actor).m_Leader) : "none");
                if (EntityManager.HasComponent<Resident>(actor)) note += "; resident flags: " + EntityManager.GetComponentData<Resident>(actor).m_Flags;
                if (EntityManager.HasComponent<PathInformation>(actor))
                {
                    var information = EntityManager.GetComponentData<PathInformation>(actor);
                    note += "; selected modes: " + information.m_Methods + "; result state: " + information.m_State + "; path distance: " + information.m_Distance;
                }
            }
            if (Live(lease.Citizen))
                note += "; bicycle owner enabled: " + (EntityManager.HasComponent<BicycleOwner>(lease.Citizen) && EntityManager.IsComponentEnabled<BicycleOwner>(lease.Citizen)) +
                    "; car keeper enabled: " + (EntityManager.HasComponent<CarKeeper>(lease.Citizen) && EntityManager.IsComponentEnabled<CarKeeper>(lease.Citizen));
            if (Live(bike) && EntityManager.HasComponent<PersonalCar>(bike)) note += "; bicycle keeper: " + ProbeJournal.Key(EntityManager.GetComponentData<PersonalCar>(bike).m_Keeper);
        }
        if (name == "provider_offered" && Live(parkingLane))
        {
            var parked = EntityManager.GetComponentData<ParkedCar>(bike);
            note += " Curve position: " + parked.m_CurvePosition;
            if (EntityManager.HasComponent<Game.Net.ParkingLane>(parkingLane))
            {
                var parking = EntityManager.GetComponentData<Game.Net.ParkingLane>(parkingLane);
                note += "; surface flags: " + parking.m_Flags + "; access restriction: " + ProbeJournal.Key(parking.m_AccessRestriction);
            }
            if (EntityManager.HasComponent<ConnectionLane>(parkingLane))
            {
                var connection = EntityManager.GetComponentData<ConnectionLane>(parkingLane);
                note += "; connection flags: " + connection.m_Flags + "; road types: " + connection.m_RoadTypes;
            }
        }
        _journal.Write(new Observation { eventName = name, caseId = lease?.Id ?? "", poolEpoch = station?.Fleet.Epoch ?? "",
            frame = frame, citizen = ProbeJournal.Key(lease?.Citizen ?? Entity.Null), actor = ProbeJournal.Key(actor),
            bike = ProbeJournal.Key(bike), pickup = ProbeJournal.Key(lease?.Provider ?? station?.Building ?? Entity.Null),
            home = ProbeJournal.Key(lease?.Home ?? Entity.Null), stop = ProbeJournal.Key(lease?.Destination ?? Entity.Null), target = ProbeJournal.Key(target),
            purpose = lease?.Purpose.ToString() ?? "", currentPurpose = purpose, routingMode = "providerNative", nativeReplans = lease?.NativeReplans ?? 0,
            pathState = Live(actor) && EntityManager.HasComponent<PathOwner>(actor) ? EntityManager.GetComponentData<PathOwner>(actor).m_State.ToString() : "",
            location = ProbeJournal.Key(location), parkingLane = ProbeJournal.Key(parkingLane),
            stillAssigned = lease != null && Live(lease.Citizen) && EntityManager.HasComponent<BicycleOwner>(lease.Citizen) &&
                EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle == bike,
            driver = driver, parked = Live(bike) && EntityManager.HasComponent<ParkedCar>(bike), bikeExists = EntityManager.Exists(bike),
            distance = lease == null ? 0 : math.distance(position, name == "provider_moving" ? lease.RideStart : lease.PickupPosition),
            sourceStation = ProbeJournal.Key(station?.Building ?? Entity.Null), reusedFrom = lease?.ReusedFrom ?? "", previousCitizen = lease?.PreviousCitizen ?? "",
            gameTime = World.GetOrCreateSystemManaged<Game.Simulation.TimeSystem>().GetCurrentDateTime().ToString("yyyy-MM-dd HH:mm"),
            idle = inventory?.Idle ?? 0, stored = inventory?.Stored ?? 0,
            capacity = inventory?.Capacity ?? 0, available = inventory?.Available ?? 0, offered = inventory?.Offered ?? 0,
            rented = inventory?.Rented ?? 0, returning = inventory?.Returning ?? 0,
            ledgerState = lease == null ? -1 : inventory?.State(lease.Id) ?? -1, note = note });
    }

    private void WriteProviderReceipt(ProviderLease lease, string action, ProviderStation? destination = null)
    {
        if (!CityBikesDiagnostics.Enabled) return;
        _journal.Write(new Observation
        {
            eventName = "provider_ledger_receipt",
            frame = _simulation.frameIndex,
            caseId = lease.Id,
            poolEpoch = lease.Station.Fleet.Epoch,
            sourceStation = ProbeJournal.Key(lease.Station.Building),
            destinationEpoch = destination?.Fleet.Epoch ?? "",
            ledgerAction = action,
            bikeExists = EntityManager.Exists(lease.Bike),
            parked = Live(lease.Bike) && EntityManager.HasComponent<ParkedCar>(lease.Bike),
        });
    }
}
