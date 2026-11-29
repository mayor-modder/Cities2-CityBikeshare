using System;
using System.Collections.Generic;
using Game.Common;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Transform=Game.Objects.Transform;
namespace Bikeshareprototype;

public partial class CityBikesBrandingSystem
{
    private readonly Dictionary<Entity,Vector3> _signOffsets=new Dictionary<Entity,Vector3>();
    private void RefreshSignOffset(Entity building,Entity prefab,GameObject sign)
    {
        var lot=EntityManager.GetComponentData<BuildingData>(prefab).m_LotSize;
        var offset=new Vector3(lot.x*4-0.65f+_control.signSideOffset,0,_control.signFrontOffset);
        var model=OptionalPrefabLookup.Resolve(()=>_prefabs.TryGetPrefab<PrefabBase>(prefab,out var candidate)?candidate:null);
        // Preserve approved placement on the other five retained station models.
        if(model?.name!="BikesharePrototype_BicycleParkingHall02")
        {_signOffsets[building]=offset;sign.SetActive(true);return;}
        var transform=EntityManager.GetComponentData<Transform>(building);
        var front=Game.Buildings.BuildingUtils.CalculateFrontPosition(transform,lot.y);
        var inverse=math.inverse(transform.m_Rotation);
        var hedges=new List<SignHedgeBounds>();var visited=new HashSet<Entity>();
        var pending=new Stack<(Entity Entity,int Depth)>();pending.Push((building,0));
        var complete=true;
        while(pending.Count>0)
        {
            var item=pending.Pop();var entity=item.Entity;
            if(!EntityManager.Exists(entity)||!visited.Add(entity)||EntityManager.HasComponent<Deleted>(entity))continue;
            if(visited.Count>1024||item.Depth>8){complete=false;break;}
            if(entity!=building&&EntityManager.HasComponent<PrefabRef>(entity)&&EntityManager.HasComponent<Transform>(entity))
            {
                var reference=EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab;
                var decoration=OptionalPrefabLookup.Resolve(()=>_prefabs.TryGetPrefab<PrefabBase>(reference,out var candidate)?candidate:null);
                if(decoration!=null&&decoration.name.IndexOf("hedge",StringComparison.OrdinalIgnoreCase)>=0)
                {
                    if(!EntityManager.HasComponent<ObjectGeometryData>(reference)){complete=false;break;}
                    var bounds=EntityManager.GetComponentData<ObjectGeometryData>(reference).m_Bounds;
                    var child=EntityManager.GetComponentData<Transform>(entity);
                    var min=new float3(float.PositiveInfinity);var max=new float3(float.NegativeInfinity);
                    // Rotate all corners into the station frontage frame. Comparing
                    // world AABBs would move signs incorrectly on rotated facilities.
                    for(var corner=0;corner<8;corner++)
                    {
                        var point=new float3((corner&1)==0?bounds.min.x:bounds.max.x,
                            (corner&2)==0?bounds.min.y:bounds.max.y,(corner&4)==0?bounds.min.z:bounds.max.z);
                        var local=math.mul(inverse,child.m_Position+math.mul(child.m_Rotation,point)-front);
                        min=math.min(min,local);max=math.max(max,local);
                    }
                    hedges.Add(new SignHedgeBounds(min.x,min.z,max.x,max.z));
                }
            }
            if(EntityManager.HasBuffer<Game.Objects.SubObject>(entity))
                foreach(var child in EntityManager.GetBuffer<Game.Objects.SubObject>(entity,true))pending.Push((child.m_SubObject,item.Depth+1));
        }
        var scale=_control.signHeight/(_signMax.y-_signMin.y);
        var halfWidth=math.max(math.abs(_signMin.x),math.abs(_signMax.x))*scale+0.15f;
        var halfDepth=math.max(math.abs(_signMin.z),math.abs(_signMax.z))*scale+0.15f;
        var side=offset.x;
        var clear=complete&&StationSignPlacement.TryPlace(offset.x,offset.z,lot.x*4,halfWidth,halfDepth,hedges,out side);
        if(clear)offset.x=side;
        _signOffsets[building]=offset;sign.SetActive(clear);
    }
}
