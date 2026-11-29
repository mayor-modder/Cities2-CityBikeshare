using System;
using System.Collections.Generic;
using Game;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.SceneFlow;
using Game.Citizens;
using Game.Creatures;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
namespace Bikeshareprototype;

// Native graph projections only. Physical lanes and all saved prefab identities remain unchanged.
public sealed partial class StationGarageAccessSystem : GameSystemBase
{
    private readonly Dictionary<JobHandle,NativeList<GarageProjectionResult>> _work = new();
    private readonly HashSet<JobHandle> _queued = new();
    private readonly List<JobHandle> _finished = new();

    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose,GameMode mode)
    {
        base.OnGamePreload(purpose,mode);
        ReleaseWork();
        World.GetOrCreateSystemManaged<BikeshareProbeSystem>().ResetGarageAccess();
    }

    protected override void OnDestroy()
    {
        ReleaseWork();
        base.OnDestroy();
    }

    private void ReleaseWork()
    {
        foreach (var work in _work)
        {
            work.Key.Complete();
            work.Value.Dispose();
        }
        _work.Clear();
    }

    protected override void OnUpdate()
    {
        var service = World.GetOrCreateSystemManaged<BikeshareProbeSystem>();
        try { ProjectQueuedActions(service); }
        catch (Exception error) { service.GarageWarning(Entity.Null,error.ToString()); }
    }

    private void ProjectQueuedActions(BikeshareProbeSystem service)
    {
        service.DiscoverGarages();
        var queue = World.GetOrCreateSystemManaged<PathfindQueueSystem>();
        var creates = queue.GetCreateActions();
        var updates = queue.GetUpdateActions();
        _queued.Clear();
        if (creates.m_NextIndex < creates.m_Items.Count || updates.m_NextIndex < updates.m_Items.Count)
        {
            var projection = new GarageProjection {
                StationPrefabs = World.GetOrCreateSystemManaged<BikeshareStationPrefabSystem>().RegisteredEntities(),
                Garages = GetComponentLookup<GarageLane>(true), Connections = GetComponentLookup<ConnectionLane>(true),
                Owners = GetComponentLookup<Owner>(true), Prefabs = GetComponentLookup<Game.Prefabs.PrefabRef>(true),
                Deleted = GetComponentLookup<Deleted>(true)
            };
            var readers = Dependency;
            for (int a=creates.m_NextIndex; a<creates.m_Items.Count; a++)
            {
                var item = creates.m_Items[a];
                if (NeedsProjection(item.m_Dependencies, projection.StationPrefabs.Length))
                {
                    projection.Results = new NativeList<GarageProjectionResult>(Allocator.Persistent);
                    var job = new ProjectGarageCreates { Rows = item.m_Action.m_CreateData, Projection = projection };
                    item.m_Dependencies = ScheduleProjection(job,projection.Results,readers,item.m_Dependencies);
                    creates.m_Items[a] = item;
                }
                _queued.Add(item.m_Dependencies);
            }
            for (int a=updates.m_NextIndex; a<updates.m_Items.Count; a++)
            {
                var item = updates.m_Items[a];
                if (NeedsProjection(item.m_Dependencies, projection.StationPrefabs.Length))
                {
                    projection.Results = new NativeList<GarageProjectionResult>(Allocator.Persistent);
                    var job = new ProjectGarageUpdates { Rows = item.m_Action.m_UpdateData, Projection = projection };
                    item.m_Dependencies = ScheduleProjection(job,projection.Results,readers,item.m_Dependencies);
                    updates.m_Items[a] = item;
                }
                _queued.Add(item.m_Dependencies);
            }
        }

        // The native queue retains our handle while it waits. Consume each report once, after handoff.
        _finished.Clear();
        foreach (var work in _work)
        {
            if (_queued.Contains(work.Key) || !work.Key.IsCompleted) continue;
            _finished.Add(work.Key);
        }
        foreach (var handle in _finished)
        {
            handle.Complete();
            var results = _work[handle];
            _work.Remove(handle);
            try { foreach (var result in results) service.RecordGarageProjection(result); }
            finally { results.Dispose(); }
        }
        service.ReviewGarageApproaches();
    }

    private bool NeedsProjection(JobHandle dependency,int prefabCount) => prefabCount > 0 && !_work.ContainsKey(dependency);

    private JobHandle ScheduleProjection<T>(T job,NativeList<GarageProjectionResult> results,
        JobHandle readers,JobHandle producer) where T : struct,IJob
    {
        JobHandle handle;
        try { handle = job.Schedule(JobHandle.CombineDependencies(readers,producer)); }
        catch { results.Dispose(); throw; }
        _work.Add(handle,results);
        Dependency = JobHandle.CombineDependencies(Dependency,handle);
        return handle;
    }
}
public partial class BikeshareProbeSystem
{
    private readonly HashSet<Entity> _garageDiscovered=new HashSet<Entity>();
    private readonly HashSet<Entity> _garageProtected=new HashSet<Entity>();
    private readonly HashSet<Entity> _garageReview=new HashSet<Entity>();
    private readonly HashSet<Entity> _garageWarnings=new HashSet<Entity>();
    private uint _garageDiscoveryFrame;
    internal void ResetGarageAccess()
    {_garageDiscovered.Clear();_garageProtected.Clear();_garageReview.Clear();_garageWarnings.Clear();_garageDiscoveryFrame=0;}
    internal void DiscoverGarages()
    {
        var frame=_simulation.frameIndex;
        if(_garageDiscoveryFrame!=0 && frame-_garageDiscoveryFrame<1024)return;
        using var lanes=_garages.ToEntityArray(Allocator.Temp);
        foreach(var lane in lanes)
            if(IsCityBikesGarage(lane)&&_garageDiscovered.Add(lane)&&!EntityManager.HasComponent<PathfindUpdated>(lane))
                EntityManager.AddComponent<PathfindUpdated>(lane);
        _garageDiscoveryFrame=frame;
    }

