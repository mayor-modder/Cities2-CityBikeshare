using System.Collections.Generic;
using System.Linq;
using Game;
using Game.Common;
using Game.Prefabs;
using Game.Rendering;
using Game.SceneFlow;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace Bikeshareprototype;

// Only our vehicle instances. Native materials, geometry and hover state are untouched.
public partial class CityBikesPaintSystem : GameSystemBase
{
    private EntityQuery _vans;
    private float _nextStatus;
    private string? _statusPath;
    private bool _statusWarning;
    protected override void OnCreate()
    {
        base.OnCreate();
        // Probe tags are transient. Saved collector ownership must also reach the painter.
        _vans=GetEntityQuery(new EntityQueryDesc
        {
            All=new[] {ComponentType.ReadOnly<MeshColor>()},
            Any=new[] {ComponentType.ReadOnly<CityBikesVan>(),ComponentType.ReadOnly<CityBikesTrailer>(),ComponentType.ReadOnly<VanProbeVehicle>()},
            None=new[] {ComponentType.ReadOnly<Deleted>(),ComponentType.ReadOnly<Game.Tools.Temp>()}
        });
    }
    protected override void OnUpdate()
    {
        if(GameManager.instance.gameMode!=GameMode.Game)return;
        // Run after native MeshColorSystem: its custom-color path collapses the buffer
        // to one entry, while native BatchDataSystem still uses every mesh's index.
        _vans.CompleteDependency();
        using var vans=_vans.ToEntityArray(Allocator.Temp);
        var changed=new List<Entity>();
        var colors=new ColorSet(new Color(0.018f,0.018f,0.018f,1));
        foreach(var vehicle in vans.Concat(World.GetOrCreateSystemManaged<BikeshareProbeSystem>().SharedBikeEntities))
        {
            if(!EntityManager.Exists(vehicle)||EntityManager.HasComponent<Deleted>(vehicle)||
                EntityManager.HasComponent<Game.Tools.Temp>(vehicle)||!EntityManager.HasBuffer<MeshColor>(vehicle))continue;
            // Keep the saved custom-paint intent, but repair the per-mesh render layout
            // after every native repaint, including hover, visibility and load updates.
            var custom=EntityManager.HasBuffer<CustomMeshColor>(vehicle)?EntityManager.GetBuffer<CustomMeshColor>(vehicle):EntityManager.AddBuffer<CustomMeshColor>(vehicle);
            if(custom.Length!=1||!Black(custom[0].m_ColorSet,colors))
            {custom.Clear();custom.Add(new CustomMeshColor{m_ColorSet=colors});}
            EntityManager.SetComponentEnabled<CustomMeshColor>(vehicle,true);
            var mesh=EntityManager.GetBuffer<MeshColor>(vehicle);
            var required=RequiredSlots(vehicle,mesh.Length);
            var repaint=mesh.Length<required;
            for(var i=0;i<mesh.Length&&!repaint;i++)repaint=!Black(mesh[i].m_ColorSet,colors);
            if(!repaint)continue;
            mesh.ResizeUninitialized(required);
            for(var i=0;i<mesh.Length;i++)mesh[i]=new MeshColor{m_ColorSet=colors};
            changed.Add(vehicle);
        }
        WriteStatus(vans,changed);
        if(changed.Count==0)return;
        // PreCullingSystem has already captured this frame's update markers. Notify
        // the color upload directly through its public, dependency-guarded data API.
        var culling=World.GetOrCreateSystemManaged<PreCullingSystem>();
        var data=culling.GetCullingData(false,out var dependencies);dependencies.Complete();
        foreach(var vehicle in changed)
        {
            if(!EntityManager.HasComponent<CullingInfo>(vehicle))continue;
            var index=EntityManager.GetComponentData<CullingInfo>(vehicle).m_CullingIndex;
            if(index<=0||index>=data.Length)continue;
            var row=data[index];if(row.m_Entity!=vehicle)continue;
            row.m_Flags|=PreCullingFlags.ColorsUpdated;data[index]=row;
        }
        culling.AddCullingDataWriter(default);
    }
    // Opt-in, bounded evidence for saved-marker coverage and multi-mesh paint repairs.
    // A diagnostics write failure must never interrupt rendering.
    private void WriteStatus(NativeArray<Entity> collectors,List<Entity> changed)
    {
        if(!CityBikesDiagnostics.Enabled||UnityEngine.Time.unscaledTime<_nextStatus)return;
        _nextStatus=UnityEngine.Time.unscaledTime+2;
        try
        {
            var rows=new List<string>();var missingProbe=0;
            foreach(var vehicle in collectors)
            {
                var probe=EntityManager.HasComponent<VanProbeVehicle>(vehicle);
                if(!probe)missingProbe++;
                if(rows.Count>=16)continue;
                var van=EntityManager.HasComponent<CityBikesVan>(vehicle);
                var trailer=EntityManager.HasComponent<CityBikesTrailer>(vehicle);
                var slots=EntityManager.GetBuffer<MeshColor>(vehicle,true).Length;
                var custom=EntityManager.HasBuffer<CustomMeshColor>(vehicle)?EntityManager.GetBuffer<CustomMeshColor>(vehicle,true).Length:0;
                var customEnabled=EntityManager.HasBuffer<CustomMeshColor>(vehicle)&&EntityManager.IsComponentEnabled<CustomMeshColor>(vehicle);
                var batches=EntityManager.HasBuffer<MeshBatch>(vehicle)?EntityManager.GetBuffer<MeshBatch>(vehicle,true).Length:0;
                rows.Add($"{VanProbeJournal.Key(vehicle)} van={van} trailer={trailer} probe={probe} mesh={slots} required={RequiredSlots(vehicle,slots)} custom={custom}/{customEnabled} batches={batches} repaired={changed.Contains(vehicle)}");
            }
            if(_statusPath==null)
            {
                var folder=System.IO.Path.GetFullPath(System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                    "..","LocalLow","Colossal Order","Cities Skylines II","ModsSettings","BikesharePrototype"));
                System.IO.Directory.CreateDirectory(folder);_statusPath=System.IO.Path.Combine(folder,"paint-status.txt");
            }
            var frame=World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>().frameIndex;
            System.IO.File.WriteAllText(_statusPath,$"frame={frame}; collectors={collectors.Length}; missingProbe={missingProbe}; sampled={rows.Count}\n"+string.Join("\n",rows)+"\n");
        }
        catch(System.Exception error)
        {
            if(!_statusWarning){_statusWarning=true;Mod.Log.Warn("City Bikes paint diagnostics unavailable: "+error.Message);}
        }
    }
    private static bool Black(ColorSet actual,ColorSet expected)=>actual.m_Channel0.Equals(expected.m_Channel0)&&
        actual.m_Channel1.Equals(expected.m_Channel1)&&actual.m_Channel2.Equals(expected.m_Channel2);
    private int RequiredSlots(Entity vehicle,int current)
    {
        var prefabMeshes=0;var lastBatch=-1;var groupEnd=0;
        var prefab=EntityManager.HasComponent<PrefabRef>(vehicle)?EntityManager.GetComponentData<PrefabRef>(vehicle).m_Prefab:Entity.Null;
        if(EntityManager.Exists(prefab)&&EntityManager.HasBuffer<SubMesh>(prefab))prefabMeshes=EntityManager.GetBuffer<SubMesh>(prefab,true).Length;
        if(EntityManager.HasBuffer<MeshGroup>(vehicle)&&EntityManager.Exists(prefab)&&EntityManager.HasBuffer<SubMeshGroup>(prefab))
        {
            var groups=EntityManager.GetBuffer<MeshGroup>(vehicle,true);var definitions=EntityManager.GetBuffer<SubMeshGroup>(prefab,true);
            foreach(var group in groups)
                if(group.m_SubMeshGroup<definitions.Length)
                {var range=definitions[group.m_SubMeshGroup].m_SubMeshRange;groupEnd=System.Math.Max(groupEnd,group.m_ColorOffset+range.y-range.x);}
        }
        if(EntityManager.HasBuffer<MeshBatch>(vehicle))
        {
            var batches=EntityManager.GetBuffer<MeshBatch>(vehicle,true);
            var groups=EntityManager.HasBuffer<MeshGroup>(vehicle)?EntityManager.GetBuffer<MeshGroup>(vehicle,true):default;
            foreach(var batch in batches)
            {
                var offset=groups.IsCreated&&batch.m_MeshGroup<groups.Length?groups[batch.m_MeshGroup].m_ColorOffset:0;
                lastBatch=System.Math.Max(lastBatch,batch.m_MeshIndex+offset);
            }
        }
        return PaintBufferPolicy.RequiredSlots(current,prefabMeshes,lastBatch,groupEnd);
    }
}
