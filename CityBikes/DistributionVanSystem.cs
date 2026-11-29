using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Routes;
using Game.Serialization;
using Game.Simulation;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace Bikeshareprototype;

internal sealed class DistributionTrip
{
    public string Id = "", Error = "";
    public Entity Source, Target, Van, Trailer, Request, EndpointLane, LoadingPoint;
    public bool Heavy;
    public float3 Endpoint, TargetPosition, LastPosition;
    public float Distance;
    public uint Started, LastSample;
    public int Token;
    public bool DisplayedName;
    public int State; // 0 prepath, 1 driving, 2 arrived, 3 failed, 4 deleting
    public bool EndpointValid, Spawned, Reload;
    public int EndpointPathLength;
    public float2 EndpointInterval;
    public readonly VanProgressWatchdog Progress = new VanProgressWatchdog();
}
public struct CityBikesVan : IComponentData, ISerializable
{
    public int Token;
    public void Serialize<TWriter>(TWriter w) where TWriter : IWriter => w.Write(Token);
    public void Deserialize<TReader>(TReader r) where TReader : IReader => r.Read(out Token);
}

public struct CityBikesTrailer : IComponentData, ISerializable
{
    public int Token;
    public void Serialize<TWriter>(TWriter w) where TWriter:IWriter => w.Write(Token);
    public void Deserialize<TReader>(TReader r) where TReader:IReader => r.Read(out Token);
}