    internal void RecordGarageProjection(GarageProjectionResult result)
    {
        if (!Live(result.Lane)) return;
        if (!result.Supported) GarageWarning(result.Lane,"Unsupported native garage edge layout; original routing retained");
        else if (_garageProtected.Add(result.Lane)) _garageReview.Add(result.Lane);
    }
    internal void GarageWarning(Entity lane,string reason)
    {if(_garageWarnings.Add(lane))Mod.Log.Warn("City Bikes indoor parking projection unavailable for "+ProbeJournal.Key(lane)+": "+reason);}
    internal void ReviewGarageApproaches()
    {
        if(_garageReview.Count==0)return;
        using var query=EntityManager.CreateEntityQuery(ComponentType.ReadOnly<PathOwner>(),ComponentType.ReadOnly<PathElement>(),ComponentType.Exclude<Deleted>(),ComponentType.Exclude<Game.Tools.Temp>());
        using var owners=query.ToEntityArray(Allocator.Temp);
        foreach(var owner in owners)
        {
            var bike=owner;
            if(EntityManager.HasComponent<Resident>(owner))
            {
                var citizen=EntityManager.GetComponentData<Resident>(owner).m_Citizen;
                if(!Live(citizen)||!EntityManager.HasComponent<BicycleOwner>(citizen))continue;
                bike=EntityManager.GetComponentData<BicycleOwner>(citizen).m_Bicycle;
            }
            if(!Live(bike)||!EntityManager.HasComponent<PersonalCar>(bike))continue;
            var keeper=EntityManager.GetComponentData<PersonalCar>(bike).m_Keeper;
            if(!Live(keeper)||!EntityManager.HasComponent<BicycleOwner>(keeper)||EntityManager.GetComponentData<BicycleOwner>(keeper).m_Bicycle!=bike)continue;
            var parkedLane=EntityManager.HasComponent<ParkedCar>(bike)?EntityManager.GetComponentData<ParkedCar>(bike).m_Lane:Entity.Null;
            var currentLane=EntityManager.HasComponent<CarCurrentLane>(bike)?EntityManager.GetComponentData<CarCurrentLane>(bike).m_Lane:Entity.Null;
            var path=EntityManager.GetComponentData<PathOwner>(owner);var elements=EntityManager.GetBuffer<PathElement>(owner,true);
            var first=Math.Max(0,path.m_ElementIndex);
            for(var i=first;i<elements.Length;i++)
            {
                var step=elements[i];
                if(i==first&&(step.m_Target==parkedLane||step.m_Target==currentLane))continue;
                if(_garageReview.Contains(step.m_Target)&&StationGarageRouting.IsParkingApproach(step.m_TargetDelta.x,step.m_TargetDelta.y))
                {path.m_State|=PathFlags.Obsolete;EntityManager.SetComponentData(owner,path);break;}
            }
        }
        _garageReview.Clear();
    }
}
