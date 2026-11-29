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
    internal LoadingAccess CheckLoadingAccess(Entity bike) => FindLoadingStop(bike, out _, verifyFailure: true);
    private bool TryLoadingStop(Entity bike, out LoadingStop best) =>
        FindLoadingStop(bike, out best, verifyFailure: false) == LoadingAccess.Reachable;

    private LoadingAccess FindLoadingStop(Entity bike, out LoadingStop best, bool verifyFailure)
    {
        best=new LoadingStop{Walk=float.PositiveInfinity};
        if(!Live(bike)||!EntityManager.HasComponent<ParkedCar>(bike)||!EntityManager.HasComponent<Transform>(bike))return LoadingAccess.Unknown;
        var road=AccessRoad(EntityManager.GetComponentData<ParkedCar>(bike).m_Lane);
        if(!Live(road)||!EntityManager.HasComponent<Game.Net.Edge>(road)||!EntityManager.HasComponent<Curve>(road)||
            !EntityManager.HasBuffer<SubLane>(road))return LoadingAccess.Unknown;
        var position=EntityManager.GetComponentData<Transform>(bike).m_Position;
        if (!math.all(math.isfinite(position))) return LoadingAccess.Unknown;
        ConsiderLoadingRoad(road,position,0,ref best);
        if (verifyFailure && best.Lane != Entity.Null) return LoadingAccess.Reachable;
        var endpoints = EntityManager.GetComponentData<Game.Net.Edge>(road);
        bool complete = verifyFailure && LoadingGeometryKnown(road) && Live(endpoints.m_Start) && Live(endpoints.m_End);
        if(!WalkableRoad(road))return PathOnlyReturnPolicy.Classify(best.Lane!=Entity.Null, complete);
        var edge=EntityManager.GetComponentData<Game.Net.Edge>(road);var curve=EntityManager.GetComponentData<Curve>(road);
        var offset=MathUtils.Distance(curve.m_Bezier,position,out var delta);
        if (!math.isfinite(offset) || !math.isfinite(delta)) return PathOnlyReturnPolicy.Classify(best.Lane!=Entity.Null, false);
        var toStart=MathUtils.Length(curve.m_Bezier,new Bounds1(0,delta));
        var toEnd=MathUtils.Length(curve.m_Bezier,new Bounds1(delta,1));
        if(!math.isfinite(toStart)||!math.isfinite(toEnd))return PathOnlyReturnPolicy.Classify(best.Lane!=Entity.Null,false);
        var pending=new List<(Entity Node,float Cost)> { (edge.m_Start,offset+toStart),(edge.m_End,offset+toEnd) };
        var distances=new Dictionary<Entity,float>();var examined=0;
        while(pending.Count>0&&examined++<128)
        {
            var next=0;for(var n=1;n<pending.Count;n++)if(pending[n].Cost<pending[next].Cost)next=n;
            var item=pending[next];pending.RemoveAt(next);
            if(item.Cost>200||item.Cost>=best.Walk)continue;
            if(!Live(item.Node)||!EntityManager.HasComponent<Game.Net.Node>(item.Node)) { complete=false; continue; }
            if(distances.TryGetValue(item.Node,out var known)&&known<=item.Cost)continue;distances[item.Node]=item.Cost;
            if(!EntityManager.HasBuffer<ConnectedEdge>(item.Node)) { complete=false; continue; }
            var entry=EntityManager.GetComponentData<Game.Net.Node>(item.Node).m_Position;
            foreach(var connected in EntityManager.GetBuffer<ConnectedEdge>(item.Node,true))
            {
                var candidate=connected.m_Edge;
                if (complete && !LoadingGeometryKnown(candidate)) complete=false;
                if(!WalkableRoad(candidate))continue;
                ConsiderLoadingRoad(candidate,entry,item.Cost,ref best);
                if (verifyFailure && best.Lane != Entity.Null) return LoadingAccess.Reachable;
                var e=EntityManager.GetComponentData<Game.Net.Edge>(candidate);var other=e.m_Start==item.Node?e.m_End:e.m_Start;
                var cost=item.Cost+EntityManager.GetComponentData<Curve>(candidate).m_Length;
                if(cost<=200&&cost<best.Walk)pending.Add((other,cost));
            }
        }
        return PathOnlyReturnPolicy.Classify(best.Lane!=Entity.Null, complete && pending.Count==0);
    }

    private bool LoadingGeometryKnown(Entity road)
    {
        if (!Live(road) || !EntityManager.HasComponent<Game.Net.Edge>(road) ||
            !EntityManager.HasComponent<Curve>(road) || !EntityManager.HasBuffer<SubLane>(road)) return false;
        if (EntityManager.HasComponent<Game.Tools.Temp>(road) || EntityManager.HasComponent<Updated>(road)) return false;
        var lanes = EntityManager.GetBuffer<SubLane>(road, true);
        if (lanes.Length == 0) return false;
        var curve = EntityManager.GetComponentData<Curve>(road);
        if (!math.isfinite(curve.m_Length) || curve.m_Length <= 0) return false;
        foreach (var sub in lanes)
        {
            if (!Live(sub.m_SubLane)) return false;
            if (EntityManager.HasComponent<NetCarLane>(sub.m_SubLane) && !EntityManager.HasComponent<Curve>(sub.m_SubLane)) return false;
        }
        return true;
    }
    private void DeleteLoadingPoint(DistributionTrip trip)
    {
        if(Live(trip.LoadingPoint)&&EntityManager.HasComponent<CityBikesLoadingPoint>(trip.LoadingPoint)&&EntityManager.GetComponentData<CityBikesLoadingPoint>(trip.LoadingPoint).Token==trip.Token)Delete(trip.LoadingPoint);
        trip.LoadingPoint=Entity.Null;
    }
    private bool SetupLoadingPoint(DistributionTrip trip,out Entity target)
    {
        target=trip.Target;DeleteLoadingPoint(trip);
        if(EntityManager.HasComponent<CityBikesRecoveryPoint>(trip.Target))return PinRecoveryLane(trip.Target);
        if(!EntityManager.HasComponent<ParkedCar>(trip.Target))return true;
        if(!TryLoadingStop(trip.Target,out var stop))return false;
        target=EntityManager.CreateEntity(typeof(Transform),typeof(AccessLane),typeof(CityBikesLoadingPoint));
        EntityManager.SetComponentData(target,new Transform(stop.Position,quaternion.identity));
        EntityManager.SetComponentData(target,new AccessLane(stop.Lane,stop.Delta));
        EntityManager.SetComponentData(target,new CityBikesLoadingPoint{Token=trip.Token});trip.LoadingPoint=target;
        Mod.Log.Debug($"Bikeshare loading access: bike={ProbeJournal.Key(trip.Target)} road={ProbeJournal.Key(stop.Road)} lane={ProbeJournal.Key(stop.Lane)} walk={stop.Walk:F1}m; highway=False");
        return true;
    }
    private readonly Dictionary<Entity,uint> _recoveryLaneRetry=new Dictionary<Entity,uint>();
    private Entity RecoveryLaneOwner(Entity lane)
    {
        if(!LoadingLane(lane)||!EntityManager.HasComponent<Owner>(lane))return Entity.Null;
        var owner=EntityManager.GetComponentData<Owner>(lane).m_Owner;
        return Live(owner)&&(EntityManager.HasComponent<Game.Net.Edge>(owner)||EntityManager.HasComponent<Game.Net.Node>(owner))?owner:Entity.Null;
    }
    private bool RecoveryAccessProof(DistributionTrip trip)
    {
        if(!Live(trip.Target)||!EntityManager.HasComponent<Transform>(trip.Target)||!EntityManager.HasComponent<AccessLane>(trip.Target))return false;
        var access=EntityManager.GetComponentData<AccessLane>(trip.Target);
        var owner=RecoveryLaneOwner(access.m_Lane);
        if(owner==Entity.Null||RecoveryLaneOwner(trip.EndpointLane)!=owner||!math.isfinite(access.m_CurvePos)||access.m_CurvePos<0||access.m_CurvePos>1)return false;
        var point=MathUtils.Position(EntityManager.GetComponentData<Curve>(access.m_Lane).m_Bezier,access.m_CurvePos);
        var original=EntityManager.GetComponentData<Transform>(trip.Target).m_Position;
        if(!RecoveryLanePolicy.CanPin(true,math.distancesq(point,original))||
            !RecoveryLanePolicy.CanPin(true,math.distancesq(trip.Endpoint,point)))return false;
        if(trip.State==2)
        {
            if(!Live(trip.Van)||!EntityManager.HasComponent<CarCurrentLane>(trip.Van)||!EntityManager.HasComponent<Transform>(trip.Van))return false;
            if(RecoveryLaneOwner(EntityManager.GetComponentData<CarCurrentLane>(trip.Van).m_Lane)!=owner||
                math.distance(EntityManager.GetComponentData<Transform>(trip.Van).m_Position,original)>30)return false;
        }
        return true;
    }
    private bool PinRecoveryLane(Entity marker)
    {
        if(!Live(marker)||!EntityManager.HasComponent<Transform>(marker))return false;
        var position=EntityManager.GetComponentData<Transform>(marker).m_Position;
        if(!math.all(math.isfinite(position)))return false;
        if(EntityManager.HasComponent<AccessLane>(marker))
        {
            var access=EntityManager.GetComponentData<AccessLane>(marker);
            if(RecoveryLaneOwner(access.m_Lane)!=Entity.Null&&math.isfinite(access.m_CurvePos)&&access.m_CurvePos>=0&&access.m_CurvePos<=1&&
                RecoveryLanePolicy.CanPin(true,math.distancesq(position,MathUtils.Position(EntityManager.GetComponentData<Curve>(access.m_Lane).m_Bezier,access.m_CurvePos))))return true;
        }
        if(_recoveryLaneRetry.TryGetValue(marker,out var retry)&&_simulation.frameIndex<retry)return false;
        // Existing saves have only a verified cargo position. Resolve exact nearby lane
        // geometry once, then retain native AccessLane on this owned marker across retries.
        var best=Entity.Null;var bestDelta=0f;var bestDistance=float.PositiveInfinity;
        using var query=EntityManager.CreateEntityQuery(ComponentType.ReadOnly<NetCarLane>(),ComponentType.ReadOnly<Curve>(),
            ComponentType.Exclude<Deleted>(),ComponentType.Exclude<Game.Tools.Temp>());
        using var lanes=query.ToEntityArray(Unity.Collections.Allocator.Temp);
        foreach(var lane in lanes)
        {
            if(RecoveryLaneOwner(lane)==Entity.Null||EntityManager.HasComponent<SlaveLane>(lane))continue;
            var curve=EntityManager.GetComponentData<Curve>(lane);
            MathUtils.Distance(curve.m_Bezier,position,out var delta);
            if(!math.isfinite(delta)||delta<0||delta>1)continue;
            var distance=math.distancesq(position,MathUtils.Position(curve.m_Bezier,delta));
            if(!RecoveryLanePolicy.CanPin(true,distance)||distance>=bestDistance)continue;
            best=lane;bestDelta=delta;bestDistance=distance;
        }
        if(best==Entity.Null)
        {
            if(_recoveryLaneRetry.Count>=256)_recoveryLaneRetry.Clear();
            _recoveryLaneRetry[marker]=_simulation.frameIndex+4096;return false;
        }
        _recoveryLaneRetry.Remove(marker);
        var pinned=new AccessLane(best,bestDelta);
        if(EntityManager.HasComponent<AccessLane>(marker))EntityManager.SetComponentData(marker,pinned);
        else EntityManager.AddComponentData(marker,pinned);
        Mod.Log.Debug($"City Bikes cargo access: marker={ProbeJournal.Key(marker)} lane={ProbeJournal.Key(best)} distance={math.sqrt(bestDistance):F2}m; original position retained");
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
