using System;
using Game.Vehicles;
using Unity.Entities;
namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private int _indoorReturnChecks;
    private bool IndoorReturnReady(ProviderStation? station)=>station!=null&&station.Ready&&
        !station.LegacyQuarantined&&IsCityBikesStation(station.Building);
    private int IndoorReturnSlots(ProviderStation station,string reservation="",bool occupyingPlace=false)
    {
        var parking=StationParking(station.Building);
        var own=station.Inventory.InboundFor(reservation);
        // Before removal this bike already occupies the place being converted.
        // Afterwards every other parked bike and receiving claim still counts.
        return DistributionPolicy.ReceivingSlots(station.Inventory.DeliverySlotsFor(reservation),parking.IndoorCapacity,
            Math.Max(0,parking.IndoorParked-(occupyingPlace?1:0)),station.Inventory.Inbound-own,station.Inventory.Stored);
    }
    private bool TickIndoorStationReturn(ProviderLease lease,uint frame,bool justFinished=false)
    {
        if(IndoorReturnPolicy.TryDestination(lease.Operation,out var epoch))
        {
            // Ownership restore quarantines foreign keepers in state 5. Never
            // bypass that quarantine or generic-recover an intentional removal.
            if(lease.ServiceState!=6)return true;
            if(_indoorReturnChecks>=16||frame<lease.PathReturnCheckAt)return true;
            _indoorReturnChecks++;lease.PathReturnCheckAt=frame+64;
            var destination=Account(epoch);
            if(!IndoorReturnReady(destination)||!_fleets.RenewIndoorReturn(lease.Station.Fleet,lease.Id,destination!.Fleet))return true;
            if(EntityManager.Exists(lease.Bike))
            {
                if(IntactReturned(lease)&&IsCityBikesGarage(EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane)&&
                    BikeshareProvider(EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane)==destination.Building&&
                    IndoorReturnSlots(destination,IndoorReturnPolicy.Reservation(lease.Id),true)>0)
                    RequestPathReturnRemoval(lease);
                return true;
            }
            if(IndoorReturnSlots(destination,IndoorReturnPolicy.Reservation(lease.Id))<=0||
                !_fleets.CompleteIndoorReturn(lease.Station.Fleet,lease.Id,destination.Fleet,false,true))return true;
            RemoveCustodian(lease);_providerLeases.Remove(lease.Id);
            WriteProviderReceipt(lease, "auto_return", destination);
            WriteProviderLedger(lease.Station, frame, "provider_ledger_checkpoint");
            if (destination != lease.Station)
                WriteProviderLedger(destination, frame, "provider_ledger_checkpoint");
            var receipt=new DistributionTour{Id="",SourceEpoch=lease.Station.Fleet.Epoch,DestinationEpoch=destination.Fleet.Epoch};
            ServiceEvent("indoor_return_completed",receipt,lease,"Native removal observed; exactly one existing credit becomes stock at the station where it was returned");
            return true;
        }
        if(lease.ServiceState!=1||lease.StationStock||!Live(lease.Bike)||!EntityManager.HasComponent<ParkedCar>(lease.Bike))return false;
        var lane=EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane;
        if(!IsCityBikesGarage(lane))return false;
        // Exterior racks never spend this budget or inherit its cooldown. Bound
        // old-save migrations without scanning an entire station tree every frame.
        if(_indoorReturnChecks>=16||!justFinished&&frame<lease.PathReturnCheckAt)return true;
        _indoorReturnChecks++;lease.PathReturnCheckAt=frame+64;
        if(!IntactReturned(lease)||!_stations.TryGetValue(BikeshareProvider(lane),out var receiver)||
            !IndoorReturnReady(receiver)||IndoorReturnSlots(receiver,"",true)<=0||
            !_fleets.BeginIndoorReturn(lease.Station.Fleet,lease.Id,receiver.Fleet))return true;
        // Existing serialized fields preserve this intent across saves; no new
        // component/type identity or schema migration is needed for old cities.
        lease.Operation=IndoorReturnPolicy.Operation(receiver.Fleet.Epoch);lease.ServiceState=6;lease.Returning=true;
        WriteProviderLedger(lease.Station, frame, "provider_ledger_checkpoint");
        ServiceEvent("indoor_return_started",null,lease,"Verified completed indoor rental; destination reserved before requesting native removal");
        RequestPathReturnRemoval(lease);return true;
    }
}
