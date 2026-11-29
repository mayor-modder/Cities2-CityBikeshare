using System;
using System.Linq;
using System.Collections.Generic;
using Game.Vehicles;
namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private bool ReserveDestination(DistributionTour tour,ProviderStation destination,int count)
    {
        if(Cargo(tour).Any(l=>l.StationStock&&l.Station.Fleet.Epoch==destination.Fleet.Epoch)||
            !DistributionPolicy.CanReceiveLoad(count,ReceivingSlots(destination,tour.Id)))return false;
        var previous=Account(tour.DestinationEpoch);
        var reserved=destination.Inventory.HasInbound(tour.Id)?destination.Inventory.ResizeInbound(tour.Id,count):destination.Inventory.TryReserveInbound(tour.Id,count);
        if(!reserved)return false;
        if(previous!=destination)previous?.Inventory.CancelInbound(tour.Id);
        tour.DestinationEpoch=destination.Fleet.Epoch;
        return true;
    }
    private void RouteDelivery(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        var cargo=Cargo(tour);
        if(cargo.Count==0){ReturnDepot(tour,transport);return;}
        tour.DeliveryPending=true;
        var trip=transport.Get(tour.Id);
        if(trip==null||!Live(trip.Van))return; // Existing recovery owns missing vehicles.
        transport.BeginCollectionPlanning(frame/512*512);
        if(!transport.TryCollectionAnchor(trip.Van,out var origin))
        {tour.RetryAt=frame+512;tour.Reason="Waiting for verified van position; cargo retained";return;}
        var choice=ChooseDeliveryReceiver(tour,transport,origin,trip.Distance,frame);
        if(choice.Pending)
        {tour.RetryAt=frame+128;tour.Reason="Checking assigned whole-load delivery route; cargo retained";return;}
        var best=choice.Receiver==null?null:Account(choice.Receiver);
        var wider=choice.Wider;
        if(best==null||!ReserveDestination(tour,best,cargo.Count))
        {
            const string reason="Waiting for one reachable station with room for the whole load; cargo retained";
            if(tour.Reason!=reason)ServiceEvent("delivery_waiting",tour,null,reason);
            tour.Reason=reason;ReturnCargoToDepot(tour,transport,frame);return;
        }
        var newlyWider=wider&&!tour.WiderDelivery;tour.WiderDelivery|=wider;
        if(newlyWider)ServiceEvent("delivery_fallback",tour,null,$"Whole load retained; wider delivery leg limited to {tour.FallbackDistance:F0}m");
        if(!transport.Route(tour.Id,best.Building))
        {tour.RetryAt=frame+1024;tour.Reason="Waiting for usable delivery van";return;}
        tour.DeliveryPending=false;tour.Reason=wider?"Delivering whole load using bounded fallback":"Delivering whole load";
    }
    private DeliveryReceiverChoice ChooseDeliveryReceiver(DistributionTour tour,DistributionVanSystem transport,
        CollectionAnchor origin,float travelled,uint frame,ProviderStation? plannedDepot=null)
    {
        var cargo=Cargo(tour);CollectionAnchor? depot=null;
        var source=plannedDepot??Account(tour.SourceEpoch);
        if(Accessible(source)&&transport.TryCollectionAnchor(source!.Building,out var home))depot=home;
        var donors=new HashSet<string>(cargo.Where(l=>l.StationStock).Select(l=>l.Station.Fleet.Epoch));
        bool Eligible(ProviderStation s)=>!donors.Contains(s.Fleet.Epoch)&&DistributionPolicy.CanReceiveLoad(cargo.Count,ReceivingSlots(s,tour.Id))&&
            (!_distributionCooldown.TryGetValue(s.Fleet.Epoch,out var until)||frame>=until);
        var original=Account(tour.DestinationEpoch);
        var depotKey=source?.Fleet.Epoch??"";
        if(tour.DeliverySearchDepot!=depotKey)
        {
            tour.DeliveryReceivers.Reset();
            tour.SearchingWiderDelivery=false;
            tour.DeliverySearchDepot=depotKey;
        }
        var costs=new List<DeliveryReceiverCandidate>();
        foreach (var epoch in tour.DeliveryReceivers.Batch(() => _stations.Values.Where(Eligible)
            .OrderBy(s => s == original ? 0 : 1)
            .ThenBy(s => Unity.Mathematics.math.distancesq(Position(s.Building), origin.Position))
            .ThenBy(s => s.Fleet.Epoch, StringComparer.Ordinal).Select(s => s.Fleet.Epoch)))
        {
            var station = Account(epoch);
            if (station == null || !Eligible(station)) continue;
            if(!transport.TryCollectionAnchor(station.Building,out var receiver))continue;
            var there=transport.CollectionRoadDistance(origin,receiver,tour.Heavy);
            var back=depot==null||!tour.LocalRound||tour.SearchingWiderDelivery?float.PositiveInfinity:
                transport.CollectionRoadDistance(receiver,depot,tour.Heavy);
            var fill=(float)(station.Inventory.Stored+station.Inventory.Inbound-station.Inventory.InboundFor(tour.Id))/station.Inventory.Capacity;
            costs.Add(new DeliveryReceiverCandidate(station.Fleet.Epoch,ReceivingSlots(station,tour.Id),there,back,fill));
        }
        return DeliveryReceiverPolicy.ChoosePage(tour,costs,cargo.Count,travelled,frame);
    }
    private void Unload(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        using var fault=BeginFullReceiverFault(tour,transport);
        UnloadCore(tour,transport,frame);
    }
    private void UnloadCore(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        var destination=Account(tour.DestinationEpoch);var trip=transport.Get(tour.Id)!;
        if(!Accessible(destination)||trip.Target!=destination!.Building){RouteDelivery(tour,transport,frame);return;}
        var cargo=Cargo(tour);
        if(cargo.Count==0){ReturnDepot(tour,transport);return;}
        if(cargo.Any(l=>l.StationStock&&l.Station.Fleet.Epoch==destination.Fleet.Epoch))
        {
            ServiceEvent("delivery_receiver_rejected",tour,null,"Collected station stock cannot be credited back to its donor; whole cargo retained for another receiver");
            RouteDelivery(tour,transport,frame);return;
        }
        // Revalidate native parking, other inbound claims and the entire ledger before
        // touching the first credit. A station filling during travel receives zero.
        if(!ReserveDestination(tour,destination,cargo.Count))
        {
            ServiceEvent("delivery_blocked",tour,null,$"Whole load of {cargo.Count} retained: only {ReceivingSlots(destination,tour.Id)} receiving slots; unloaded zero");
            _distributionCooldown[destination.Fleet.Epoch]=frame+4096;
            RouteDelivery(tour,transport,frame);return;
        }
        if(!_fleets.CanDeliverBatch(cargo.Select(l=>Tuple.Create(l.Station.Fleet,l.Id)).ToArray(),destination.Fleet,tour.Id))
        {
            tour.Reason="Whole-load manifest preflight failed; cargo retained";tour.RetryAt=frame+4096;
            ServiceEvent("delivery_manifest_blocked",tour,null,tour.Reason);return;
        }
        foreach(var lease in cargo)
        {
            ServiceEvent("delivery_ready",tour,lease,"Physical arrival and whole-manifest capacity verified; synchronous pre-commit counters");
            if(!_fleets.Deliver(lease.Station.Fleet,lease.Id,destination.Fleet,tour.Id))
            {
                tour.Reason="Unexpected transfer refusal; exact remaining cargo retained";
                ServiceEvent("delivery_commit_failed",tour,lease,tour.Reason);break;
            }
            destination.LegacyQuarantined=false;
            RemoveCustodian(lease);
            _providerLeases.Remove(lease.Id);
            WriteProviderReceipt(lease, "delivery", destination);
            ServiceEvent("bike_delivered",tour,lease,"Confirmed native arrival; atomic source-to-destination stock transfer");
        }
        if(Cargo(tour).Count>0)
        {
            destination.Inventory.ResizeInbound(tour.Id,Cargo(tour).Count);
            tour.RetryAt=frame+4096; // Retry preflight here; never undo successful transfers.
        }
        else {destination.Inventory.CancelInbound(tour.Id);ReturnDepot(tour,transport);}
    }
}
