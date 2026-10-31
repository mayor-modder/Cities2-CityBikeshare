using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game.Common;
using Game.Net;
using Game.Routes;
using Game.Vehicles;
using Unity.Entities;
using Unity.Mathematics;
using Transform=Game.Objects.Transform;
using NetCarLane=Game.Net.CarLane;
using NetCarFlags=Game.Net.CarLaneFlags;
namespace Bikeshareprototype;

public struct CityBikesLoadingPoint : IComponentData,ISerializable
{
    public int Token;
    public void Serialize<TWriter>(TWriter w) where TWriter:IWriter=>w.Write(Token);
    public void Deserialize<TReader>(TReader r) where TReader:IReader=>r.Read(out Token);
}
public partial class DistributionVanSystem
{
    private struct LoadingStop {public Entity Road,Lane;public float Delta,Walk;public float3 Position;}
    private Entity AccessRoad(Entity entity)
    {
        var seen=new HashSet<Entity>();
        for(var n=0;n<16&&Live(entity)&&seen.Add(entity);n++)
        {
            if(EntityManager.HasComponent<Game.Net.Edge>(entity)&&EntityManager.HasComponent<Curve>(entity))return entity;
            if(EntityManager.HasComponent<Game.Buildings.Building>(entity))return EntityManager.GetComponentData<Game.Buildings.Building>(entity).m_RoadEdge;
            if(!EntityManager.HasComponent<Owner>(entity))break;
            entity=EntityManager.GetComponentData<Owner>(entity).m_Owner;
        }
        return Entity.Null;
    }
    private bool LoadingLane(Entity lane)
    {
        if(!Live(lane)||!EntityManager.HasComponent<NetCarLane>(lane)||!EntityManager.HasComponent<Curve>(lane))return false;
        var car=EntityManager.GetComponentData<NetCarLane>(lane);
        return car.m_AccessRestriction==Entity.Null&&(car.m_Flags&(NetCarFlags.Highway|NetCarFlags.Forbidden|NetCarFlags.PublicOnly|NetCarFlags.Runway))==0;
    }
    private bool WalkableRoad(Entity road)
    {
        if(!Live(road)||!EntityManager.HasComponent<Game.Net.Edge>(road)||!EntityManager.HasComponent<Curve>(road)||!EntityManager.HasBuffer<SubLane>(road))return false;
        var pedestrian=false;
        foreach(var entry in EntityManager.GetBuffer<SubLane>(road,true))
        {
            var lane=entry.m_SubLane;
            if(!Live(lane))continue;
            if(EntityManager.HasComponent<NetCarLane>(lane)&&(EntityManager.GetComponentData<NetCarLane>(lane).m_Flags&NetCarFlags.Highway)!=0)return false;
            if(EntityManager.HasComponent<PedestrianLane>(lane))pedestrian=true;
        }
        return pedestrian;
    }
    private void ConsiderLoadingRoad(Entity road,float3 entry,float walked,ref LoadingStop best)
    {
        if(!EntityManager.HasBuffer<SubLane>(road))return;
        foreach(var sub in EntityManager.GetBuffer<SubLane>(road,true))
        {
            var lane=sub.m_SubLane;
            if(!LoadingLane(lane)||EntityManager.HasComponent<SlaveLane>(lane))continue;
            var curve=EntityManager.GetComponentData<Curve>(lane);
            MathUtils.Distance(curve.m_Bezier,entry,out var delta);
            // Keep the stop inside the edge, rather than on the junction connector.
            var margin=math.min(0.25f,8f/math.max(1,curve.m_Length));delta=math.clamp(delta,margin,1-margin);
            var point=MathUtils.Position(curve.m_Bezier,delta);
            var walk=walked+math.distance(entry,point);
            if(!DistributionPolicy.ValidLoadingAccess(false,true,walk)||walk>=best.Walk)continue;
            best=new LoadingStop{Road=road,Lane=lane,Delta=delta,Position=point,Walk=walk};
        }
    }
    internal bool CanCollectFrom(Entity bike)=>TryLoadingStop(bike,out _);
    private bool TryLoadingStop(Entity bike,out LoadingStop best)
    {
        best=new LoadingStop{Walk=float.PositiveInfinity};
        if(!Live(bike)||!EntityManager.HasComponent<ParkedCar>(bike)||!EntityManager.HasComponent<Transform>(bike))return false;
        var road=AccessRoad(EntityManager.GetComponentData<ParkedCar>(bike).m_Lane);
        if(!Live(road)||!EntityManager.HasComponent<Game.Net.Edge>(road)||!EntityManager.HasComponent<Curve>(road))return false;
        var position=EntityManager.GetComponentData<Transform>(bike).m_Position;
        ConsiderLoadingRoad(road,position,0,ref best);
        if(!WalkableRoad(road))return best.Lane!=Entity.Null;
        var edge=EntityManager.GetComponentData<Game.Net.Edge>(road);var curve=EntityManager.GetComponentData<Curve>(road);
        var offset=MathUtils.Distance(curve.m_Bezier,position,out var delta);
        var pending=new List<(Entity Node,float Cost)> { (edge.m_Start,offset+curve.m_Length*delta),(edge.m_End,offset+curve.m_Length*(1-delta)) };
        var distances=new Dictionary<Entity,float>();var examined=0;
        while(pending.Count>0&&examined++<128)
        {
            var next=0;for(var n=1;n<pending.Count;n++)if(pending[n].Cost<pending[next].Cost)next=n;
            var item=pending[next];pending.RemoveAt(next);
            if(item.Cost>200||item.Cost>=best.Walk||!Live(item.Node)||!EntityManager.HasComponent<Game.Net.Node>(item.Node))continue;
            if(distances.TryGetValue(item.Node,out var known)&&known<=item.Cost)continue;distances[item.Node]=item.Cost;
            if(!EntityManager.HasBuffer<ConnectedEdge>(item.Node))continue;
            var entry=EntityManager.GetComponentData<Game.Net.Node>(item.Node).m_Position;
            foreach(var connected in EntityManager.GetBuffer<ConnectedEdge>(item.Node,true))
            {
                var candidate=connected.m_Edge;if(!WalkableRoad(candidate))continue;
                ConsiderLoadingRoad(candidate,entry,item.Cost,ref best);
                var e=EntityManager.GetComponentData<Game.Net.Edge>(candidate);var other=e.m_Start==item.Node?e.m_End:e.m_Start;
                var cost=item.Cost+EntityManager.GetComponentData<Curve>(candidate).m_Length;
                if(cost<=200&&cost<best.Walk)pending.Add((other,cost));
            }
        }
        return best.Lane!=Entity.Null;
    }
    private void DeleteLoadingPoint(DistributionTrip trip)
    {
        if(Live(trip.LoadingPoint)&&EntityManager.HasComponent<CityBikesLoadingPoint>(trip.LoadingPoint)&&EntityManager.GetComponentData<CityBikesLoadingPoint>(trip.LoadingPoint).Token==trip.Token)Delete(trip.LoadingPoint);
        trip.LoadingPoint=Entity.Null;
    }
    private bool SetupLoadingPoint(DistributionTrip trip,out Entity target)
    {
        target=trip.Target;DeleteLoadingPoint(trip);
        if(!EntityManager.HasComponent<ParkedCar>(trip.Target))return true;
        if(!TryLoadingStop(trip.Target,out var stop))return false;
        target=EntityManager.CreateEntity(typeof(Transform),typeof(AccessLane),typeof(CityBikesLoadingPoint));
        EntityManager.SetComponentData(target,new Transform(stop.Position,quaternion.identity));
        EntityManager.SetComponentData(target,new AccessLane(stop.Lane,stop.Delta));
        EntityManager.SetComponentData(target,new CityBikesLoadingPoint{Token=trip.Token});trip.LoadingPoint=target;
        Mod.Log.Info($"Bikeshare loading access: bike={ProbeJournal.Key(trip.Target)} road={ProbeJournal.Key(stop.Road)} lane={ProbeJournal.Key(stop.Lane)} walk={stop.Walk:F1}m; highway=False");
        return true;
    }
    internal bool PickupAccessProof(DistributionTrip trip,Entity bike,out float walk,out Entity road)
    {
        walk=-1;road=Entity.Null;
        if(!Live(trip.LoadingPoint)||!EntityManager.HasComponent<CityBikesLoadingPoint>(trip.LoadingPoint)||EntityManager.GetComponentData<CityBikesLoadingPoint>(trip.LoadingPoint).Token!=trip.Token||!EntityManager.HasComponent<AccessLane>(trip.LoadingPoint)||!LoadingLane(trip.EndpointLane))return false;
        var access=EntityManager.GetComponentData<AccessLane>(trip.LoadingPoint);
        if(!LoadingLane(access.m_Lane)||!TryLoadingStop(bike,out var stop))return false;
        road=AccessRoad(access.m_Lane);
        var planned=EntityManager.GetComponentData<Transform>(trip.LoadingPoint).m_Position;
        var shift=math.distance(stop.Position,planned);
        walk=stop.Walk+shift+math.distance(trip.Endpoint,planned);
        if(trip.State==2&&Live(trip.Van))
        {
            var actual=EntityManager.GetComponentData<CarCurrentLane>(trip.Van).m_Lane;
            if(!LoadingLane(actual)||AccessRoad(actual)!=road)return false;
        }
        return road!=Entity.Null&&road==stop.Road&&AccessRoad(trip.EndpointLane)==road&&shift<=15&&
            math.distance(trip.Endpoint,planned)<=30&&DistributionPolicy.ValidLoadingAccess(false,true,walk);
    }
}
