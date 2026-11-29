using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;
using Game;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
namespace Bikeshareprototype;
public partial class HeavyCollectorPrefabSystem : GameSystemBase
{
    internal const string TractorName="CityBikes_CollectionTractor",TrailerName="CityBikes_CollectionTrailer";
    private PrefabSystem _prefabs=null!;
    private EntityQuery _tractors,_trailers;
    private bool _registered;
    internal ObjectGeometryPrefab? ContainerPrefab {get;private set;}
    internal float3 ContainerOffset {get;private set;}
    internal float3 ContainerMin {get;private set;}
    internal float3 ContainerMax {get;private set;}
    private Entity _tractorEntity,_trailerEntity;
    protected override void OnCreate()
    {
        base.OnCreate();_prefabs=World.GetOrCreateSystemManaged<PrefabSystem>();
        _tractors=GetEntityQuery(ComponentType.ReadOnly<CarTractorData>(),ComponentType.ReadOnly<DeliveryTruckData>(),ComponentType.ReadOnly<ObjectData>());
        _trailers=GetEntityQuery(ComponentType.ReadOnly<CarTrailerData>(),ComponentType.ReadOnly<DeliveryTruckData>(),ComponentType.ReadOnly<ObjectData>());
    }
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose,GameMode mode)
    {base.OnGamePreload(purpose,mode);_tractorEntity=_trailerEntity=Entity.Null;}
    protected override void OnUpdate()
    {
        if(_registered)return;
        if(ContainerPrefab==null)
        {
            using var geometryQuery=EntityManager.CreateEntityQuery(ComponentType.ReadOnly<PrefabData>(),ComponentType.ReadOnly<ObjectGeometryData>());
            using var geometry=geometryQuery.ToEntityArray(Allocator.Temp);
            foreach(var entity in geometry)
                if(_prefabs.GetPrefab<PrefabBase>(entity) is ObjectGeometryPrefab candidate&&candidate.isBuiltin&&candidate.name=="TruckTrailer02_Container01")
                {ContainerPrefab=candidate;break;}
        }
        if(ContainerPrefab==null)return;
        using var tractors=_tractors.ToEntityArray(Allocator.Temp);using var trailers=_trailers.ToEntityArray(Allocator.Temp);
        foreach(var head in tractors)
        {
            var source=_prefabs.GetPrefab<CarPrefab>(head);
            if(source==null||!source.isBuiltin||EntityManager.GetComponentData<CarTractorData>(head).m_TrailerType!=CarTrailerType.Semi)continue;
            foreach(var tail in trailers)
            {
                var body=_prefabs.GetPrefab<CarTrailerPrefab>(tail);
                if(body==null||!body.isBuiltin||body.m_TrailerType!=CarTrailerType.Semi)continue;
                // Prefer an enclosed goods trailer, never a tanker/logging/flatbed load.
                if((EntityManager.GetComponentData<DeliveryTruckData>(tail).m_TransportedResources&Game.Economy.Resource.Furniture)==0)continue;
                var trailer=(CarTrailerPrefab)body.Clone(TrailerName);StripService(trailer);trailer.m_FixedTractor=null;
                AttachNativeContainer(trailer,tail);
                trailer.AddOrGetComponent<VanProbeVehicleComponent>();
                var tractor=(CarPrefab)source.Clone(TractorName);StripService(tractor);
                tractor.AddOrGetComponent<CarTractor>().m_FixedTrailer=trailer;tractor.AddOrGetComponent<VanProbeVehicleComponent>();
                if(!_prefabs.AddPrefab(trailer)||!_prefabs.AddPrefab(tractor))throw new InvalidOperationException("Could not register City Bikes articulated collector");
                _registered=true;Mod.Log.Debug("City Bikes articulated collector: "+source.name+" + "+body.name);return;
            }
        }
    }
    private void AttachNativeContainer(CarTrailerPrefab trailer,Entity original)
    {
        var container=ContainerPrefab!;
        var chassis=EntityManager.GetComponentData<ObjectGeometryData>(original).m_Bounds;
        ContainerOffset=new float3(0,1.2f,(chassis.min.z+chassis.max.z)*0.5f);
        var body=new HashSet<RenderPrefabBase>(container.m_Meshes.Select(m=>m.m_Mesh));
        var meshes=new List<ObjectMeshInfo>();
        // Clone metadata only. Stock geometry/material assets stay owned by the native renderer.
        foreach(var entry in trailer.m_Meshes)
            if(!body.Contains(entry.m_Mesh))meshes.Add(new ObjectMeshInfo{m_Mesh=entry.m_Mesh,m_Position=entry.m_Position,m_Rotation=entry.m_Rotation,m_RequireState=entry.m_RequireState});
        var min=new float3(float.PositiveInfinity);var max=new float3(float.NegativeInfinity);
        foreach(var entry in container.m_Meshes)
        {
            if(entry.m_Mesh is not RenderPrefab render)throw new InvalidOperationException("Stock container contains unsupported geometry");
            meshes.Add(new ObjectMeshInfo{m_Mesh=render,m_Position=ContainerOffset+entry.m_Position,m_Rotation=entry.m_Rotation,m_RequireState=Game.Objects.ObjectState.None});
            var bounds=render.bounds;
            for(var corner=0;corner<8;corner++)
            {
                var v=new float3((corner&1)==0?bounds.min.x:bounds.max.x,(corner&2)==0?bounds.min.y:bounds.max.y,(corner&4)==0?bounds.min.z:bounds.max.z);
                var position=ContainerOffset+entry.m_Position+math.mul(entry.m_Rotation,v);min=math.min(min,position);max=math.max(max,position);
            }
        }
        if(!math.all(math.isfinite(min))||!math.all(math.isfinite(max))||math.any(max<=min))throw new InvalidOperationException("Stock container has invalid native bounds");
        ContainerMin=min;ContainerMax=max;trailer.m_Meshes=meshes.ToArray();
        Mod.Log.Debug("City Bikes native container attached: "+container.name+"; native meshes="+trailer.m_Meshes.Length+"; min="+min+"; max="+max);
    }
    private static void StripService(PrefabBase prefab)
    {
        foreach(var c in new List<ComponentBase>(prefab.components))
            if(c.GetType().Name=="DeliveryTruck"||c.GetType().Name=="TransportVehicle"||c.GetType().Name=="ObsoleteIdentifiers")prefab.Remove(c.GetType());
    }
    internal bool TryGetReady(out Entity tractor,out Entity trailer)
    {
        if(EntityManager.Exists(_tractorEntity)&&EntityManager.Exists(_trailerEntity)&&
            EntityManager.HasComponent<ObjectGeometryData>(_tractorEntity)&&EntityManager.HasComponent<ObjectGeometryData>(_trailerEntity))
        {tractor=_tractorEntity;trailer=_trailerEntity;return true;}
        tractor=trailer=Entity.Null;
        using var query=EntityManager.CreateEntityQuery(ComponentType.ReadOnly<PrefabData>(),ComponentType.ReadOnly<ObjectData>());
        using var candidates=query.ToEntityArray(Allocator.Temp);
        foreach(var e in candidates)
        {
            var name=_prefabs.GetPrefab<PrefabBase>(e).name;
            if(name==TractorName)tractor=e;else if(name==TrailerName)trailer=e;
        }
        _tractorEntity=tractor;_trailerEntity=trailer;
        return tractor!=Entity.Null&&trailer!=Entity.Null&&EntityManager.HasComponent<ObjectGeometryData>(tractor)&&EntityManager.HasComponent<ObjectGeometryData>(trailer);
    }
}
