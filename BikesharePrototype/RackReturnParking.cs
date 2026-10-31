using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Unity.Entities;
using Game.Vehicles;
using Game.Citizens;
using ConnectionLane=Game.Net.ConnectionLane;
using PersonalCar=Game.Vehicles.PersonalCar;
using ParkingLane=Game.Net.ParkingLane;
namespace Bikeshareprototype;
public partial class BikeshareProbeSystem
{
    private void ProtectRackRental(ProviderLease lease)
    {
        if(!lease.Rented||lease.Returning||!Live(lease.Bike)||!EntityManager.HasComponent<PersonalCar>(lease.Bike)||
            !EntityManager.HasComponent<ParkedCar>(lease.Bike))return;
        var car=EntityManager.GetComponentData<PersonalCar>(lease.Bike);
        if((car.m_State&PersonalCarFlags.HomeTarget)!=0)return;
        var lane=EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane;
        var evidence=new CustodyProbeEvidence
        {
            Enabled=true,Retain=true,Selected=true,Rented=true,BikeLive=true,Parked=true,
            ParkingLaneLive=Live(lane),RackParking=ValidReturnParking(lane),
            ParkingCorrection=EntityManager.HasComponent<FixParkingLocation>(lease.Bike),PlacementPending=lease.PlacementPending,
            OwnerPaired=Live(lease.Citizen)&&car.m_Keeper==lease.Citizen&&EntityManager.HasComponent<BicycleOwner>(lease.Citizen)&&
                EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle==lease.Bike,
            PassengerCountKnown=EntityManager.HasBuffer<Passenger>(lease.Bike),
            PassengerCount=EntityManager.HasBuffer<Passenger>(lease.Bike)?EntityManager.GetBuffer<Passenger>(lease.Bike).Length:-1
        };
        if(!CustodyProbePolicy.CanProtectRack(evidence))return;
        // ResidentAI uses this bit to suppress home-arrival deletion of a distant parked bicycle.
        // Custody remains with the renter; the separate home-completion gate controls release.
        car.m_State|=PersonalCarFlags.HomeTarget;EntityManager.SetComponentData(lease.Bike,car);
        ServiceEvent("rack_custody_protected",null,lease,"Empty shared rental remains reserved at valid bicycle parking "+ProbeJournal.Key(lane));
    }
    private bool ValidReturnParking(Entity lane)
    {
        if(!Live(lane))return false;
        if(EntityManager.HasComponent<GarageLane>(lane)&&EntityManager.HasComponent<ConnectionLane>(lane))
        {
            var connection=EntityManager.GetComponentData<ConnectionLane>(lane);
            var access=ConnectionLaneFlags.AllowEnter|ConnectionLaneFlags.AllowExit;
            return EntityManager.GetComponentData<GarageLane>(lane).m_VehicleCapacity>0&&
                (connection.m_RoadTypes&RoadTypes.Bicycle)!=0&&
                (connection.m_Flags&ConnectionLaneFlags.Disabled)==0&&(connection.m_Flags&access)==access;
        }
        if(!EntityManager.HasComponent<ParkingLane>(lane)||!EntityManager.HasComponent<PrefabRef>(lane))return false;
        var parking=EntityManager.GetComponentData<ParkingLane>(lane);
        if((parking.m_Flags&(ParkingLaneFlags.VirtualLane|ParkingLaneFlags.ParkingDisabled|ParkingLaneFlags.SpecialVehicles))!=0)return false;
        var prefab=EntityManager.GetComponentData<PrefabRef>(lane).m_Prefab;
        if(!EntityManager.HasComponent<ParkingLaneData>(prefab))return false;
        var data=EntityManager.GetComponentData<ParkingLaneData>(prefab);
        return (data.m_RoadTypes&RoadTypes.Bicycle)!=0&&data.m_SlotInterval>0;
    }
}
