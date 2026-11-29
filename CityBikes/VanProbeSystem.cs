using System;
using System.Collections.Generic;
using Game;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace Bikeshareprototype;

public enum VanProbeStage { Idle, Precomputing, Outbound, Loading, Returning, Cleaning, Completed, Failed }

// One opt-in research van at a time. Cargo mutations are delegated to the separate custody controller.
public partial class VanProbeSystem : GameSystemBase
{
    private SimulationSystem _simulation = null!;
    private PathfindSetupSystem _pathfind = null!;
    private VanProbePrefabSystem _vanPrefabs = null!;
    private PrefabSystem _prefabs = null!;
    private VanProbeJournal _journal = null!;
    private VanProbeConfiguration _run = new VanProbeConfiguration();
    private readonly HashSet<string> _attemptedRuns = new HashSet<string>(StringComparer.Ordinal);
    private Entity _van, _request, _pathRequest, _source, _bike, _prefab, _target, _destination;
    private bool _hasCargo;
    private BikeshareProbeSystem? _custody;
    private int _token;
    private uint _startFrame, _lastFrame, _lastSample, _cleanupFrame;
    private int _pathRequests;
    private bool _spawnObserved, _departed, _returnReady, _success, _faulted;
    private float3 _position, _lastPosition, _launchPosition, _targetArrivalPosition;
    private float _tripDistance, _outboundDistance, _initialSeparation;
    private static readonly HashSet<string> ForbiddenVehicleTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "PostVan", "DeliveryTruck", "GarbageTruck", "MaintenanceVehicle", "PersonalCar",
        "Taxi", "PublicTransport", "PoliceCar", "Ambulance", "Hearse", "FireEngine", "WorkVehicle", "WorkCar"
    };

    public VanProbeStage Stage { get; private set; }
    public string ActiveRunId => _run.runId;
    public string CompletedRunId { get; private set; } = "";
    public string FailedRunId { get; private set; } = "";
    public Entity Van => _van;
    public Entity SourceStation => _source;
    public Entity TargetBike => _bike;
    public uint TargetArrivalFrame { get; private set; }
    public bool HasCargo => _hasCargo;
    public Entity DestinationStation => _destination;
    public bool EmptyDriveProven { get; private set; }

    public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

    protected override void OnCreate()
    {
        base.OnCreate();
        if(!CityBikesDiagnostics.DevelopmentBuild)return;
        _simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
        _pathfind = World.GetOrCreateSystemManaged<PathfindSetupSystem>();
        _vanPrefabs = World.GetOrCreateSystemManaged<VanProbePrefabSystem>();
        _prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
        _journal = new VanProbeJournal();
    }

    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        base.OnGamePreload(purpose, mode);
        // The old world's handles must never be applied to entities in the next city.
        if (_journal != null)
        {
            try { Emit("van_session_reset", _lastFrame, "City loading discarded the session. No proof carries across cities."); }
            catch (Exception error) { Mod.Log.Warn(error.Message); }
            _journal.DisarmForCityLoad();
        }
        _van = _request = _pathRequest = _source = _bike = _prefab = _target = _destination = Entity.Null;
        _run = new VanProbeConfiguration();
        _attemptedRuns.Clear();
        Stage = VanProbeStage.Idle;
        _lastFrame = TargetArrivalFrame = 0;
        CompletedRunId = FailedRunId = "";
        _faulted = false;
        _hasCargo = false;
        EmptyDriveProven = false;
        _custody = null;
    }

    protected override void OnUpdate()
    {
        if (!CityBikesDiagnostics.DevelopmentBuild) return;
        try
        {
            var frame = _simulation.frameIndex;
            try { _journal.Reload(); }
            catch (Exception error)
            {
                if (Active) { Synchronize(); Fail(frame, "Control unreadable or invalid: " + error.Message); }
                else _journal.Status("DISARMED: invalid or unreadable control.");
            }
            if (frame < _lastFrame)
            {
                // Do not attempt cleanup through stale entity indices after an unexpected world reset.
                _van = _request = Entity.Null;
                Stage = VanProbeStage.Failed;
                _journal.DisarmForCityLoad();
                return;
            }
            _lastFrame = frame;
            if (_faulted) return;
            if (!Active && Stage != VanProbeStage.Cleaning)
            {
                var next = _journal.Configuration;
                if (!next.enabled || _attemptedRuns.Contains(next.runId)) return;
                Synchronize();
                Begin(next, frame);
                return;
            }
            Synchronize();
            if (Stage == VanProbeStage.Cleaning) { ObserveCleanup(frame); return; }
            if (!_journal.Configuration.enabled || _journal.Configuration.runId != _run.runId)
            { Fail(frame, "The active run was disabled or its runId changed."); return; }
            if (frame - _startFrame > _run.timeoutFrames)
            { Fail(frame, "Bounded simulation-frame timeout."); return; }
            if (!IsStation(_source))
            { Fail(frame, "The selected bikeshare source is no longer a usable station."); return; }
            if (!_run.routeOnly && (Stage == VanProbeStage.Precomputing || Stage == VanProbeStage.Outbound) && !IsParkedBike(_bike))
            { Fail(frame, "The selected parked bike disappeared or began moving."); return; }
            if (Stage == VanProbeStage.Precomputing) ObserveInitialPath(frame);
            else if (Stage == VanProbeStage.Loading) ObserveLoading(frame);
            else ObserveVan(frame);
        }
        catch (Exception error)
        {
            Mod.Log.Error(error, "Empty van probe stopped.");
            try
            {
                Synchronize();
                if (Active) Fail(_simulation.frameIndex, error.GetType().Name + ": " + error.Message);
                else MarkOwnedEntitiesDeleted();
            }
            catch (Exception cleanupError) { Mod.Log.Error(cleanupError, "Van probe cleanup needs inspection."); }
            _faulted = Stage != VanProbeStage.Cleaning;
        }
    }

    private bool Active => Stage == VanProbeStage.Precomputing || Stage == VanProbeStage.Outbound ||
        Stage == VanProbeStage.Returning || Stage == VanProbeStage.Loading;

    private void Synchronize()
    {
        Dependency.Complete();
        EntityManager.CompleteAllTrackedJobs();
    }

    private bool ProbeExists(Entity entity) => entity != Entity.Null && EntityManager.Exists(entity);
    private bool Live(Entity entity) => ProbeExists(entity) && !EntityManager.HasComponent<Deleted>(entity);

    private bool IsStation(Entity entity)
    {
        if (!Live(entity) || !EntityManager.HasComponent<Game.Buildings.Building>(entity) ||
            !EntityManager.HasComponent<Transform>(entity) || !EntityManager.HasComponent<PrefabRef>(entity) ||
            EntityManager.HasComponent<Game.Buildings.Abandoned>(entity) ||
            EntityManager.HasComponent<Game.Common.Destroyed>(entity)) return false;
        return BikeshareStationPrefabSystem.IsBikeshare(
            _prefabs.GetPrefab<PrefabBase>(EntityManager.GetComponentData<PrefabRef>(entity)).name);
    }

    private bool IsParkedBike(Entity entity) => Live(entity) && EntityManager.HasComponent<Bicycle>(entity) &&
        EntityManager.HasComponent<ParkedCar>(entity) && EntityManager.HasComponent<Transform>(entity);

    private void Begin(VanProbeConfiguration configuration, uint frame)
    {
        _attemptedRuns.Add(configuration.runId);
        if (ProbeExists(_van) || ProbeExists(_request))
        {
            // Keep both handles after cleanup timeout; never orphan a live probe by starting another run.
            MarkOwnedEntitiesDeleted();
            _journal.Status("BLOCKED: previous probe entities still exist. Inspect cleanup or reload the disposable test city.");
            return;
        }
        if (_hasCargo)
        {
            _journal.Status("BLOCKED: unresolved cargo from the previous failed run remains unavailable. Reload the disposable test city.");
            return;
        }
        _run = configuration;
        _token = Guid.NewGuid().GetHashCode();
        _startFrame = _lastSample = frame;
        _van = _request = _pathRequest = Entity.Null;
        _pathRequests = 0;
        _tripDistance = _outboundDistance = _initialSeparation = 0;
        _position = _lastPosition = _launchPosition = _targetArrivalPosition = default;
        _spawnObserved = _departed = _returnReady = _success = _hasCargo = false;
        _custody = null;
        _destination = Entity.Null;
        TargetArrivalFrame = 0;
        Stage = VanProbeStage.Precomputing;
        if (!_run.TryValidate(out var reason) ||
            !VanProbeConfiguration.TryEntity(_run.sourceStation, out _source) ||
            (!_run.routeOnly && !VanProbeConfiguration.TryEntity(_run.targetBike, out _bike)))
        { Fail(frame, "Invalid run configuration: " + reason); return; }
        _target = _bike;
        _destination = _source;
        if ((_run.collect || _run.routeOnly) && !VanProbeConfiguration.TryEntity(_run.destinationStation, out _destination))
        { Fail(frame, "Invalid collection destination."); return; }
        if (!_vanPrefabs.TryGetReadyPrefab(out _prefab))
        { Fail(frame, "The isolated generic van prefab is not initialized."); return; }
        if (_run.routeOnly)
        {
            if (!IsStation(_source) || !IsStation(_destination))
            { Fail(frame, "Route diagnostic requires two existing bikeshare stations."); return; }
            _target = _destination;
            Emit("van_run_started", frame, "Route-only diagnostic; no vehicle, bicycle, or inventory mutation.");
            CreateInitialRequest(frame, _destination);
            return;
        }
        if (!IsStation(_source) || !IsParkedBike(_bike))
        { Fail(frame, "Select an existing bikeshare station and a currently parked bicycle."); return; }
        _initialSeparation = math.distance(EntityManager.GetComponentData<Transform>(_source).m_Position,
            EntityManager.GetComponentData<Transform>(_bike).m_Position);
        if (!math.isfinite(_initialSeparation) || _initialSeparation < 30)
        { Fail(frame, "Source and target must be at least 30 meters apart for a nontrivial driving proof."); return; }
        if (_run.collect)
        {
            if (!IsStation(_destination)) { Fail(frame, "Collection destination is not an existing bikeshare station."); return; }
            _custody = World.GetOrCreateSystemManaged<BikeshareProbeSystem>();
            if (!_custody.CanStartCollectionProbe(_bike, _source, _destination, out var custodyReason))
            { Fail(frame, "Collection admission rejected: " + custodyReason); return; }
        }
        Emit("van_run_started", frame, _run.collect ? "One-bike collection probe; custody callbacks enforce inventory transitions." :
            "Empty van only. No bicycle or fleet mutation.");
        CreateInitialRequest(frame, _bike);
    }

    private void CreateInitialRequest(uint frame, Entity target)
    {
        _request = EntityManager.CreateEntity(typeof(VanProbePathRequest), typeof(PathOwner), typeof(PathInformation));
        EntityManager.SetComponentData(_request, new VanProbePathRequest { SessionToken = _token });
        EntityManager.SetComponentData(_request, new PathOwner(PathFlags.Pending));
        EntityManager.AddBuffer<PathElement>(_request);
        _pathRequest = _request;
        QueuePath(_request, _source, target, frame);
    }

    private PathfindParameters Parameters()
    {
        var car = EntityManager.GetComponentData<CarData>(_prefab);
        return new PathfindParameters
        {
            m_MaxSpeed = car.m_MaxSpeed,
            m_WalkSpeed = 5.555556f,
            m_Weights = new PathfindWeights(1, 1, 1, 1),
            // Road-only curbside endpoints deliberately exclude bicycle garages and cargo-loading behavior.
            m_Methods = PathMethod.Road,
            m_IgnoredRules = VehicleUtils.GetIgnoredPathfindRules(car)
        };
    }

    private void QueuePath(Entity owner, Entity originEntity, Entity destinationEntity, uint frame)
    {
        var origin = new SetupQueueTarget { m_Type = SetupTargetType.CurrentLocation, m_Methods = PathMethod.Road,
            m_RoadTypes = RoadTypes.Car, m_Entity = originEntity,
            m_Value2 = originEntity == _source ? _run.radius : 0 };
        var destination = new SetupQueueTarget { m_Type = SetupTargetType.CurrentLocation, m_Methods = PathMethod.Road,
            m_RoadTypes = RoadTypes.Car, m_Entity = destinationEntity, m_Value2 = _run.radius };
        var queue = _pathfind.GetQueue(this, 64).AsParallelWriter();
        if (owner == _van)
        {
            var lane = EntityManager.GetComponentData<CarCurrentLane>(_van);
            var pathOwner = EntityManager.GetComponentData<PathOwner>(_van);
            var target = EntityManager.GetComponentData<Target>(_van);
            VehicleUtils.SetTarget(ref pathOwner, ref target, destinationEntity);
            VehicleUtils.ClearEndOfPath(ref lane, EntityManager.GetBuffer<CarNavigationLane>(_van));
            VehicleUtils.SetupPathfind(ref lane, ref pathOwner, queue,
                new SetupQueueItem(owner, Parameters(), origin, destination));
            EntityManager.SetComponentData(_van, lane);
            EntityManager.SetComponentData(_van, pathOwner);
            EntityManager.SetComponentData(_van, target);
        }
        else queue.Enqueue(new SetupQueueItem(owner, Parameters(), origin, destination));
        _pathfind.AddQueueWriter(default);
        _pathRequests++;
        Emit("van_path_requested", frame, owner == _van ? "Return path from actual current lane." : "Outbound path before spawn.");
    }

    private void ObserveInitialPath(uint frame)
    {
        if (!OwnRequest()) { Fail(frame, "Initial path request disappeared."); return; }
        var owner = EntityManager.GetComponentData<PathOwner>(_request);
        if (VehicleUtils.PathfindFailed(owner)) { Fail(frame, "No usable road route from this station to the target."); return; }
        if ((owner.m_State & PathFlags.Pending) != 0) return;
        var path = EntityManager.GetBuffer<PathElement>(_request);
        if ((owner.m_State & PathFlags.Updated) == 0 || path.Length == 0)
        { Fail(frame, "Initial path completed without a usable updated route."); return; }
        Emit("van_path_ready", frame, "Native road path ready; vehicle has not yet been created.");
        if (_run.routeOnly)
        {
            Emit("van_route_diagnostic", frame, "Native endpoint geometry recorded without loading a bike or spawning a van.");
            _success = true;
            BeginCleanup(frame);
            return;
        }
        // Native InitializeSystem calculates the physical launch transform from this copied route.
        var archetype = EntityManager.GetComponentData<ObjectData>(_prefab).m_Archetype;
        using var allocated = new NativeArray<Entity>(1, Allocator.Temp);
        EntityManager.CreateEntity(archetype, allocated);
        _van = allocated[0];
        EntityManager.SetComponentData(_van, new VanProbeVehicle { SessionToken = _token });
        EntityManager.SetComponentData(_van, EntityManager.GetComponentData<Transform>(_source));
        EntityManager.SetComponentData(_van, new PrefabRef(_prefab));
        var random = new Unity.Mathematics.Random((uint)(_token == 0 ? 1 : _token));
        EntityManager.SetComponentData(_van, new PseudoRandomSeed(ref random));
        EntityManager.AddComponentData(_van, new Owner(_source));
        EntityManager.AddComponentData(_van, new TripSource(_source));
        EntityManager.AddComponent<Unspawned>(_van);
        EntityManager.SetComponentData(_van, new Target(_bike));
        EntityManager.SetComponentData(_van, new PathOwner(PathFlags.Updated));
        EntityManager.SetComponentData(_van, EntityManager.GetComponentData<PathInformation>(_request));
        // Structural changes invalidate DynamicBuffer handles, so acquire them again.
        var sourcePath = EntityManager.GetBuffer<PathElement>(_request);
        var vehiclePath = EntityManager.GetBuffer<PathElement>(_van);
        vehiclePath.Clear();
        for (var index = 0; index < sourcePath.Length; index++) vehiclePath.Add(sourcePath[index]);
        var car = EntityManager.GetComponentData<Car>(_van);
        car.m_Flags |= CarFlags.StayOnRoad;
        EntityManager.SetComponentData(_van, car);
        using (var types = EntityManager.GetComponentTypes(_van, Allocator.Temp))
            foreach (var type in types)
            {
                var managed = type.GetManagedType();
                if (managed.Namespace == "Game.Vehicles" && ForbiddenVehicleTypes.Contains(managed.Name))
                { Fail(frame, "Unexpected native service AI identity in cloned vehicle: " + managed.Name); return; }
            }
        MarkRequestDeleted();
        Stage = VanProbeStage.Outbound;
    }

    private void ObserveVan(uint frame)
    {
        if (!OwnVan() || !Live(_van)) { Fail(frame, "The owned probe van disappeared or was deleted."); return; }
        if (EntityManager.HasComponent<TripSource>(_van) || EntityManager.HasComponent<Created>(_van)) return;
        var owner = EntityManager.GetComponentData<PathOwner>(_van);
        var lane = EntityManager.GetComponentData<CarCurrentLane>(_van);
        if (VehicleUtils.PathfindFailed(owner)) { Fail(frame, "Van route failed or became stuck."); return; }
        if ((owner.m_State & (PathFlags.Obsolete | PathFlags.DivertObsolete | PathFlags.CachedObsolete)) != 0)
        { Fail(frame, "The native route became obsolete; this bounded probe does not silently replan."); return; }
        if ((owner.m_State & PathFlags.Updated) != 0)
        {
            if (Stage == VanProbeStage.Returning)
            {
                if (EntityManager.GetBuffer<PathElement>(_van).Length == 0)
                { Fail(frame, "Return path is empty."); return; }
                Emit("van_path_ready", frame, "Native return route ready.");
                _returnReady = true;
            }
            VehicleUtils.ResetUpdatedPath(ref owner);
            PathUtils.ResetPath(ref lane, EntityManager.GetBuffer<PathElement>(_van),
                GetComponentLookup<SlaveLane>(true), GetComponentLookup<Owner>(true), GetBufferLookup<Game.Net.SubLane>(true));
            lane.m_LaneFlags &= ~Game.Vehicles.CarLaneFlags.Checked;
            EntityManager.SetComponentData(_van, owner);
            EntityManager.SetComponentData(_van, lane);
        }
        using (var commands = new EntityCommandBuffer(Allocator.Temp))
        {
            VehicleUtils.CheckUnspawned(0, _van, lane, EntityManager.HasComponent<Unspawned>(_van), commands.AsParallelWriter());
            commands.Playback(EntityManager);
        }
        if (EntityManager.HasComponent<Unspawned>(_van)) return;
        _position = EntityManager.GetComponentData<Transform>(_van).m_Position;
        if (!math.all(math.isfinite(_position))) { Fail(frame, "Van transform is not finite."); return; }
        if (!_spawnObserved)
        {
            _spawnObserved = true;
            _lastPosition = _launchPosition = _position;
            Emit("van_spawned", frame, "Native initialization and launch completed; physical position baseline recorded.");
        }
        else
        {
            var delta = math.distance(_lastPosition, _position);
            if (delta > 500) { Fail(frame, "Position discontinuity exceeds the probe movement bound."); return; }
            _tripDistance += delta;
            _lastPosition = _position;
        }
        if (!_departed && _tripDistance >= 10 && math.distance(_position, _launchPosition) >= 10)
        {
            _departed = true;
            Emit("van_departed", frame, "At least 10 meters of observed road movement.");
        }
        if (VehicleUtils.PathEndReached(lane) && (owner.m_State & PathFlags.Pending) == 0)
        {
            if (Stage == VanProbeStage.Outbound)
            {
                var distance = math.distance(_position, EntityManager.GetComponentData<Transform>(_bike).m_Position);
                if (!_departed || distance > _run.radius)
                { Fail(frame, "Outbound end-of-path did not prove a departed van within the target radius."); return; }
                TargetArrivalFrame = frame;
                _targetArrivalPosition = _position;
                _outboundDistance = _tripDistance;
                Emit("van_target_arrived", frame, _run.collect ? "Native pickup endpoint reached; custody revalidation follows." :
                    "Empty rendezvous; bicycle remains unchanged.", distance);
                if (_run.collect) Stage = VanProbeStage.Loading;
                else StartReturn(frame);
                return;
            }
            if (!_returnReady || _tripDistance - _outboundDistance < 10 ||
                math.distance(_position, _targetArrivalPosition) < 10)
            { Fail(frame, "Return did not prove a separate physical road journey."); return; }
            var returnDistance = math.distance(_position, _run.collect ? DestinationFront() : _launchPosition);
            if (returnDistance > _run.radius)
            { Fail(frame, _run.collect ? "Delivery endpoint is outside the destination-front radius." :
                "Return endpoint is outside the original launch-area radius."); return; }
            Emit("van_returned", frame, _run.collect ? "Native destination-station road endpoint." :
                "Native return endpoint near the recorded launch position.", returnDistance);
            if (_run.collect)
            {
                if (!_hasCargo || _custody == null)
                { Fail(frame, "Custody delivery has no confirmed cargo/controller."); return; }
                if (!_custody.DeliverCollectionProbe(_bike, _van, _destination, frame, out var deliveryReason))
                { Fail(frame, "Custody delivery failed: " + deliveryReason); return; }
                _hasCargo = false;
                Emit("van_cargo_delivered", frame, "Custody controller confirmed destination credit.", returnDistance);
            }
            _success = true;
            BeginCleanup(frame);
            return;
        }
        if (frame - _lastSample >= 256)
        {
            _lastSample = frame;
            Emit("van_state", frame, "Observed native movement.");
        }
    }

    private void ObserveLoading(uint frame)
    {
        if (!OwnVan() || !Live(_van) || !VehicleUtils.PathEndReached(EntityManager.GetComponentData<CarCurrentLane>(_van)))
        { Fail(frame, "Van left the physical pickup endpoint while waiting for custody."); return; }
        if (_custody == null) { Fail(frame, "No custody controller."); return; }
        var result = _custody.LoadCollectionProbe(_bike, _van, _destination, frame, out var reason);
        if (result == CollectionProbeLoadResult.Waiting) return;
        if (result != CollectionProbeLoadResult.Loaded) { Fail(frame, "Collection load rejected: " + reason); return; }
        _hasCargo = true;
        Emit("van_cargo_loaded", frame, "Custody controller confirmed retained-bike deletion and finite cargo.");
        StartReturn(frame);
    }

    private void StartReturn(uint frame)
    {
        if (!IsStation(_destination)) { Fail(frame, "Destination station disappeared before departure."); return; }
        Stage = VanProbeStage.Returning;
        _target = _destination;
        Emit("van_return_started", frame, _run.collect ? "Transporting confirmed cargo to the selected destination." :
            "Returning empty to the source's road-access area.");
        _pathRequest = _van;
        QueuePath(_van, _van, _destination, frame);
    }

    private float3 DestinationFront()
    {
        if (!IsStation(_destination)) throw new InvalidOperationException("Destination station disappeared.");
        var transform = EntityManager.GetComponentData<Transform>(_destination);
        var prefab = EntityManager.GetComponentData<PrefabRef>(_destination).m_Prefab;
        if (!EntityManager.HasComponent<BuildingData>(prefab)) throw new InvalidOperationException("Destination lacks building geometry.");
        return Game.Buildings.BuildingUtils.CalculateFrontPosition(transform,
            EntityManager.GetComponentData<BuildingData>(prefab).m_LotSize.y);
    }

    private bool OwnVan() => ProbeExists(_van) && EntityManager.HasComponent<VanProbeVehicle>(_van) &&
        EntityManager.GetComponentData<VanProbeVehicle>(_van).SessionToken == _token;
    private bool OwnRequest() => ProbeExists(_request) && EntityManager.HasComponent<VanProbePathRequest>(_request) &&
        EntityManager.GetComponentData<VanProbePathRequest>(_request).SessionToken == _token;
    private void MarkRequestDeleted()
    {
        if (OwnRequest() && !EntityManager.HasComponent<Deleted>(_request)) EntityManager.AddComponent<Deleted>(_request);
    }
    private void MarkOwnedEntitiesDeleted()
    {
        if (OwnVan() && !EntityManager.HasComponent<Deleted>(_van)) EntityManager.AddComponent<Deleted>(_van);
        MarkRequestDeleted();
    }
    private void BeginCleanup(uint frame)
    {
        Stage = VanProbeStage.Cleaning;
        _cleanupFrame = frame;
        MarkOwnedEntitiesDeleted();
        Emit("van_cleanup_requested", frame, "Native Deleted marker on this session's probe entities only.");
    }
    private void Fail(uint frame, string reason)
    {
        _success = false;
        FailedRunId = _run.runId;
        if (_run.collect && _custody != null)
        {
            try { _custody.FailCollectionProbe(_van, frame, reason); }
            catch (Exception error) { Mod.Log.Error(error, "Custody failure recovery needs inspection."); }
            // Failed cargo remains unavailable until the separate ledger explicitly resolves it or the test city is reloaded.
        }
        // Cleanup must still be scheduled if trace I/O fails.
        try { Emit("van_run_failed", frame, reason); }
        finally { BeginCleanup(frame); }
    }
    private void ObserveCleanup(uint frame)
    {
        if (ProbeExists(_van) || ProbeExists(_request))
        {
            MarkOwnedEntitiesDeleted();
            if (frame - _cleanupFrame > 4096)
            {
                _success = false;
                FailedRunId = _run.runId;
                Stage = VanProbeStage.Failed;
                Emit("van_run_failed", frame, "Native cleanup was not observed within 4096 frames; inspect owned entities.");
            }
            return;
        }
        Stage = _success ? VanProbeStage.Completed : VanProbeStage.Failed;
        if (_success)
        {
            CompletedRunId = _run.runId;
            if (!_run.collect && !_run.routeOnly) EmptyDriveProven = true;
            Emit("van_run_completed", frame, _run.collect ? "Observed collection/delivery driving and native van removal." :
                "Observed empty outbound/return trips and physical entity removal.");
        }
        _journal.Status($"{Stage}: run={_run.runId}. Van exists=false. " + (_run.collect ?
            "Collection custody events are recorded separately; inspect both traces." : "Empty trip; no bicycle or inventory mutations."));
    }

    private void Emit(string eventName, uint frame, string note, float arrivalDistance = -1)
    {
        var row = new VanProbeObservation
        {
            runId = _run.runId, eventName = eventName, frame = frame, stage = Stage.ToString(),
            van = VanProbeJournal.Key(_van), vanExists = ProbeExists(_van),
            collect = _run.collect, routeOnly = _run.routeOnly, hasCargo = _hasCargo, destinationStation = VanProbeJournal.Key(_destination),
            sourceStation = VanProbeJournal.Key(_source), targetBike = VanProbeJournal.Key(_bike),
            target = VanProbeJournal.Key(_target), pathRequest = VanProbeJournal.Key(_pathRequest),
            x = _position.x, y = _position.y, z = _position.z,
            tripDistance = _tripDistance, arrivalDistance = arrivalDistance, arrivalLimit = _run.radius,
            initialSeparation = _initialSeparation, pathRequests = _pathRequests,
            forcedPositionWrites = 0, pathState = "0", note = note
        };
        var pathEntity = ProbeExists(_van) ? _van : _pathRequest;
        if (ProbeExists(pathEntity) && EntityManager.HasComponent<PathOwner>(pathEntity))
            row.pathState = EntityManager.GetComponentData<PathOwner>(pathEntity).m_State.ToString();
        if (ProbeExists(pathEntity) && EntityManager.HasBuffer<PathElement>(pathEntity))
            row.pathElements = EntityManager.GetBuffer<PathElement>(pathEntity).Length;
        if (ProbeExists(_van) && EntityManager.HasComponent<CarCurrentLane>(_van))
            row.pathEndReached = VehicleUtils.PathEndReached(EntityManager.GetComponentData<CarCurrentLane>(_van));
        ReadStationRouteGeometry(pathEntity, row);
        _journal.Write(row);
        _journal.Status($"{Stage}: run={_run.runId}, van={row.van}, distance={_tripDistance:0.0}m. {note}");
    }
}
