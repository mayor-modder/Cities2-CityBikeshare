using System;
using System.IO;
using System.Linq;
using UnityEngine;
using Game.Common;
using Game.Prefabs;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;
namespace Bikeshareprototype;
[Serializable]
internal sealed class DistributionFaultControl
{
    public bool armed, pauseAfter=false;
    public string action="", tour="", session="",asset="";
}
public partial class BikeshareProbeSystem
{
    private DateTime _nextFaultRead;
    private void PauseLoadingForTest(DistributionTour tour)
    {
        if (!CityBikesDiagnostics.DevelopmentBuild) return;
        var path=Path.Combine(_journal.DirectoryPath,"distribution-fault-test.json");
        if(!File.Exists(path))return;
        try
        {
            var control=JsonUtility.FromJson<DistributionFaultControl>(File.ReadAllText(path));
            if(control==null||!control.armed||control.session!=_distributionSession||control.tour!=tour.Id||control.action!="pauseLoading")return;
            control.armed=false;File.WriteAllText(path,JsonUtility.ToJson(control,true));
            ServiceEvent("test_fault_injected",tour,null,"pauseLoading: durable intent retained before cargo transition");
            _simulation.selectedSpeed=0;
        }
        catch(Exception e){Mod.Log.Warn("City Bikes loading test ignored: "+e.Message);}
    }
    private void TickDistributionFaultProbe(DistributionVanSystem transport)
    {
        if (!CityBikesDiagnostics.DevelopmentBuild) return;
        if(DateTime.UtcNow<_nextFaultRead)return;
        _nextFaultRead=DateTime.UtcNow.AddSeconds(2);
        var path=Path.Combine(_journal.DirectoryPath,"distribution-fault-test.json");
        if(!File.Exists(path))return;
        try
        {
            var control=JsonUtility.FromJson<DistributionFaultControl>(File.ReadAllText(path));
            if(control==null||!control.armed||control.session!=_distributionSession)return;
            _nextFaultRead=DateTime.MinValue; // Armed phase-specific commands are checked every service tick.
            if(control.action=="loseReusedOffer"){TryLoseReusedOffer(control,path);return;}
            if(string.IsNullOrEmpty(control.tour))return;
            if(!_tours.TryGetValue(control.tour,out var tour))return;
            var trip=transport.Get(tour.Id);
            if(trip==null||trip.State!=1)return;
            var receiver=Account(tour.DestinationEpoch);
            var ownStation=receiver!=null&&Live(receiver.Building)&&EntityManager.HasComponent<Game.Buildings.Building>(receiver.Building)&&
                EntityManager.HasComponent<Transform>(receiver.Building)&&EntityManager.HasComponent<PrefabRef>(receiver.Building)&&
                BikeshareStationPrefabSystem.IsBikeshare(World.GetOrCreateSystemManaged<PrefabSystem>().GetPrefab<PrefabBase>(EntityManager.GetComponentData<PrefabRef>(receiver.Building)).name);
            if(DistributionPolicy.CanFaultReceiver(control.action,control.session==_distributionSession,ownStation,Cargo(tour).Count>0,
                tour.State==1&&receiver!=null&&trip.Target==receiver.Building))
            {
                control.armed=false;File.WriteAllText(path,JsonUtility.ToJson(control,true));
                WriteServiceState("receiver-fault-before.json");
                if(control.action=="removeReceiver")EntityManager.AddComponent<Deleted>(receiver!.Building);
                else
                {
                    // Deliberately stale road association, matching a transform-only move. Test city is reloaded afterward.
                    var moved=EntityManager.GetComponentData<Transform>(receiver!.Building);moved.m_Position+=new float3(100,0,0);
                    EntityManager.SetComponentData(receiver.Building,moved);
                }
                ServiceEvent("test_fault_injected",tour,null,control.action+": receiver="+ProbeJournal.Key(receiver!.Building));
                WriteServiceState("receiver-fault-after.json");
                if(control.pauseAfter)_simulation.selectedSpeed=0;
                return;
            }
            if(control.action=="loseLoadedVan" && Cargo(tour).Count>0 && tour.State==1 ||
               control.action=="failRecoveryRoute" && tour.State==3 ||
               control.action=="loseReplacementVan" && tour.State==3)
            {
                control.armed=false;File.WriteAllText(path,JsonUtility.ToJson(control,true));
                if(transport.InjectFailure(tour.Id,control.action!="failRecoveryRoute"))
                {
                    ServiceEvent("test_fault_injected",tour,null,control.action);
                    if(control.pauseAfter)_simulation.selectedSpeed=0;
                }
            }
        }
        catch(Exception e){Mod.Log.Warn("City Bikes fault probe ignored: "+e.Message);}
    }
}
