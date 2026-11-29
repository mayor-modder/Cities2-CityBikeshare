using System.Linq;
using System.Collections.Generic;
using Game.Objects;
using Unity.Mathematics;
namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private readonly Dictionary<string,uint> _depotRouteCooldown=new Dictionary<string,uint>();
    private RecoveryDepotResult PrepareCargoRecovery(DistributionTour tour,ProviderStation source,DistributionVanSystem transport,uint frame)
    {
        var cargo=Cargo(tour);
        if(cargo.Count==0||!_stations.Values.Any(s=>
            !cargo.Any(l=>l.StationStock&&l.Station.Fleet.Epoch==s.Fleet.Epoch)&&
            (!_distributionCooldown.TryGetValue(s.Fleet.Epoch,out var until)||frame>=until)&&
            DistributionPolicy.CanReceiveLoad(cargo.Count,ReceivingSlots(s,tour.Id))))return RecoveryDepotResult.Unavailable;
        if(!transport.TryCollectionAnchor(tour.Recovery,out var origin)||
            !transport.TryCollectionAnchor(source.Building,out var depot))return RecoveryDepotResult.Unavailable;
        var outbound=transport.CollectionRoadDistance(depot,origin,tour.Heavy);
        if(float.IsNaN(outbound))return RecoveryDepotResult.Pending;
        if(float.IsInfinity(outbound)||outbound<0)return RecoveryDepotResult.Unavailable;
        var choice=ChooseDeliveryReceiver(tour,transport,origin,outbound,frame,source);
        if(choice.Pending)return RecoveryDepotResult.SearchingReceivers;
        var receiver=choice.Receiver==null?null:Account(choice.Receiver);
        return receiver!=null&&ReserveDestination(tour,receiver,cargo.Count)
            ? RecoveryDepotResult.Ready : RecoveryDepotResult.Unavailable;
    }
    private void ReturnCargoToDepot(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        var trip=transport.Get(tour.Id);
        if(trip==null||!Live(trip.Van))return;
        var source=Account(tour.SourceEpoch);
        bool Usable(ProviderStation s)=>Accessible(s)&&
            (!_depotRouteCooldown.TryGetValue(s.Fleet.Epoch,out var until)||frame>=until);
        if(source==null||!Usable(source))
            source=_stations.Values.Where(Usable)
                .OrderBy(s=>math.distancesq(Position(s.Building),trip.LastPosition)).FirstOrDefault();
        if(source==null)
        {
            HoldCargoWithoutDepot(tour,transport,frame);return;
        }
        CancelUnloaded(tour);
        tour.SourceEpoch=source.Fleet.Epoch;tour.State=2;tour.DeliveryPending=false;tour.PickupPlanning=false;
        tour.Reason="Returning loaded vehicle to depot; no whole-load receiver has space";
        tour.RetryAt=frame;
        if(trip.Target==source.Building&&transport.Arrived(trip))
        {StageCargoAtDepot(tour,transport,frame);return;}
        transport.Route(tour.Id,source.Building);
        ServiceEvent("loaded_depot_return",tour,null,tour.Reason);
    }
    private void StageCargoAtDepot(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        var trip=transport.Get(tour.Id);var depot=Account(tour.SourceEpoch);
        if(trip==null||depot==null||!transport.OwnsVehicle(trip))return;
        var positionKnown=TryServicePosition(trip.Van,out var position);
        if(!CargoDepotPolicy.TryStage(tour,frame,Cargo(tour).Count,
            trip.Target==depot.Building&&transport.Arrived(trip),positionKnown,position))return;
        // Durable existing recovery custody is recorded before the vehicle is
        // removed at its verified depot arrival. Cargo never becomes stored stock.
        if(!EnsureRecoveryPoint(tour))return;
        ServiceEvent("cargo_parked_at_depot",tour,null,tour.Reason);
        transport.Remove(tour.Id);
    }
    private void HoldCargoWithoutDepot(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        var trip=transport.Get(tour.Id);
        tour.Reason="No accessible depot; cargo retained for recovery";tour.RetryAt=frame+512;
        if(trip==null||!transport.OwnsVehicle(trip)||Cargo(tour).Count==0||!TryServicePosition(trip.Van,out var position)||
            !math.all(math.isfinite(position))||!EntityManager.HasComponent<Moving>(trip.Van)||
            !DistributionPolicy.RetireTimedOutVan(true,true,math.lengthsq(EntityManager.GetComponentData<Moving>(trip.Van).m_Velocity)))return;
        // Emergency fallback uses the same conservative roadside custody as a
        // failed vehicle, but records the live stationary position before removal.
        CancelUnloaded(tour);tour.RecoveryPosition=position;tour.RecoveryPositionKnown=true;
        if(!EnsureRecoveryPoint(tour))return;
        tour.State=3;tour.DeliveryPending=false;tour.PickupPlanning=false;
        ServiceEvent("cargo_held_without_depot",tour,null,tour.Reason);
        transport.Remove(tour.Id);
    }
}
