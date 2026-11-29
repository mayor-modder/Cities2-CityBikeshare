using System.IO;
using System.Linq;
using Game.Citizens;
using Game.Common;
using Game.Vehicles;
using UnityEngine;
using PersonalCar = Game.Vehicles.PersonalCar;
namespace Bikeshareprototype;
public partial class BikeshareProbeSystem
{
    // Exact private asset and current session only; wait for a genuine native-routing reoffer.
    private void TryLoseReusedOffer(DistributionFaultControl control,string path)
    {
        if(control.asset.Length==0||control.session!=_distributionSession)return;
        var lease=_providerLeases.Values.FirstOrDefault(l=>l.AssetId==control.asset&&l.ServiceState==0&&l.ReusedFrom.Length>0&&
            !l.Rented&&!l.Returning&&l.Station.Inventory.State(l.Id)==0);
        if(lease==null||!Live(lease.Bike)||!Live(lease.Citizen)||!EntityManager.HasComponent<ParkedCar>(lease.Bike)||
            !EntityManager.HasComponent<PersonalCar>(lease.Bike)||!EntityManager.HasComponent<BicycleOwner>(lease.Citizen)||
            !EntityManager.HasBuffer<Passenger>(lease.Bike)||EntityManager.GetBuffer<Passenger>(lease.Bike).Length!=0||
            EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper!=lease.Citizen||
            EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle!=lease.Bike)return;
        CacheOwnedBikePosition(lease);
        if(!lease.LastBikePositionKnown)return;
        control.armed=false;File.WriteAllText(path,JsonUtility.ToJson(control,true));
        WriteServiceState("reused-offer-loss-before.json");
        ServiceEvent("test_fault_injected",null,lease,"loseReusedOffer: exact parked empty remote asset during a real unused reoffer");
        EntityManager.AddComponent<Deleted>(lease.Bike);
        WriteServiceState("reused-offer-loss-after.json");
        if(control.pauseAfter)_simulation.selectedSpeed=0;
    }
}
