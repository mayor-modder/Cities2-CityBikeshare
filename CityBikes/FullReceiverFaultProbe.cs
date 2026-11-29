using System;
using System.IO;
using System.Linq;
using Game.Net;
using Game.Prefabs;
using Game.Vehicles;
using Unity.Entities;
using UnityEngine;
namespace Bikeshareprototype;
public partial class BikeshareProbeSystem
{
    // Disposable-city fixture. Native occupancy is restored before this synchronous callback exits.
    private sealed class GarageCounterFault : IDisposable
    {
        private readonly BikeshareProbeSystem _owner;
        private readonly Entity _lane;
        private readonly GarageLane _saved;
        private bool _disposed;
        public GarageCounterFault(BikeshareProbeSystem owner,Entity lane,GarageLane saved)
        { _owner=owner;_lane=lane;_saved=saved; }
        public void Dispose()
        {
            if(_disposed)return;_disposed=true;
            if(_owner.EntityManager.Exists(_lane)&&_owner.EntityManager.HasComponent<GarageLane>(_lane))
                _owner.EntityManager.SetComponentData(_lane,_saved);
            _owner.WriteServiceState("receiver-full-restored.json");
        }
    }
    private GarageCounterFault? BeginFullReceiverFault(DistributionTour tour,DistributionVanSystem transport)
    {
        if(!CityBikesDiagnostics.DevelopmentBuild)return null;
        GarageCounterFault? scope=null;
        var path=Path.Combine(_journal.DirectoryPath,"distribution-fault-test.json");
        if(!File.Exists(path))return null;
        try
        {
            var control=JsonUtility.FromJson<DistributionFaultControl>(File.ReadAllText(path));
            if(control==null||!control.armed||control.session!=_distributionSession||control.tour!=tour.Id||control.action!="fullReceiver")return null;
            var receiver=Account(tour.DestinationEpoch);var trip=transport.Get(tour.Id);
            if(receiver==null||!Accessible(receiver)||trip==null||trip.Target!=receiver.Building)return null;
            var prefab=World.GetOrCreateSystemManaged<PrefabSystem>().GetPrefab<PrefabBase>(EntityManager.GetComponentData<PrefabRef>(receiver.Building)).name;
            var pickup=receiver.Pickups.FirstOrDefault(p=>p.Garage&&Live(p.Lane)&&EntityManager.HasComponent<GarageLane>(p.Lane)&&BikeshareProvider(p.Lane)==receiver.Building);
            if(!DistributionPolicy.CanFaultGarage(control.action,control.session==_distributionSession,
                pickup!=null&&BikeshareStationPrefabSystem.IsBikeshare(prefab),Cargo(tour).Count>0,tour.State==1&&transport.Arrived(trip)))return null;
            var lanes=0;var capacity=0;var parked=0;var fee=0;
            VehicleUtils.GetParkingData(this,receiver.Building,ref lanes,ref capacity,ref parked,ref fee);
            if(capacity<1||capacity>ushort.MaxValue)return null;
            control.armed=false;File.WriteAllText(path,JsonUtility.ToJson(control,true));
            WriteServiceState("receiver-full-before.json");
            var saved=EntityManager.GetComponentData<GarageLane>(pickup!.Lane);
            scope=new GarageCounterFault(this,pickup.Lane,saved);
            var occupied=saved;occupied.m_VehicleCount=(ushort)capacity;
            EntityManager.SetComponentData(pickup.Lane,occupied);
            WriteServiceState("receiver-full-during.json");
            ServiceEvent("test_fault_injected",tour,null,"fullReceiver: temporary native garage occupancy at confirmed van arrival");
            return scope;
        }
        catch(Exception error)
        {
            scope?.Dispose();Mod.Log.Warn("City Bikes full-receiver fixture ignored: "+error.Message);return null;
        }
    }
}