// Native car movement only. Cargo/accounting belongs to DistributionService.
public partial class DistributionVanSystem : GameSystemBase, IDefaultSerializable, ISerializable
{
    private readonly Dictionary<string, DistributionTrip> _trips = new Dictionary<string, DistributionTrip>();
    private SimulationSystem _simulation = null!;
    private PathfindSetupSystem _paths = null!;
    private VanProbePrefabSystem _prefabs = null!;
    private Entity _prefab;
    private bool _legacyCleaned;
    internal long DeferredPendingUpdates { get; private set; }
    internal IEnumerable<DistributionTrip> Trips => _trips.Values;
    internal DistributionTrip? Get(string id) => _trips.TryGetValue(id, out var trip) ? trip : null;
    public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;
    protected override void OnCreate()
    {
        base.OnCreate();
        _simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
        _paths = World.GetOrCreateSystemManaged<PathfindSetupSystem>();
        _prefabs = World.GetOrCreateSystemManaged<VanProbePrefabSystem>();
    }
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    { base.OnGamePreload(purpose, mode); _trips.Clear(); ResetCollectionCosts(); _prefab = Entity.Null; _legacyCleaned=false; DeferredPendingUpdates=0; }
    public void SetDefaults(Context context) => _trips.Clear();
    private bool Live(Entity e) => e != Entity.Null && EntityManager.Exists(e) && !EntityManager.HasComponent<Deleted>(e);
    private bool OwnVan(DistributionTrip t) => Live(t.Van) && EntityManager.HasComponent<CityBikesVan>(t.Van) &&
        EntityManager.GetComponentData<CityBikesVan>(t.Van).Token == t.Token;
    internal bool OwnsVehicle(DistributionTrip trip) => OwnVan(trip);
    internal bool Begin(string id, Entity source, Entity target,bool heavy=false)
    {
        if (_trips.ContainsKey(id) || !Live(source) || !Live(target) || !ReadyVehicle(heavy,out _)) return false;
        var trip = new DistributionTrip { Id = id, Source = source, Target = target, Heavy=heavy, Token = Guid.NewGuid().GetHashCode() };
        _trips.Add(id, trip); Queue(trip, false); return true;
    }
    internal bool Route(string id, Entity target)
    {
        var t = Get(id);
        if (t == null || !OwnVan(t) || !Live(target) || t.State == 4) return false;
        t.Target = target; t.State = 1; t.Error = ""; Queue(t, true); return true;
    }
    // Explicitly armed disposable-city fault probe; never touches an unmarked vehicle.
    internal bool InjectFailure(string id, bool loseVan)
    {
        if(!CityBikesDiagnostics.DevelopmentBuild)return false;
        var t=Get(id); if(t==null || !OwnVan(t)) return false;
        if(loseVan) DeleteAssembly(t);
        Fail(t,loseVan?"Test: owned service van removed":"Test: native route failure"); return true;
    }
    internal void ShowVehicleName(string id)
    {
        var trip=Get(id);if(trip==null||!OwnVan(trip)||trip.DisplayedName)return;
        World.GetOrCreateSystemManaged<Game.UI.NameSystem>().SetCustomName(trip.Van,DistributionPolicy.VehicleTitle(trip.Heavy));
        trip.DisplayedName=true;
    }
    internal void Remove(string id)
    {
        var t = Get(id); if (t == null) return;
        t.State = 4; DeleteLoadingPoint(t); Delete(t.Request); DeleteAssembly(t); if (Live(t.Van)&&!OwnVan(t)) t.Van=Entity.Null;
    }
    private void Delete(Entity entity) { if (Live(entity)) EntityManager.AddComponent<Deleted>(entity); }
    internal bool HeavyReady => World.GetOrCreateSystemManaged<HeavyCollectorPrefabSystem>().TryGetReady(out _,out _);
    private bool ReadyVehicle(bool heavy,out Entity prefab)
    {
        if(heavy)return World.GetOrCreateSystemManaged<HeavyCollectorPrefabSystem>().TryGetReady(out prefab,out _);
        return _prefabs.TryGetReadyPrefab(out prefab);
    }
    private void DeleteAssembly(DistributionTrip t)
    {
        if(Live(t.Trailer)&&EntityManager.HasComponent<CityBikesTrailer>(t.Trailer)&&EntityManager.GetComponentData<CityBikesTrailer>(t.Trailer).Token==t.Token&&EntityManager.HasComponent<Controller>(t.Trailer)&&
            EntityManager.GetComponentData<Controller>(t.Trailer).m_Controller==t.Van)Delete(t.Trailer);
        if(OwnVan(t))Delete(t.Van);
    }
    private PathfindParameters Parameters(Entity prefab)
    {
        var car = EntityManager.GetComponentData<CarData>(prefab);
        return new PathfindParameters { m_MaxSpeed = car.m_MaxSpeed, m_WalkSpeed = 5.555556f,
            m_Weights = new PathfindWeights(1,1,1,1), m_Methods = PathMethod.Road,
            m_IgnoredRules = VehicleUtils.GetIgnoredPathfindRules(car) };
    }
    private void Queue(DistributionTrip t, bool existing)
    {
        if(!ReadyVehicle(t.Heavy,out var vehiclePrefab)){Fail(t,"Collector prefab unavailable");return;}
        t.Started = _simulation.frameIndex; t.EndpointValid = false;
        if(!SetupLoadingPoint(t,out var loadingTarget)){Fail(t,EntityManager.HasComponent<CityBikesRecoveryPoint>(t.Target)?"No verified local driving lane within 3m of saved cargo":"No connected local-road loading point within 200m walk");return;}
        t.TargetPosition = EntityManager.GetComponentData<Transform>(t.Target).m_Position;
        // Native building/access-lane targets already identify the connected road.
        // A spatial fallback adds unrelated nearby roads, even when native access succeeded.
        var origin = new SetupQueueTarget { m_Type = SetupTargetType.CurrentLocation, m_Methods = PathMethod.Road,
            m_RoadTypes = RoadTypes.Car, m_Entity = existing ? t.Van : t.Source, m_Value2 = 0 };
        var target = new SetupQueueTarget { m_Type = SetupTargetType.CurrentLocation, m_Methods = PathMethod.Road,
            m_RoadTypes = RoadTypes.Car, m_Entity = loadingTarget, m_Value2 = 0 };
        var queue = _paths.GetQueue(this,64).AsParallelWriter();
        if (existing)
        {
            var lane = EntityManager.GetComponentData<CarCurrentLane>(t.Van);
            var path = EntityManager.GetComponentData<PathOwner>(t.Van);
            var goal = EntityManager.GetComponentData<Target>(t.Van);
            VehicleUtils.SetTarget(ref path, ref goal, t.Target);
            VehicleUtils.ClearEndOfPath(ref lane, EntityManager.GetBuffer<CarNavigationLane>(t.Van));
            VehicleUtils.SetupPathfind(ref lane, ref path, queue, new SetupQueueItem(t.Van, Parameters(vehiclePrefab),origin,target));
            EntityManager.SetComponentData(t.Van,lane); EntityManager.SetComponentData(t.Van,path); EntityManager.SetComponentData(t.Van,goal);
        }
        else
        {
            t.Request = EntityManager.CreateEntity(typeof(PathOwner),typeof(PathInformation));
            EntityManager.AddBuffer<PathElement>(t.Request);
            EntityManager.SetComponentData(t.Request,new PathOwner(PathFlags.Pending));
            queue.Enqueue(new SetupQueueItem(t.Request,Parameters(vehiclePrefab),origin,target));
        }
        _paths.AddQueueWriter(default);
    }
    private bool RelatedToRoad(Entity lane, Entity road)
    {
        for (var n=0;n<12 && Live(lane);n++)
        {
            if (lane == road) return true;
            if (EntityManager.HasComponent<Game.Net.Edge>(road))
            {
                var access = EntityManager.GetComponentData<Game.Net.Edge>(road);
                if (lane == access.m_Start || lane == access.m_End) return true;
                if (EntityManager.HasComponent<Game.Net.Edge>(lane))
                {
                    var actual = EntityManager.GetComponentData<Game.Net.Edge>(lane);
                    if (actual.m_Start == access.m_Start || actual.m_Start == access.m_End ||
                        actual.m_End == access.m_Start || actual.m_End == access.m_End) return true;
                }
            }
            if (!EntityManager.HasComponent<Owner>(lane)) return false;
            var parent = EntityManager.GetComponentData<Owner>(lane).m_Owner;
            if (parent == lane) return false; lane = parent;
        }
        return false;
    }
    private bool TryStationAccess(Entity station,out Entity road,out float3 access,out float frontDistance,out float width)
    {
        road=Entity.Null;access=default;frontDistance=width=-1;
        if(!Live(station)||!EntityManager.HasComponent<Game.Buildings.Building>(station)||
            !EntityManager.HasComponent<Transform>(station)||!EntityManager.HasComponent<PrefabRef>(station))return false;
        var building=EntityManager.GetComponentData<Game.Buildings.Building>(station);road=building.m_RoadEdge;
        if(!Live(road)||!EntityManager.HasComponent<Curve>(road)||!EntityManager.HasComponent<Game.Net.Edge>(road))return false;
        var edge=EntityManager.GetComponentData<Game.Net.Edge>(road);
        if(!Live(edge.m_Start)||!Live(edge.m_End))return false;
        access=MathUtils.Position(EntityManager.GetComponentData<Curve>(road).m_Bezier,building.m_CurvePosition);
        var prefab=EntityManager.GetComponentData<PrefabRef>(station).m_Prefab;
        if(!Live(prefab)||!EntityManager.HasComponent<BuildingData>(prefab))return false;
        var front=Game.Buildings.BuildingUtils.CalculateFrontPosition(EntityManager.GetComponentData<Transform>(station),
            EntityManager.GetComponentData<BuildingData>(prefab).m_LotSize.y);
        frontDistance=math.distance(front,access);
        if(EntityManager.HasComponent<Composition>(road))
        {
            var composition=EntityManager.GetComponentData<Composition>(road).m_Edge;
            if(Live(composition)&&EntityManager.HasComponent<NetCompositionData>(composition))width=EntityManager.GetComponentData<NetCompositionData>(composition).m_Width;
        }
        if(width<0&&EntityManager.HasComponent<PrefabRef>(road))
        {
            var roadPrefab=EntityManager.GetComponentData<PrefabRef>(road).m_Prefab;
            if(Live(roadPrefab)&&EntityManager.HasComponent<NetGeometryData>(roadPrefab))width=EntityManager.GetComponentData<NetGeometryData>(roadPrefab).m_DefaultWidth;
        }
        return DistributionPolicy.ValidStationAccess(frontDistance,width);
    }
    internal bool StationRoadAccess(Entity station,out float distance,out float width) => TryStationAccess(station,out _,out _,out distance,out width);
    private bool StationEndpointValid(Entity station, Entity lane, float3 point)
    {
        if(!TryStationAccess(station,out var road,out var access,out _,out _))return false;
        return DistributionPolicy.ValidRoadAccess(false, RelatedToRoad(lane,road), math.distance(point,access));
    }
    private bool CaptureEndpoint(DistributionTrip t, Entity owner)
    {
        var path = EntityManager.GetBuffer<PathElement>(owner);
        t.EndpointPathLength=path.Length;
        for(var n=path.Length-1;n>=0;n--)
        {
            var e=path[n];
            if(!Live(e.m_Target)||!EntityManager.HasComponent<Game.Net.CarLane>(e.m_Target)||!EntityManager.HasComponent<Curve>(e.m_Target)) continue;
            t.EndpointLane=e.m_Target;t.EndpointInterval=e.m_TargetDelta;
            t.Endpoint=MathUtils.Position(EntityManager.GetComponentData<Curve>(e.m_Target).m_Bezier,e.m_TargetDelta.y);
            if (!math.all(math.isfinite(t.Endpoint))) return false;
            if(EntityManager.HasComponent<Game.Buildings.Building>(t.Target))
            {
                var building=EntityManager.GetComponentData<Game.Buildings.Building>(t.Target);
                if(!StationEndpointValid(t.Target,t.EndpointLane,t.Endpoint)) return false;
            }
            else if(EntityManager.HasComponent<ParkedCar>(t.Target))
            {if(!PickupAccessProof(t,t.Target,out _,out _))return false;}
            else if(EntityManager.HasComponent<CityBikesRecoveryPoint>(t.Target))
            {if(!RecoveryAccessProof(t))return false;}
            else if(math.distance(t.Endpoint,t.TargetPosition)>30) return false;
            t.EndpointValid=true; return true;
        }
        return false;
    }
    internal bool Arrived(DistributionTrip t)
    {
        if(t.State!=2||!Live(t.Van)||!Live(t.Target)||!Live(t.EndpointLane)||!t.EndpointValid) return false;
        var lane=EntityManager.GetComponentData<CarCurrentLane>(t.Van);
        var path=EntityManager.GetComponentData<PathOwner>(t.Van);
        var associated=true;
        if(EntityManager.HasComponent<Game.Buildings.Building>(t.Target))
            associated=StationEndpointValid(t.Target,t.EndpointLane,t.Endpoint);
        else if(EntityManager.HasComponent<ParkedCar>(t.Target))associated=PickupAccessProof(t,t.Target,out _,out _);
        else if(EntityManager.HasComponent<CityBikesRecoveryPoint>(t.Target))associated=RecoveryAccessProof(t);
        var blocked=(path.m_State & (PathFlags.Pending|PathFlags.Failed|PathFlags.Stuck|PathFlags.Obsolete))!=0;
        return DistributionPolicy.ValidArrival(associated && !blocked, VehicleUtils.PathEndReached(lane),
            math.distance(EntityManager.GetComponentData<Transform>(t.Van).m_Position,t.Endpoint),
            math.distance(EntityManager.GetComponentData<Transform>(t.Target).m_Position,t.TargetPosition));
    }
    internal bool AtPickup(DistributionTrip trip, Entity target)
    {
        if (trip.State != 2 || !Live(trip.Van) || !Live(target) || !trip.EndpointValid || !Live(trip.EndpointLane)) return false;
        var lane = EntityManager.GetComponentData<CarCurrentLane>(trip.Van);
        var path = EntityManager.GetComponentData<PathOwner>(trip.Van);
        if (!VehicleUtils.PathEndReached(lane) || (path.m_State & (PathFlags.Pending | PathFlags.Failed | PathFlags.Stuck | PathFlags.Obsolete)) != 0) return false;
        var position = EntityManager.GetComponentData<Transform>(trip.Van).m_Position;
        if (math.distance(position, trip.Endpoint) > 30) return false;
        if (EntityManager.HasComponent<Game.Buildings.Building>(target))
            return StationEndpointValid(target, trip.EndpointLane, trip.Endpoint) &&
                (target != trip.Target || math.distance(EntityManager.GetComponentData<Transform>(target).m_Position, trip.TargetPosition) <= 1);
        if(EntityManager.HasComponent<ParkedCar>(target))return PickupAccessProof(trip,target,out _,out _);
        if(EntityManager.HasComponent<CityBikesRecoveryPoint>(target))return target==trip.Target&&RecoveryAccessProof(trip);
        return math.distance(position, EntityManager.GetComponentData<Transform>(target).m_Position) <= 30;
    }
    protected override void OnUpdate()
    {
        if(!_prefabs.TryGetReadyPrefab(out _prefab)) return;
        Dependency.Complete(); EntityManager.CompleteAllTrackedJobs();
        RetireLegacyDemonstrators();
        if(_trips.Count==0)return;
        foreach(var t in new List<DistributionTrip>(_trips.Values))
        {
            try { Tick(t); }
            catch(Exception e) { Fail(t,e.GetType().Name+": "+e.Message); Mod.Log.Warn("City Bikes van: "+e); }
        }
    }
    private void RetireLegacyDemonstrators()
    {
        if(_legacyCleaned)return;
        _legacyCleaned=true;
        var probe=World.GetExistingSystemManaged<VanProbeSystem>();
        using var query=EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Car>(),ComponentType.ReadOnly<PrefabRef>(),
            ComponentType.Exclude<CityBikesVan>(),ComponentType.Exclude<Deleted>(),ComponentType.Exclude<Game.Tools.Temp>());
        using var entities=query.ToEntityArray(Allocator.Temp);
        foreach(var entity in entities)
        {
            if((probe!=null&&entity==probe.Van) || EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab!=_prefab)continue;
            // This exact private prefab was used only by the old session-only demonstration.
            // Saved service vans carry CityBikesVan and are excluded, including stranded cargo vans.
            var names=new List<string>();
            using(var types=EntityManager.GetComponentTypes(entity,Allocator.Temp))foreach(var type in types)names.Add(type.GetManagedType().FullName);
            var passengers=EntityManager.HasBuffer<Passenger>(entity)?EntityManager.GetBuffer<Passenger>(entity).Length:-1;
            var owner=EntityManager.HasComponent<Owner>(entity)?ProbeJournal.Key(EntityManager.GetComponentData<Owner>(entity).m_Owner):"none";
            Mod.Log.Info("City Bikes unmarked private van candidate "+ProbeJournal.Key(entity)+" owner="+owner+" passengers="+passengers+" components="+string.Join(",",names));
            if(passengers>0)continue;
            Delete(entity);
            Mod.Log.Info("City Bikes retired an abandoned legacy demonstration van "+ProbeJournal.Key(entity));
        }
    }
    internal string DescribeRouteFailure(DistributionTrip trip)
    {
        // Report geometry before recovery discards the failed transport request.
        // This is observation only; it never relaxes the physical-arrival checks.
        var targetRoad=Entity.Null;var kind="point";
        if(Live(trip.Target)&&EntityManager.HasComponent<Game.Buildings.Building>(trip.Target))
        {kind="station";targetRoad=EntityManager.GetComponentData<Game.Buildings.Building>(trip.Target).m_RoadEdge;}
        else if(Live(trip.Target)&&EntityManager.HasComponent<ParkedCar>(trip.Target))kind="parked bicycle";
        else if(Live(trip.Target)&&EntityManager.HasComponent<CityBikesRecoveryPoint>(trip.Target))kind="stranded cargo";
        if(Live(trip.Target)&&EntityManager.HasComponent<AccessLane>(trip.Target))
            targetRoad=AccessRoad(EntityManager.GetComponentData<AccessLane>(trip.Target).m_Lane);
        var endpointRoad=Live(trip.EndpointLane)?AccessRoad(trip.EndpointLane):Entity.Null;
        var distance=trip.EndpointLane==Entity.Null?-1:math.distance(trip.Endpoint,trip.TargetPosition);
        return FormattableString.Invariant($"{trip.Error}; kind={kind}; vehicleLive={Live(trip.Van)}; source={ProbeJournal.Key(trip.Source)}; target={ProbeJournal.Key(trip.Target)} at=({trip.TargetPosition.x:F2},{trip.TargetPosition.y:F2},{trip.TargetPosition.z:F2}); endpoint={ProbeJournal.Key(trip.EndpointLane)} at=({trip.Endpoint.x:F2},{trip.Endpoint.y:F2},{trip.Endpoint.z:F2}); targetDistance={distance:F2}m; targetRoad={ProbeJournal.Key(targetRoad)}; endpointRoad={ProbeJournal.Key(endpointRoad)}; pathElements={trip.EndpointPathLength}; interval=({trip.EndpointInterval.x:F4},{trip.EndpointInterval.y:F4})");
    }
    private void Fail(DistributionTrip t,string reason)
    { t.State=3; t.Error=reason; DeleteLoadingPoint(t); Delete(t.Request); t.Request=Entity.Null; }
    private void Tick(DistributionTrip t)
    {
        var frame=_simulation.frameIndex;
        if(t.State==4)
        {
            DeleteLoadingPoint(t); Delete(t.Request); DeleteAssembly(t); if (Live(t.Van)&&!OwnVan(t)) t.Van=Entity.Null;
            if(!EntityManager.Exists(t.Request)&&!EntityManager.Exists(t.Van)) _trips.Remove(t.Id);
            return;
        }
        if (Live(t.Van) && !OwnVan(t))
        { t.Van = Entity.Null; Fail(t, "Saved vehicle ownership marker does not match; unrelated entity left untouched"); return; }
        // Observe every live owned van, including failed paths awaiting retry. Queue never resets this clock.
        if(OwnVan(t) && EntityManager.HasComponent<Transform>(t.Van))
        {
            var observed=EntityManager.GetComponentData<Transform>(t.Van).m_Position;
            var positionKnown=t.Progress.Observe(frame,observed.x,observed.y,observed.z);
            var motionKnown=EntityManager.HasComponent<Moving>(t.Van);
            var speedSquared=motionKnown?math.lengthsq(EntityManager.GetComponentData<Moving>(t.Van).m_Velocity):float.NaN;
            if(t.Progress.Expired(frame,true,positionKnown&&motionKnown,speedSquared))
            {
                t.LastPosition=observed;t.LastSample=frame;
                DeleteAssembly(t);Fail(t,"No physical progress across route retries; owned van retired for physical cargo recovery");return;
            }
        }
        if(t.Reload)
        {
            t.Reload=false;
            if(t.State==3) return;
            if(!Live(t.Target)) { Fail(t,"Saved target unavailable");return; }
            if(Live(t.Van)) { t.State=1; Queue(t,true); }
            else if(t.State==0) Queue(t,false);
            else Fail(t,"Saved van unavailable; manifest retained for recovery");
            return;
        }
        if(t.State==2||t.State==3)return;
        if(!Live(t.Target)) { Fail(t,"Target removed");return; }
        if(frame-t.Started>65536)
        {
            var motionKnown=Live(t.Van)&&EntityManager.HasComponent<Moving>(t.Van);
            var speedSquared=motionKnown?math.lengthsq(EntityManager.GetComponentData<Moving>(t.Van).m_Velocity):float.NaN;
            var retire=DistributionPolicy.RetireTimedOutVan(OwnVan(t),motionKnown,speedSquared);
            if(retire) DeleteAssembly(t);
            Fail(t,retire?"Stationary route timeout; owned van retired for physical cargo recovery":"Route timeout");return;
        }
        if(t.State==0)
        {
            if(!Live(t.Request)) { Fail(t,"Path request missing");return; }
            var path=EntityManager.GetComponentData<PathOwner>(t.Request);
            if(VehicleUtils.PathfindFailed(path)) { Fail(t,"No road path");return; }
            if((path.m_State&PathFlags.Pending)!=0)return;
            if((path.m_State&PathFlags.Updated)==0||!CaptureEndpoint(t,t.Request)) { Fail(t,"Route endpoint not associated with target access");return; }
            if(!ReadyVehicle(t.Heavy,out var spawnPrefab)){Fail(t,"Collector prefab unavailable");return;}
            var archetype=EntityManager.GetComponentData<ObjectData>(spawnPrefab).m_Archetype;
            using var array=new NativeArray<Entity>(1,Allocator.Temp); EntityManager.CreateEntity(archetype,array); t.Van=array[0];
            EntityManager.SetComponentData(t.Van,new VanProbeVehicle {SessionToken=t.Token});
            EntityManager.AddComponentData(t.Van,new CityBikesVan {Token=t.Token});
            EntityManager.SetComponentData(t.Van,EntityManager.GetComponentData<Transform>(t.Source));
            EntityManager.SetComponentData(t.Van,new PrefabRef(spawnPrefab));
            var random=new Unity.Mathematics.Random((uint)(t.Token==0?1:t.Token)); EntityManager.SetComponentData(t.Van,new PseudoRandomSeed(ref random));
            EntityManager.AddComponentData(t.Van,new Owner(t.Source)); EntityManager.AddComponentData(t.Van,new TripSource(t.Source));
            EntityManager.AddComponent<Unspawned>(t.Van);
            EntityManager.SetComponentData(t.Van,new Target(t.Target)); EntityManager.SetComponentData(t.Van,new PathOwner(PathFlags.Updated));
            EntityManager.SetComponentData(t.Van,EntityManager.GetComponentData<PathInformation>(t.Request));
            var source=EntityManager.GetBuffer<PathElement>(t.Request); var dest=EntityManager.GetBuffer<PathElement>(t.Van);
            dest.Clear(); for(var i=0;i<source.Length;i++)dest.Add(source[i]);
            var car=EntityManager.GetComponentData<Car>(t.Van);car.m_Flags|=CarFlags.StayOnRoad;EntityManager.SetComponentData(t.Van,car);
            if(t.Heavy)
            {
                if(!World.GetOrCreateSystemManaged<HeavyCollectorPrefabSystem>().TryGetReady(out _,out var trailerPrefab))
                {DeleteAssembly(t);Fail(t,"Trailer prefab unavailable");return;}
                using var trailers=new NativeArray<Entity>(1,Allocator.Temp);
                EntityManager.CreateEntity(EntityManager.GetComponentData<ObjectData>(trailerPrefab).m_Archetype,trailers);t.Trailer=trailers[0];
                EntityManager.SetComponentData(t.Trailer,new PrefabRef(trailerPrefab));
                EntityManager.SetComponentData(t.Trailer,EntityManager.GetComponentData<Transform>(t.Source));
                EntityManager.SetComponentData(t.Trailer,new Controller(t.Van));
                EntityManager.SetComponentData(t.Trailer,new PseudoRandomSeed(ref random));
                EntityManager.SetComponentData(t.Trailer,new VanProbeVehicle {SessionToken=t.Token});
                EntityManager.AddComponentData(t.Trailer,new CityBikesTrailer {Token=t.Token});
                EntityManager.AddComponentData(t.Trailer,new TripSource(t.Source));EntityManager.AddComponent<Unspawned>(t.Trailer);
                var layout=EntityManager.HasBuffer<LayoutElement>(t.Van)?EntityManager.GetBuffer<LayoutElement>(t.Van):EntityManager.AddBuffer<LayoutElement>(t.Van);
                layout.Clear();layout.Add(new LayoutElement(t.Van));layout.Add(new LayoutElement(t.Trailer));
            }
            Delete(t.Request);t.Request=Entity.Null;t.State=1;return;
        }
        if(!Live(t.Van)) { DeleteAssembly(t);Fail(t,"Van disappeared");return; }
        if(EntityManager.HasComponent<Created>(t.Van)||EntityManager.HasComponent<TripSource>(t.Van))return;
        var owner=EntityManager.GetComponentData<PathOwner>(t.Van);
        var current=EntityManager.GetComponentData<CarCurrentLane>(t.Van);
        if(VehicleUtils.PathfindFailed(owner))
        {
            // Native postal AI retires a Stuck car rather than resubmitting its latched flag.
            // Our manifest remains at LastPosition and is recovered by another physical van.
            if(VehicleUtils.IsStuck(owner)) DeleteAssembly(t);
            Fail(t,VehicleUtils.IsStuck(owner)?"Native vehicle stuck; cargo retained for roadside recovery":"Native path failed");return;
        }
        if((owner.m_State&(PathFlags.Obsolete|PathFlags.DivertObsolete|PathFlags.CachedObsolete))!=0) { Fail(t,"Native path obsolete");return; }
        // Native SetupPathfind preserves Updated while setting Pending. The buffer may
        // still describe the previous destination until the replacement result arrives.
        if((owner.m_State&(PathFlags.Updated|PathFlags.Pending))==(PathFlags.Updated|PathFlags.Pending))
            DeferredPendingUpdates++;
        if((owner.m_State&(PathFlags.Updated|PathFlags.Pending))==PathFlags.Updated)
        {
            if(!CaptureEndpoint(t,t.Van)) { Fail(t,"Updated endpoint invalid");return; }
            VehicleUtils.ResetUpdatedPath(ref owner);
            PathUtils.ResetPath(ref current,EntityManager.GetBuffer<PathElement>(t.Van),GetComponentLookup<SlaveLane>(true),GetComponentLookup<Owner>(true),GetBufferLookup<Game.Net.SubLane>(true));
            current.m_LaneFlags &= ~Game.Vehicles.CarLaneFlags.Checked;
            EntityManager.SetComponentData(t.Van,owner);EntityManager.SetComponentData(t.Van,current);
        }
        using(var commands=new EntityCommandBuffer(Allocator.Temp))
        {VehicleUtils.CheckUnspawned(0,t.Van,current,EntityManager.HasComponent<Unspawned>(t.Van),commands.AsParallelWriter());commands.Playback(EntityManager);}
        if(EntityManager.HasComponent<Unspawned>(t.Van))return;
        var position=EntityManager.GetComponentData<Transform>(t.Van).m_Position;
        if(t.Spawned)
        {
            var delta=math.distance(position,t.LastPosition);
            if(!math.isfinite(delta)||delta>500) {Fail(t,"Movement discontinuity");return;}
            t.Distance+=delta;
        }
        t.Spawned=true;t.LastPosition=position;t.LastSample=frame;
        if(VehicleUtils.PathEndReached(current)&&(owner.m_State&PathFlags.Pending)==0)
        {
            t.State=2;
            if(!Arrived(t))Fail(t,"Arrived at invalid or moved target");
        }
    }
    public void Serialize<TWriter>(TWriter w) where TWriter:IWriter
    {
        w.Write(4);w.Write(_trips.Count);
        foreach(var t in _trips.Values)
        {
            w.Write(t.Id);w.Write(t.Error);w.Write(t.Source);w.Write(t.Target);w.Write(t.Van);w.Write(t.Token);
            w.Write(t.State);w.Write(t.Distance);w.Write(t.LastPosition);w.Write(t.Spawned);
            w.Write(t.Progress.Known);w.Write(t.Progress.Frame);w.Write(new float3(t.Progress.X,t.Progress.Y,t.Progress.Z));
            w.Write(t.Heavy);w.Write(t.Trailer);w.Write(t.LoadingPoint);
        }
    }
    public void Deserialize<TReader>(TReader r) where TReader:IReader
    {
        _trips.Clear();_recoveryLaneRetry.Clear();r.Read(out int schema);if(schema<1||schema>4)throw new InvalidOperationException("Unsupported van schema");
        r.Read(out int count);if(count<0||count>256)throw new InvalidOperationException("Invalid van count");
        for(var n=0;n<count;n++)
        {
            var t=new DistributionTrip();r.Read(out t.Id);r.Read(out t.Error);r.Read(out t.Source);r.Read(out t.Target);r.Read(out t.Van);r.Read(out t.Token);
            r.Read(out t.State);r.Read(out t.Distance);r.Read(out t.LastPosition);r.Read(out t.Spawned);
            if(schema>=2){r.Read(out bool known);r.Read(out uint progressFrame);r.Read(out float3 anchor);t.Progress.Restore(known,progressFrame,anchor.x,anchor.y,anchor.z);}
            if(schema>=3){r.Read(out t.Heavy);r.Read(out t.Trailer);}
            if(schema>=4)r.Read(out t.LoadingPoint);
            t.Reload=true;_trips.Add(t.Id,t);
        }
    }
}
