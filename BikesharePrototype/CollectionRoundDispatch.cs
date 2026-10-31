using System;
using System.Collections.Generic;
using System.Linq;
using Game.Objects;
using Unity.Entities;
using Unity.Mathematics;
namespace Bikeshareprototype;
public partial class BikeshareProbeSystem
{
    private sealed class RoundGroup
    {
        public CollectionAnchor Anchor=null!;
        public readonly List<ProviderLease> Leases=new List<ProviderLease>();
        public ProviderStation? Donor;
    }
    private sealed class RoundDraft
    {
        public uint Frame;
        public int Generation;
        public readonly List<RoundGroup> Groups=new List<RoundGroup>();
    }
    private readonly Dictionary<string,RoundDraft> _roundDrafts=new Dictionary<string,RoundDraft>();
    private bool PlanCollectionRound(string key,Entity start,ProviderStation destination,DistributionVanSystem transport,
        uint frame,bool night,int limit,int maxStops,bool heavy,float budget,bool loaded,out RoundDraft draft,out CollectionPlan plan)
    {
        plan=new CollectionPlan();draft=null!;
        if(!transport.TryCollectionAnchor(start,out var origin)||!transport.TryCollectionAnchor(destination.Building,out var receiver))return false;
        if(!_roundDrafts.TryGetValue(key,out draft!)||frame-draft.Frame>8192||draft.Generation!=transport.CollectionAnchorGeneration)
        {
            draft=new RoundDraft{Frame=frame,Generation=transport.CollectionAnchorGeneration};
            var groups=new Dictionary<string,RoundGroup>();
            // Sample lanes by supply density before expensive access resolution. Stable drafts
            // let asynchronous road estimates finish even while new returns appear elsewhere.
            var candidates=_providerLeases.Values.Where(CollectibleReturn)
                .GroupBy(l=>EntityManager.GetComponentData<Game.Vehicles.ParkedCar>(l.Bike).m_Lane)
                .OrderBy(g=>math.distancesq(Position(g.First().Bike),origin.Position)/Math.Max(1,g.Count()*g.Count()))
                .Take(64).SelectMany(g=>g).Take(512).ToArray();
            foreach(var lease in candidates)
            {
                if(!CollectiblePickup(lease,transport,frame)||!transport.TryCollectionAnchor(PickupTarget(lease),out var anchor))continue;
                if(!groups.TryGetValue(anchor.Key,out var group))groups[anchor.Key]=group=new RoundGroup{Anchor=anchor};
                group.Leases.Add(lease);
            }
            draft.Groups.AddRange(groups.Values.OrderBy(g=>math.distance(g.Anchor.Position,origin.Position)/Math.Max(1,g.Leases.Count)).Take(48));
            var donor=_stations.Values.Where(s=>s!=destination&&Accessible(s)&&PickupReady("station:"+s.Fleet.Epoch,frame)&&
                s.Inventory.Stored>DistributionPolicy.Target(s.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent))
                .OrderBy(s=>math.distancesq(Position(s.Building),origin.Position)).FirstOrDefault();
            if(donor!=null&&transport.TryCollectionAnchor(donor.Building,out var donorAnchor))draft.Groups.Add(new RoundGroup{Anchor=donorAnchor,Donor=donor});
            if(_roundDrafts.Count>=64)_roundDrafts.Remove(_roundDrafts.OrderBy(p=>p.Value.Frame).First().Key);
            _roundDrafts[key]=draft;
        }
        var stops=new List<CollectionStop>();
        for(var n=0;n<draft.Groups.Count;n++)
        {
            var group=draft.Groups[n];
            var count=group.Donor!=null?Math.Max(0,group.Donor.Inventory.Stored-DistributionPolicy.Target(group.Donor.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)):
                group.Leases.Count(l=>CollectibleReturn(l)&&PickupReady("asset:"+l.AssetId,frame));
            // Donor transfers only satisfy actual target deficit, never inflate night collection.
            if(group.Donor!=null)count=Math.Min(count,Math.Max(0,DistributionPolicy.Target(destination.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)-destination.Inventory.Stored-destination.Inventory.Inbound));
            if(count>0)stops.Add(new CollectionStop(n,group.Anchor.Position.x,group.Anchor.Position.z,count));
        }
        var anchors=draft.Groups.Select(g=>g.Anchor).ToArray();
        plan=CollectionRoutePlanner.Plan(stops,new CollectionStop(-1,origin.Position.x,origin.Position.z,0),
            new CollectionStop(-2,receiver.Position.x,receiver.Position.z,0),limit,maxStops,night,
            (a,b)=>transport.CollectionRoadDistance(a==-1?origin:a==-2?receiver:anchors[a],b==-1?origin:b==-2?receiver:anchors[b],heavy),budget,loaded);
        return !plan.Pending&&plan.Bikes>0;
    }
    private int ReserveRound(DistributionTour tour,RoundDraft draft,CollectionPlan plan,uint frame)
    {
        var before=tour.Assets.Count;var remaining=plan.Bikes;
        foreach(var index in plan.Stops)
        {
            var group=draft.Groups[index];var quota=Math.Min(remaining,plan.Pickups[index]);
            if(group.Donor!=null)
            {
                var wanted=Math.Min(quota,Math.Max(0,group.Donor.Inventory.Stored-DistributionPolicy.Target(group.Donor.Inventory.Capacity,tour.Night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)));
                for(var n=0;n<wanted;n++)
                {
                    if(!_fleets.TryReserveStoredForCollection(group.Donor.Fleet,Guid.NewGuid().ToString("N"),out var id))break;
                    var lease=new ProviderLease{Id=id,Station=group.Donor,Provider=group.Donor.Building,StationStock=true,ServiceState=2,Operation=tour.Id};
                    _providerLeases.Add(id,lease);tour.Assets.Add(id);remaining--;
                }
            }
            else foreach(var lease in group.Leases)
            {
                if(remaining<=0||quota<=0)break;
                if(!CollectibleReturn(lease)||!PickupReady("asset:"+lease.AssetId,frame)||!_fleets.MarkHeld(lease.Station.Fleet,lease.Id))continue;
                lease.ServiceState=2;lease.Operation=tour.Id;tour.Assets.Add(lease.Id);remaining--;quota--;
            }
            if(remaining<=0)break;
        }
        return tour.Assets.Count-before;
    }
    private bool TryRoundTopUp(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        var cargo=Cargo(tour).Count;var destination=Account(tour.DestinationEpoch);var trip=transport.Get(tour.Id);
        if(!_distribution.enabled||tour.ExtraBatches>=2||tour.Capacity>90||cargo>=tour.Capacity||!Accessible(destination)||trip==null||!Live(trip.Van))return false;
        var stopsLeft=(tour.Heavy?Math.Max(32,_distribution.maxStops):_distribution.maxStops)-tour.PlannedStops;
        if(stopsLeft<=0)return false;
        var remaining=Math.Min(tour.Capacity-cargo,ReceivingSlots(destination,tour.Id)-cargo);
        if(remaining<=0)return false;
        if(tour.PlanningStarted==0)tour.PlanningStarted=frame;
        if(frame-tour.PlanningStarted>2048){tour.ExtraBatches=2;return false;}
        transport.BeginCollectionPlanning(frame/512*512);
        var key="topup:"+tour.Id+":"+tour.ExtraBatches;
        var budget=Math.Max(0,(tour.Night?8000:4500)-trip.Distance);
        if(budget<=0)return false;
        var ready=PlanCollectionRound(key,trip.Van,destination!,transport,frame,tour.Night,remaining,
            stopsLeft,tour.Heavy,budget,cargo>0,out var draft,out var plan);
        if(plan.Pending){tour.RetryAt=frame+128;return true;}
        tour.ExtraBatches++;tour.PlanningStarted=0;_roundDrafts.Remove(key);
        if(!ready)return false;
        var oldInbound=destination!.Inventory.InboundFor(tour.Id);
        if(!destination.Inventory.ResizeInbound(tour.Id,cargo+plan.Bikes))return false;
        var count=ReserveRound(tour,draft,plan,frame);
        destination.Inventory.ResizeInbound(tour.Id,Math.Max(1,cargo+count));
        if(count==0){if(oldInbound>0)destination.Inventory.ResizeInbound(tour.Id,oldInbound);return false;}
        tour.PlannedStops+=plan.Stops.Count;tour.PlannedDistance=trip.Distance+plan.Distance;
        ServiceEvent("tour_topped_up",tour,null,$"Reserved {count} nearby additional bikes; native remaining route {plan.Distance:F0}m");
        return true;
    }
}
