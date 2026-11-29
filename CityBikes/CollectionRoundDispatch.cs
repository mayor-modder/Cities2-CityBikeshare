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
        public readonly List<string> LoanIds = new List<string>();
        public ProviderStation? Donor;
    }
    private sealed class RoundDraft
    {
        public uint Frame;
        public CollectionWaitGroup? Wait;
        public readonly CollectionSeedSearch VanSeeds=new CollectionSeedSearch(),TruckSeeds=new CollectionSeedSearch();
        public readonly List<RoundGroup> Groups=new List<RoundGroup>();
    }
    private readonly Dictionary<string,RoundDraft> _roundDrafts=new Dictionary<string,RoundDraft>();
    private bool PlanCollectionRound(string key,Entity start,ProviderStation destination,DistributionVanSystem transport,
        uint frame,bool night,int limit,int maxStops,bool heavy,float budget,bool loaded,out RoundDraft draft,out CollectionPlan plan,int minimumBatch=1,DistributionTour? tour=null)
    {
        plan=new CollectionPlan();draft=null!;
        if(!transport.TryCollectionAnchor(start,out var origin)||!transport.TryCollectionAnchor(destination.Building,out var receiver))return false;
        CollectionAnchor? area=null;
        if(tour!=null&&(!tour.LocalRound||!transport.TryCollectionArea(tour.CollectionArea,tour.AreaPosition,out area)))return false;
        var depot=origin;
        if(tour!=null)
        {
            var source=Account(tour.SourceEpoch);
            if(!Accessible(source)||!transport.TryCollectionAnchor(source!.Building,out depot))return false;
        }
        if(!_roundDrafts.TryGetValue(key,out draft!)||
            frame-draft.Frame>CollectionSeedSearch.SweepLifetime(draft.Groups.Count))
        {
            draft=new RoundDraft{Frame=frame};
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
                group.LoanIds.Add(lease.Id);
            }
            draft.Groups.AddRange(groups.Values.OrderBy(g=>math.distance(g.Anchor.Position,origin.Position)/Math.Max(1,g.LoanIds.Count))
                .Take(CollectionSeedSearch.MaxRackGroups));
            var donor=_stations.Values.Where(s=>s!=destination&&Accessible(s)&&PickupReady("station:"+s.Fleet.Epoch,frame)&&
                s.Inventory.Stored>DistributionPolicy.Target(s.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent))
                .OrderBy(s=>math.distancesq(Position(s.Building),origin.Position)).FirstOrDefault();
            if(donor!=null&&transport.TryCollectionAnchor(donor.Building,out var donorAnchor))draft.Groups.Add(new RoundGroup{Anchor=donorAnchor,Donor=donor});
            if(_roundDrafts.Count>=64)_roundDrafts.Remove(_roundDrafts.OrderBy(p=>p.Value.Frame).First().Key);
            _roundDrafts[key]=draft;
        }
        var stops=new List<CollectionStop>();
        var waitMembers = tour == null ? new Dictionary<int, string[]>() : null;
        var rackAnchorChanged = false;
        for(var n=0;n<draft.Groups.Count;n++)
        {
            var group=draft.Groups[n];
            var donor = group.Donor;
            var anchor = group.Anchor;
            var members = donor == null ? RoundPickups(group, transport, frame, refreshAnchor: true).Select(lease => lease.Id).ToArray()
                : new[] { "donor:" + donor.Fleet.Epoch };
            rackAnchorChanged |= !ReferenceEquals(anchor, group.Anchor);
            var count = donor == null ? members.Length
                : RoundDonorMatches(group, donor, transport, frame)
                    ? Math.Max(0, donor.Inventory.Stored - DistributionPolicy.Target(donor.Inventory.Capacity, night,
                        _distribution.dayTargetPercent, _distribution.nightTargetPercent)) : 0;
            // Donor transfers only satisfy actual target deficit, never inflate night collection.
            if(group.Donor!=null)count=Math.Min(count,Math.Max(0,DistributionPolicy.Target(destination.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)-destination.Inventory.Stored-destination.Inventory.Inbound));
            if(count>0)
            {
                stops.Add(new CollectionStop(n,group.Anchor.Position.x,group.Anchor.Position.z,count));
                if (waitMembers != null)
                {
                    waitMembers.Add(n, members);
                    _collectionWaits.Observe(members);
                }
            }
        }
        if (rackAnchorChanged)
        {
            draft.VanSeeds.Reset();
            draft.TruckSeeds.Reset();
        }
        var anchors=draft.Groups.Select(g=>g.Anchor).ToArray();
        plan=CollectionRoutePlanner.Plan(stops,new CollectionStop(-1,origin.Position.x,origin.Position.z,0),
            new CollectionStop(-2,receiver.Position.x,receiver.Position.z,0),limit,maxStops,night,
            (a,b)=>transport.CollectionRoadDistance(a==-1?origin:a==-2?receiver:a==-3?area!:a==-4?depot:anchors[a],
                b==-1?origin:b==-2?receiver:b==-3?area!:b==-4?depot:anchors[b],heavy),budget,loaded,minimumBatch,
                _distribution.vanCapacity,tour?.Locality??_distribution.localityMetres,area==null?(int?)null:-3,-4,
                heavy?draft.TruckSeeds:draft.VanSeeds,frame,dispatchTruck:heavy&&tour==null);
        if (waitMembers != null && !plan.Pending && plan.Bikes > 0)
            draft.Wait = _collectionWaits.Observe(plan.Stops.SelectMany(index => waitMembers[index]));
        return !plan.Pending&&plan.Bikes>0;
    }

    private IEnumerable<ProviderLease> RoundPickups(RoundGroup group, DistributionVanSystem transport, uint frame, bool refreshAnchor = false)
    {
        foreach (var id in group.LoanIds)
        {
            if (!_providerLeases.TryGetValue(id, out var lease) || !CollectiblePickup(lease, transport, frame) ||
                !transport.TryCollectionAnchor(PickupTarget(lease), out var current) || current.Key != group.Anchor.Key)
                continue;
            if (refreshAnchor) group.Anchor = current;
            if (ReferenceEquals(current, group.Anchor)) yield return lease;
        }
    }

    private bool RoundDonorMatches(RoundGroup group, ProviderStation donor, DistributionVanSystem transport, uint frame) =>
        Accessible(donor) && PickupReady("station:" + donor.Fleet.Epoch, frame) &&
        transport.TryCollectionAnchor(donor.Building, out var current) && current.Key == group.Anchor.Key;

    private int ReserveRound(DistributionTour tour,RoundDraft draft,CollectionPlan plan,DistributionVanSystem transport,uint frame)
    {
        var before=tour.Assets.Count;var remaining=plan.Bikes;
        foreach(var index in plan.Stops)
        {
            var group=draft.Groups[index];var quota=Math.Min(remaining,plan.Pickups[index]);
            if(group.Donor!=null)
            {
                if (!RoundDonorMatches(group, group.Donor, transport, frame)) continue;
                var wanted=Math.Min(quota,Math.Max(0,group.Donor.Inventory.Stored-DistributionPolicy.Target(group.Donor.Inventory.Capacity,tour.Night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)));
                for(var n=0;n<wanted;n++)
                {
                    if(!_fleets.TryReserveStoredForCollection(group.Donor.Fleet,Guid.NewGuid().ToString("N"),out var id))break;
                    var lease=new ProviderLease{Id=id,Station=group.Donor,Provider=group.Donor.Building,StationStock=true,ServiceState=2,Operation=tour.Id};
                    _providerLeases.Add(id,lease);tour.Assets.Add(id);remaining--;
                }
            }
            else foreach (var lease in RoundPickups(group, transport, frame))
            {
                if(remaining<=0||quota<=0)break;
                if (!_fleets.MarkHeld(lease.Station.Fleet, lease.Id)) continue;
                lease.ServiceState=2;lease.Operation=tour.Id;tour.Assets.Add(lease.Id);remaining--;quota--;
            }
            if(remaining<=0)break;
        }
        return tour.Assets.Count-before;
    }
    private bool RemainingCollectionFits(DistributionTour tour,DistributionVanSystem transport,uint frame,out bool pending)
    {
        pending=false;var trip=transport.Get(tour.Id);var destination=Account(tour.DestinationEpoch);var source=Account(tour.SourceEpoch);
        if(trip==null||!Accessible(destination)||!Accessible(source)||
            !transport.TryCollectionArea(tour.CollectionArea,tour.AreaPosition,out var area)||
            !transport.TryCollectionAnchor(trip.Van,out var current)||!transport.TryCollectionAnchor(destination!.Building,out var receiver)||
            !transport.TryCollectionAnchor(source!.Building,out var depot))return false;
        transport.BeginCollectionPlanning(frame/512*512);
        var distance=trip.Distance;
        foreach(var id in tour.Assets.Skip(tour.Index))
        {
            if(!_providerLeases.TryGetValue(id,out var lease)||lease.ServiceState!=2||lease.Operation!=tour.Id)continue;
            if(!transport.TryCollectionAnchor(PickupTarget(lease),out var stop))continue; // Missing pickup is released by normal custody checks.
            var outward=transport.CollectionRoadDistance(area,stop,tour.Heavy);
            var inward=transport.CollectionRoadDistance(stop,area,tour.Heavy);
            var leg=transport.CollectionRoadDistance(current,stop,tour.Heavy);
            if(float.IsNaN(outward)||float.IsNaN(inward)||float.IsNaN(leg)){pending=true;return false;}
            if(outward<0||inward<0||outward>tour.Locality||inward>tour.Locality||leg<0||float.IsInfinity(leg))return false;
            distance+=leg;current=stop;
        }
        var delivery=transport.CollectionRoadDistance(current,receiver,tour.Heavy);
        var back=transport.CollectionRoadDistance(receiver,depot,tour.Heavy);
        if(float.IsNaN(delivery)||float.IsNaN(back)){pending=true;return false;}
        return delivery>=0&&back>=0&&distance+delivery+back<=tour.TripBudget;
    }
    private bool TryRoundTopUp(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        var cargo=Cargo(tour).Count;var destination=Account(tour.DestinationEpoch);var trip=transport.Get(tour.Id);
        if(!tour.LocalRound||!_distribution.enabled||tour.ExtraBatches>=2||tour.Capacity>90||cargo>=tour.Capacity||!Accessible(destination)||trip==null||!Live(trip.Van))return false;
        var stopsLeft=(tour.Heavy?Math.Max(32,_distribution.maxStops):_distribution.maxStops)-tour.PlannedStops;
        if(stopsLeft<=0)return false;
        var remaining=Math.Min(tour.Capacity-cargo,ReceivingSlots(destination,tour.Id)-cargo);
        if(remaining<=0)return false;
        if(tour.PlanningStarted==0)tour.PlanningStarted=frame;
        transport.BeginCollectionPlanning(frame/512*512);
        var key="topup:"+tour.Id+":"+tour.ExtraBatches;
        var groupCount = _roundDrafts.TryGetValue(key, out var existing) ? existing.Groups.Count : CollectionSeedSearch.MaxGroups;
        if (frame - tour.PlanningStarted > CollectionSeedSearch.SweepLifetime(groupCount))
        {
            _roundDrafts.Remove(key);
            tour.ExtraBatches = 2;
            return false;
        }
        var budget=Math.Max(0,tour.TripBudget-trip.Distance);
        if(budget<=0)return false;
        var ready=PlanCollectionRound(key,trip.Van,destination!,transport,frame,tour.Night,remaining,
            stopsLeft,tour.Heavy,budget,cargo>0,out var draft,out var plan,1,tour);
        if(plan.Pending){tour.RetryAt=frame+128;return true;}
        tour.ExtraBatches++;tour.PlanningStarted=0;_roundDrafts.Remove(key);
        if(!ready)return false;
        var oldInbound=destination!.Inventory.InboundFor(tour.Id);
        if(!destination.Inventory.ResizeInbound(tour.Id,cargo+plan.Bikes))return false;
        var count=ReserveRound(tour,draft,plan,transport,frame);
        destination.Inventory.ResizeInbound(tour.Id,Math.Max(1,cargo+count));
        if(count==0){if(oldInbound>0)destination.Inventory.ResizeInbound(tour.Id,oldInbound);return false;}
        tour.PlannedStops+=plan.Stops.Count;tour.PlannedDistance=trip.Distance+plan.Distance;
        ServiceEvent("tour_topped_up",tour,null,$"Reserved {count} nearby additional bikes; native remaining route {plan.Distance:F0}m");
        return true;
    }
}
