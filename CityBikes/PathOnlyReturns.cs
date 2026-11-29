using System;
using Game.Common;
using Game.Pathfind;
using Game.Vehicles;
using Unity.Entities;

namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private int _pathReturnChecks;
    private bool PathReturnHomeReady(ProviderLease lease)=>lease.Station.Ready&&!lease.Station.LegacyQuarantined&&
        Live(lease.Station.Building)&&EntityManager.HasComponent<Game.Buildings.Building>(lease.Station.Building);
    private int PathReturnNativeSlots(ProviderLease lease,string reservation="")
    {
        if(!PathReturnHomeReady(lease))return 0;
        var parking=StationParking(lease.Station.Building);
        return Math.Max(0,parking.IndoorCapacity-parking.IndoorParked-lease.Station.Inventory.Stored-lease.Station.Inventory.Inbound+lease.Station.Inventory.InboundFor(reservation));
    }
    private bool TickPathOnlyReturn(ProviderLease lease,uint frame,bool justFinished=false)
    {
        if(lease.Operation==PathOnlyReturnPolicy.Operation)
        {
            // Intent and inbound claim survive native saves. A foreign keeper discovered
            // during ownership restore changes state to 5 and must remain quarantined.
            if (lease.ServiceState != 6 ||
                !PathOnlyReturnPolicy.CanCheck(frame, lease.PathReturnCheckAt, _pathReturnChecks, false))
                return true;

            _pathReturnChecks++;
            lease.PathReturnCheckAt = frame + 64;
            if(!PathReturnHomeReady(lease)||!_fleets.RenewPathReturn(lease.Station.Fleet,lease.Id))return true;
            var reservation = PathOnlyReturnPolicy.Reservation(lease.Id);
            if (PathReturnNativeSlots(lease, reservation) <= 0) return true;

            if(EntityManager.Exists(lease.Bike))
            {
                RequestPathReturnRemoval(lease);
                return true;
            }
            var receipt=new DistributionTour{Id="",SourceEpoch=lease.Station.Fleet.Epoch,DestinationEpoch=lease.Station.Fleet.Epoch};
            ServiceEvent("path_return_ready",receipt,lease,"Native removal observed; existing held credit will return only to its supplying station");
            if(!_fleets.CompletePathReturn(lease.Station.Fleet,lease.Id,false,true))return true;
            RemoveCustodian(lease);_providerLeases.Remove(lease.Id);
            WriteProviderReceipt(lease, "auto_return", lease.Station);
            WriteProviderLedger(lease.Station, frame, "provider_ledger_checkpoint");
            ServiceEvent("path_return_completed",receipt,lease,"Exactly one existing credit restored after native deletion; no collection vehicle");
            return true;
        }
        if(lease.ServiceState!=1||lease.StationStock||!PathOnlyReturnPolicy.CanCheck(frame,lease.PathReturnCheckAt,_pathReturnChecks,justFinished))return false;
        _pathReturnChecks++;lease.PathReturnCheckAt=frame+4096;
        if(!IntactReturned(lease)||!PathReturnHomeReady(lease)||lease.Station.Inventory.FreeDeliverySlots<=0)return false;
        var transport=World.GetOrCreateSystemManaged<DistributionVanSystem>();
        return BeginUnreachableReturn(lease, transport.CheckLoadingAccess(lease.Bike));
    }

    private bool BeginUnreachableReturn(ProviderLease lease, LoadingAccess access)
    {
        if (access!=LoadingAccess.Unreachable || lease.Operation.Length!=0 || IsCustodyProbeHeld(lease) ||
            !PathOnlyReturnPolicy.CanBegin(lease.ServiceState,lease.StationStock,IntactReturned(lease),access,
                PathReturnHomeReady(lease),lease.Station.Inventory.FreeDeliverySlots,PathReturnNativeSlots(lease)) ||
            !_fleets.BeginPathReturn(lease.Station.Fleet,lease.Id)) return false;
        lease.Operation=PathOnlyReturnPolicy.Operation;lease.ServiceState=6;lease.Returning=true;
        lease.PathReturnCheckAt = _simulation.frameIndex + 1;
        WriteProviderLedger(lease.Station, _simulation.frameIndex, "provider_ledger_checkpoint");
        ServiceEvent("path_return_started",null,lease,"Finished rental at confirmed unreachable parking without connected local-road loading access; home slot reserved before removal");
        RequestPathReturnRemoval(lease);
        return true;
    }
    private void RequestPathReturnRemoval(ProviderLease lease)
    {
        if(!IntactReturned(lease))return;
        var lane=EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane;
        if(Live(lane)&&!EntityManager.HasComponent<PathfindUpdated>(lane))EntityManager.AddComponent<PathfindUpdated>(lane);
        if(!EntityManager.HasComponent<Deleted>(lease.Bike))EntityManager.AddComponent<Deleted>(lease.Bike);
    }
}
