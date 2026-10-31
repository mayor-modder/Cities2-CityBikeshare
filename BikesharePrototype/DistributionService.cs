using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Colossal.Serialization.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Vehicles;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Transform = Game.Objects.Transform;

namespace Bikeshareprototype;

internal sealed class DistributionTour
{
    public string Id = "", DestinationEpoch = "", SourceEpoch = "", Reason = "";
    public List<string> Assets = new List<string>();
    public int Capacity;
    public bool Night;
    public int ExtraBatches, PlannedStops;
    public float PlannedDistance;
    public uint PlanningStarted;
    public bool Heavy;
    public int Index, State, Retries; // 0 pickups, 1 deliveries, 2 depot return, 3 recovery rendezvous
    public uint RetryAt;
    public Entity Recovery;
    public float3 RecoveryPosition;
    public bool RecoveryPositionKnown;
}
public struct CityBikesRecoveryPoint : IComponentData, ISerializable
{
    public int Marker;
    public void Serialize<TWriter>(TWriter w) where TWriter:IWriter => w.Write(Marker);
    public void Deserialize<TReader>(TReader r) where TReader:IReader => r.Read(out Marker);
}
[Serializable]
internal sealed class DistributionEvent
{
    public string session="", eventName="", tour="", van="", target="", asset="", reason="", source="", destination="", loan="", endpoint="";
    public uint frame;
    public int fleet, stored, offered, rented, idle, held, cargo, cleanup, inbound, tours;
    public float distance, endpointDistance;
    public bool pathEnd, bikeExists, stationStock, nativeRecovery;
    public string recoveryMarker="", pickupTarget="";
    public float pickupDistance=-1,vanX,vanY,vanZ;
    public bool loadingAccessChecked,loadingAccessValid,loadingHighway;
    public float loadingWalk=-1;
    public string loadingRoad="",loadingLane="";
    public float recoveryX,recoveryY,recoveryZ;
    public int sourceFleet, sourceStored, destinationFleet, destinationStored, assetState;
    public int plannedBikes,plannedStops,vehicleCapacity,roadEstimates,pendingRoadEstimates;
    public bool heavy;
    public float plannedMetres;
}

public partial class BikeshareProbeSystem
{
    private readonly Dictionary<string,DistributionTour> _tours=new Dictionary<string,DistributionTour>();
    private DistributionSettings _distribution=new DistributionSettings();
    private DateTime _nextDistributionRead;
    private uint _lastDispatch, _lastDistributionStatus;
    private readonly Dictionary<string,uint> _distributionCooldown=new Dictionary<string,uint>();
    private readonly Dictionary<Entity,bool> _dispatchLoadingAccess=new Dictionary<Entity,bool>();
    private readonly Dictionary<string,uint> _pickupCooldown=new Dictionary<string,uint>();
    private string _distributionSession=Guid.NewGuid().ToString("N");
    internal bool FollowDistributionVan => _distribution.focusVan;
    private bool _distributionRestored;
    private readonly HashSet<string> _reliefStations = new HashSet<string>();
    private string DistributionControl => Path.Combine(_journal.DirectoryPath,"distribution-control.json");
    private ProviderStation? Account(string epoch) => _stations.Values.FirstOrDefault(s=>s.Fleet.Epoch==epoch);
    internal string DistributionSummary { get; private set; } = "Waiting for city";
    private bool Accessible(ProviderStation? station) => station!=null&&station.Ready&&Live(station.Building)&&
        EntityManager.HasComponent<Game.Buildings.Building>(station.Building)&&
        World.GetOrCreateSystemManaged<DistributionVanSystem>().StationRoadAccess(station.Building,out _,out _);
    private int ReceivingSlots(ProviderStation? station,string reservation="")
    {
        if(!Accessible(station)||station!.LegacyQuarantined)return 0;
        var lanes=0;var capacity=0;var parked=0;var fee=0;
        VehicleUtils.GetParkingData(this,station.Building,ref lanes,ref capacity,ref parked,ref fee);
        var own=station.Inventory.InboundFor(reservation);
        return DistributionPolicy.ReceivingSlots(station.Inventory.FreeDeliverySlots+own,capacity,parked,station.Inventory.Inbound-own);
    }
    private float3 Position(Entity e) => EntityManager.GetComponentData<Transform>(e).m_Position;
    private bool TryServicePosition(Entity entity, out float3 position)
    {
        position = default;
        if (!Live(entity) || !EntityManager.HasComponent<Transform>(entity)) return false;
        position = Position(entity);
        return true;
    }
    private uint _distributionRetryAt;
    private void TickDistributionSafely(uint frame)
    {
        if (frame < _distributionRetryAt) return;
        ServiceFaultBoundary.Run(() => TickDistribution(frame), error =>
        {
            _distributionRetryAt = frame + 4096;
            Mod.Log.Error(error, "City Bikes distribution paused for retry; rentals remain active");
        }, error => Mod.Log.Error(error, "City Bikes distribution error reporting failed"));
    }
    private void ResetDistribution()
    {
        _distributionSession=Guid.NewGuid().ToString("N");
        _distributionRetryAt=0;
        _tours.Clear();_roundDrafts.Clear();_reliefStations.Clear();_distributionCooldown.Clear();_pickupCooldown.Clear();_distributionRestored=false;
        _lastDispatch=_lastDistributionStatus=0;_nextDistributionRead=default;
        CityBikesSettings.Pending = null; CityBikesSettings.PendingLending = null; CityBikesSettings.FundRequested = false;
    }
    private void ReadDistribution()
    {
        if (CityBikesSettings.Pending != null)
        {
            _distribution = CityBikesSettings.Pending; CityBikesSettings.Pending = null;
            if (CityBikesSettings.PendingLending.HasValue) _journal.Configuration.providerEnabled = CityBikesSettings.PendingLending.Value;
            CityBikesSettings.PendingLending = null;
            File.WriteAllText(DistributionControl, JsonUtility.ToJson(_distribution, true)); _journal.PersistConfiguration();
        }
        if (CityBikesSettings.FundRequested)
        {
            _distribution.fundLegacyStations = true; CityBikesSettings.FundRequested = false;
            File.WriteAllText(DistributionControl, JsonUtility.ToJson(_distribution, true));
        }
        if(DateTime.UtcNow<_nextDistributionRead)return;
        _nextDistributionRead=DateTime.UtcNow.AddSeconds(2);
        if(_distributionRestored)
        {
            File.WriteAllText(DistributionControl,JsonUtility.ToJson(_distribution,true));_distributionRestored=false;
            // Save state, not a stale external file, decides restored lending.
            _journal.PersistConfiguration();
            Mod.Settings?.ShowSaved(_distribution, _journal.Configuration.providerEnabled);
        }
        if(!File.Exists(DistributionControl))File.WriteAllText(DistributionControl,JsonUtility.ToJson(_distribution,true));
        try {var settings=JsonUtility.FromJson<DistributionSettings>(File.ReadAllText(DistributionControl));if(settings!=null&&settings.Valid())_distribution=settings;}
        catch(Exception e){Mod.Log.Warn("City Bikes keeping valid service settings: "+e.Message);}

        if(_distribution.fundLegacyStations&&_stations.Count>0)
        {
            foreach(var s in _stations.Values.Where(s=>s.LegacyQuarantined&&s.Inventory.FleetSize==0))
            {
                for(var i=0;i<s.Inventory.Capacity;i++)s.Inventory.ReceiveDeliveredBike();
                s.LegacyQuarantined=false; ServiceEvent("fleet_funded",null,null,"Explicit legacy-station funding: "+s.Fleet.Epoch);
            }
            _distribution.fundLegacyStations=false; File.WriteAllText(DistributionControl,JsonUtility.ToJson(_distribution,true));
        }
    }
    private void TickDistribution(uint frame)
    {
        ReadDistribution();
        var transport=World.GetOrCreateSystemManaged<DistributionVanSystem>();
        TickDistributionFaultProbe(transport);
        foreach(var tour in new List<DistributionTour>(_tours.Values))
        {
            ServiceFaultBoundary.Run(() => TickTour(tour,transport,frame), error =>
            {
                tour.RetryAt=frame+4096; tour.Reason=error.Message;
                Mod.Log.Error(error,"City Bikes tour retained for recovery");
                ServiceEvent("service_exception",tour,null,error.Message);
            }, error => Mod.Log.Error(error,"City Bikes tour diagnostics failed; remaining tours continue"));
        }
        foreach(var active in _tours.Values)
            transport.ShowVehicleName(active.Id);
        if(_distribution.enabled&&_journal.Configuration.providerEnabled&&frame-_lastDispatch>=512)
        { _lastDispatch=frame; Dispatch(transport,frame); }
        if(frame-_lastDistributionStatus>=2048)
        {
            _lastDistributionStatus=frame; WriteServiceState("service-state.json");
            var now=World.GetOrCreateSystemManaged<TimeSystem>().GetCurrentDateTime();
            DistributionSummary=$"City Bikes: {(_distribution.enabled?"collection enabled":"collection draining")}, time={now:HH:mm}, tours={_tours.Count}, returned={_providerLeases.Values.Count(l=>l.ServiceState==1)}, cargo={_providerLeases.Values.Count(l=>l.ServiceState==4)}";
            CityBikesSettings.StatusText = DistributionSummary+"\n"+string.Join("\n",_stations.Values.Select(s=>$"{StationLabel(s)}: {s.Inventory.Stored} available at station, {s.Inventory.Rented} rented, {s.Inventory.Idle+s.Inventory.Held} awaiting pickup, {s.Inventory.Cargo} in transit, {s.Inventory.Inbound} inbound. {(s.LegacyQuarantined?"Awaiting fleet initialization":!Accessible(s)?"No van road access":"Ready")}"))+
                string.Concat(_tours.Values.Where(t=>!string.IsNullOrEmpty(t.Reason)).Select(t=>"\nCollection van: "+t.Reason));
            File.WriteAllText(Path.Combine(_journal.DirectoryPath,"distribution-status.txt"),DistributionSummary+"\n"+
                string.Join("\n",_stations.Values.Select(s=>$"{s.Prefab} {ProbeJournal.Key(s.Building)}: fleet={s.Inventory.FleetSize}, stored={s.Inventory.Stored}, offered={s.Inventory.Offered}, rented={s.Inventory.Rented}, returned={s.Inventory.Idle}, inbound={s.Inventory.Inbound}, cargo={s.Inventory.Cargo}, road={Accessible(s)}, legacy={s.LegacyQuarantined}"))+"\n"+
                string.Join("\n",_tours.Values.Select(t=>$"{t.Id}: state={t.State}, assets={t.Assets.Count}, next={t.Index}, reason={t.Reason}")));
        }
    }
    private string StationLabel(ProviderStation station)
    {
        var localization=Game.SceneFlow.GameManager.instance.localizationManager;
        return localization.activeDictionary.TryGetValue($"Assets.NAME[{station.Prefab}]",out var label)?label:"Bikeshare station";
    }
    private void Dispatch(DistributionVanSystem transport,uint frame)
    {
        if(_tours.Count>=_distribution.maxVans)return;
        _dispatchLoadingAccess.Clear();
        transport.BeginCollectionPlanning(frame);
        var now=World.GetOrCreateSystemManaged<TimeSystem>().GetCurrentDateTime();
        var night=DistributionPolicy.IsNight(now.TimeOfDay.TotalHours,_distribution.nightStart,_distribution.nightEnd);
        foreach (var station in _stations.Values)
        {
            if (DistributionPolicy.ContinueRelief(station.Inventory.Stored, station.Inventory.Capacity,
                _distribution.shortagePercent, _distribution.dayTargetPercent, _reliefStations.Contains(station.Fleet.Epoch)))
                _reliefStations.Add(station.Fleet.Epoch);
            else _reliefStations.Remove(station.Fleet.Epoch);
        }
        var returnedAvailable=_providerLeases.Values.Any(l=>CollectiblePickup(l,transport,frame));
        var receivers=_stations.Values.Where(s=>ReceivingSlots(s)>0&&
            (night?returnedAvailable||s.Inventory.Stored+s.Inventory.Inbound<DistributionPolicy.Target(s.Inventory.Capacity,true,_distribution.dayTargetPercent,_distribution.nightTargetPercent):
            _reliefStations.Contains(s.Fleet.Epoch)))
            .OrderBy(s=>(double)(s.Inventory.Stored+s.Inventory.Inbound)/s.Inventory.Capacity).ToList();
        foreach(var destination in receivers)
        {
            if(_distributionCooldown.TryGetValue(destination.Fleet.Epoch,out var retry)&&frame<retry)continue;
            var source=_stations.Values.Where(s=>Accessible(s)&&_tours.Values.Count(t=>t.SourceEpoch==s.Fleet.Epoch)<_distribution.vansPerStation&&
                DistributionPolicy.CanServeOtherStation(s==destination,_reliefStations.Contains(s.Fleet.Epoch),
                    s.Inventory.Stored,s.Inventory.Inbound,DistributionPolicy.Target(s.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)))
                .OrderBy(s=>math.distancesq(Position(s.Building),Position(destination.Building))).FirstOrDefault();
            if(source==null)continue;
            var vehicleCapacity=DistributionPolicy.CollectorCapacity(source.Inventory.Capacity,transport.HeavyReady,_distribution.vanCapacity);
            var deficit=Math.Max(0,DistributionPolicy.Target(destination.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)-destination.Inventory.Stored-destination.Inventory.Inbound);
            var needed=DistributionPolicy.PickupAllowance(night,returnedAvailable,ReceivingSlots(destination),deficit,vehicleCapacity);
            if(needed<=0)continue;
            var key="dispatch:"+source.Fleet.Epoch+":"+destination.Fleet.Epoch+":"+night;
            if(!PlanCollectionRound(key,source.Building,destination,transport,frame,night,needed,
                vehicleCapacity>_distribution.vanCapacity?Math.Max(32,_distribution.maxStops):_distribution.maxStops,
                vehicleCapacity>_distribution.vanCapacity,night?8000:4500,false,out var draft,out var plan))continue;
            var tour=new DistributionTour {Id=Guid.NewGuid().ToString("N"),SourceEpoch=source.Fleet.Epoch,DestinationEpoch=destination.Fleet.Epoch,Night=night,PlannedStops=plan.Stops.Count,PlannedDistance=plan.Distance};
            if(!destination.Inventory.TryReserveInbound(tour.Id,plan.Bikes))continue;
            ReserveRound(tour,draft,plan,frame);_roundDrafts.Remove(key);
            if(tour.Assets.Count==0){destination.Inventory.CancelInbound(tour.Id);continue;}
            destination.Inventory.ResizeInbound(tour.Id,tour.Assets.Count);
            tour.Heavy=DistributionPolicy.UseHeavy(tour.Assets.Count,_distribution.vanCapacity);
            tour.Capacity=tour.Heavy?90:_distribution.vanCapacity;
            _tours.Add(tour.Id,tour);
            if(!transport.Begin(tour.Id,source.Building,PickupTarget(_providerLeases[tour.Assets[0]]),tour.Heavy))
            { CancelUnloaded(tour);_tours.Remove(tour.Id);continue; }
            ServiceEvent("tour_dispatched",tour,null,night?"Overnight collection":"Daytime shortage relief");
            if(_tours.Count>=_distribution.maxVans)break;
        }
    }
    private bool CollectiblePickup(ProviderLease lease,DistributionVanSystem transport,uint frame)
    {
        if(!CollectibleReturn(lease)||!PickupReady("asset:"+lease.AssetId,frame))return false;
        var lane=EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane;
        var key="parking:"+ProbeJournal.Key(lane);
        if(!PickupReady(key,frame))return false;
        if(_dispatchLoadingAccess.TryGetValue(lane,out var accessible))return accessible;
        accessible=transport.CanCollectFrom(lease.Bike);_dispatchLoadingAccess[lane]=accessible;
        if(!accessible)
        {
            _pickupCooldown[key]=frame+4096;
            ServiceEvent("pickup_loading_unreachable",null,lease,"Rack skipped before reservation: no connected local-road loading point within 200m walk; receiving stations remain eligible.");
        }
        return accessible;
    }
    private bool CollectibleReturn(ProviderLease lease) => lease.ServiceState == 1 && IntactReturned(lease);
    private Entity PickupTarget(ProviderLease lease) => lease.StationStock ? lease.Provider : lease.NativeRecoveryPickup ? lease.Custodian : lease.Bike;
    private void TickTour(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        // Loading intent owns its held credit independently of transport phase or lifetime.
        var loaded = false;
        foreach (var id in tour.Assets)
            if (_providerLeases.TryGetValue(id, out var loading) && loading.ServiceState == 3 && DistributionPolicy.OwnsClaim(loading.Operation, tour.Id) && !EntityManager.Exists(loading.Bike))
            {
                if (!_fleets.MarkCargo(loading.Station.Fleet, loading.Id)) throw new InvalidOperationException("Saved loading transition refused");
                RemoveCustodian(loading); loading.ServiceState = 4; loaded = true;
                ServiceEvent("bike_loaded", tour, loading, "Deletion confirmed after durable loading intent; one held credit became cargo");
            }
        if (LoadingPending(tour)) return;
        if (loaded && tour.State == 0)
        {
            var loadingTrip = transport.Get(tour.Id);
            if (loadingTrip != null && loadingTrip.State != 3 && Live(loadingTrip.Van))
            { tour.Index++; NextPickup(tour, transport, frame); return; }
        }
        if(frame<tour.RetryAt)return;
        var trip=transport.Get(tour.Id);
        if(trip==null)
        {
            if(tour.State==2){_tours.Remove(tour.Id);return;}
            RecoverMissingVan(tour,transport,frame);return;
        }
        if(trip.State==3){HandleRouteFailure(tour,trip,transport,frame);return;}
        if(trip.State!=2)return;
        if (tour.State != 0 && !transport.Arrived(trip))
        { HandleRouteFailure(tour,trip,transport,frame); return; }
        if(tour.State==3)
        {
            ServiceEvent("cargo_recovered",tour,null,"Replacement van reached the saved stranded-cargo road location");
            if(Live(tour.Recovery))EntityManager.AddComponent<Deleted>(tour.Recovery);
            tour.Recovery=Entity.Null;tour.RecoveryPositionKnown=false;tour.State=1;RouteDelivery(tour,transport,frame);return;
        }
        if(tour.State==2)
        {
            ServiceEvent("tour_completed",tour,null,"Van returned to depot after physical deliveries");
            transport.Remove(tour.Id);return;
        }
        if(tour.State==1){Unload(tour,transport,frame);return;}
        if(tour.Index>=tour.Assets.Count){NextPickup(tour,transport,frame);return;}
        var token=tour.Assets[tour.Index];
        if(!_providerLeases.TryGetValue(token,out var lease)){tour.Index++;NextPickup(tour,transport,frame);return;}
        if (!DistributionPolicy.OwnsClaim(lease.Operation, tour.Id) || lease.ServiceState != 2 && lease.ServiceState != 3)
        { tour.Index++; NextPickup(tour, transport, frame); return; }
        if(lease.ServiceState==2)
        {
            if (lease.NativeRecoveryPickup)
            {
                if (lease.Operation != tour.Id || !IntactNativeRecovery(lease) || !transport.AtPickup(trip, lease.Custodian))
                { ReleasePickup(lease,tour.Id); tour.Index++; NextPickup(tour, transport, frame); return; }
                if (!_fleets.MarkCargo(lease.Station.Fleet, lease.Id)) throw new InvalidOperationException("Native-loss recovery loading refused");
                lease.ServiceState = 4;
                ServiceEvent("bike_loaded", tour, lease, "Van reached verified native-loss recovery marker; held asset became cargo");
                RemoveCustodian(lease); tour.Index++; NextPickup(tour, transport, frame); return;
            }
            if (lease.StationStock)
            {
                if (lease.Operation != tour.Id || !Accessible(lease.Station) || !transport.AtPickup(trip, lease.Provider))
                { ReleasePickup(lease,tour.Id); tour.Index++; NextPickup(tour,transport,frame); return; }
                if (!_fleets.MarkCargo(lease.Station.Fleet, lease.Id)) throw new InvalidOperationException("Donor loading refused");
                lease.ServiceState=4; ServiceEvent("bike_loaded",tour,lease,"Physical donor-station arrival; reserved stored asset became cargo");
                tour.Index++; NextPickup(tour,transport,frame); return;
            }
            if(lease.Operation!=tour.Id||!IntactReturned(lease)||!transport.AtPickup(trip,lease.Bike))
            {
                ReleasePickup(lease,tour.Id);tour.Index++;ServiceEvent("pickup_skipped",tour,lease,"Custody or location changed");NextPickup(tour,transport,frame);return;
            }
            // Intent is durable in the save before native removal is observed.
            lease.ServiceState=3;
            var lane=EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane;
            if(Live(lane)&&!EntityManager.HasComponent<PathfindUpdated>(lane))EntityManager.AddComponent<PathfindUpdated>(lane);
            // Record proof while the parked bike is still live, before native deletion is requested.
            ServiceEvent("loading_started",tour,lease,"Native endpoint and empty custody verified; awaiting entity deletion");
            EntityManager.AddComponent<Deleted>(lease.Bike);
            PauseLoadingForTest(tour);
            return;
        }
        if(lease.ServiceState==3)
        {
            if(EntityManager.Exists(lease.Bike))return;
            if(!_fleets.MarkCargo(lease.Station.Fleet,lease.Id))throw new InvalidOperationException("Cargo transition refused");
            RemoveCustodian(lease);lease.ServiceState=4;
            ServiceEvent("bike_loaded",tour,lease,"Native bike removal observed; exactly one credit moved from held to cargo");
            tour.Index++;NextPickup(tour,transport,frame);
        }
    }
    private void NextPickup(DistributionTour t,DistributionVanSystem transport,uint frame)
    {
        if(!_distribution.enabled)CancelUnloaded(t);
        while(t.Index<t.Assets.Count&&(!_providerLeases.TryGetValue(t.Assets[t.Index],out var l)||l.ServiceState!=2||!DistributionPolicy.OwnsClaim(l.Operation,t.Id)))t.Index++;
        if(t.Index<t.Assets.Count&&_distribution.enabled)
        {
            var target = PickupTarget(_providerLeases[t.Assets[t.Index]]);
            var trip = transport.Get(t.Id);
            if (trip != null && transport.AtPickup(trip, target)) return;
            if(!transport.Route(t.Id,target))t.RetryAt=frame+512;
        }
        else
        {
            if(TryRoundTopUp(t,transport,frame))
            {
                if(t.Index<t.Assets.Count)NextPickup(t,transport,frame);
                return;
            }
            t.State=1;RouteDelivery(t,transport,frame);
        }
    }
    private void ReleasePickup(ProviderLease lease,string operation)
    {
        if(lease.ServiceState!=2||!DistributionPolicy.OwnsClaim(lease.Operation,operation))return;
        if (lease.NativeRecoveryPickup) { lease.ServiceState = 6; lease.Operation = ""; return; }
        if (lease.StationStock)
        {
            if (_fleets.Release(lease.Station.Fleet, lease.Id)) _providerLeases.Remove(lease.Id);
            return;
        }
        if(_fleets.MarkIdle(lease.Station.Fleet,lease.Id)){lease.ServiceState=1;lease.Operation="";}
    }
    private void CancelUnloaded(DistributionTour tour)
    {
        foreach(var id in tour.Assets)if(_providerLeases.TryGetValue(id,out var lease))ReleasePickup(lease,tour.Id);
        Account(tour.DestinationEpoch)?.Inventory.CancelInbound(tour.Id);
    }
    private List<ProviderLease> Cargo(DistributionTour t) => t.Assets.Where(id=>_providerLeases.ContainsKey(id))
        .Select(id=>_providerLeases[id]).Where(l=>l.ServiceState==4&&l.Operation==t.Id).ToList();
    private bool ReserveDestination(DistributionTour tour,ProviderStation destination,int count)
    {
        Account(tour.DestinationEpoch)?.Inventory.CancelInbound(tour.Id);
        tour.DestinationEpoch=destination.Fleet.Epoch;
        return destination.Inventory.TryReserveInbound(tour.Id,Math.Min(count,ReceivingSlots(destination)));
    }
    private void RouteDelivery(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        var cargo=Cargo(tour);
        if(cargo.Count==0){ReturnDepot(tour,transport);return;}
        var destination=Account(tour.DestinationEpoch);
        if(!Accessible(destination)||!destination!.Inventory.HasInbound(tour.Id)||ReceivingSlots(destination,tour.Id)<=0)
        {
            destination=_stations.Values.Where(s=>ReceivingSlots(s)>0 &&
                (!_distributionCooldown.TryGetValue(s.Fleet.Epoch,out var until)||frame>=until))
                .OrderBy(s=>(double)s.Inventory.Stored/s.Inventory.Capacity).FirstOrDefault();
            if(destination==null||!ReserveDestination(tour,destination,cargo.Count))
            {tour.RetryAt=frame+4096;tour.Reason="Waiting for receiving capacity; cargo retained";return;}
        }
        if(!transport.Route(tour.Id,destination!.Building)){tour.RetryAt=frame+1024;tour.Reason="Waiting for usable delivery van";}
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
        var lanes=0;var capacity=0;var parked=0;var fee=0;
        VehicleUtils.GetParkingData(this,destination.Building,ref lanes,ref capacity,ref parked,ref fee);
        var delivered=0;
        foreach(var lease in Cargo(tour))
        {
            if(parked+delivered>=capacity||!destination.Inventory.HasDockForDelivery)
            {
                ServiceEvent("delivery_blocked",tour,lease,$"Receiving parking or shared docks full: native occupied={parked}, capacity={capacity}, delivered this stop={delivered}");
                break;
            }
            ServiceEvent("delivery_ready",tour,lease,"Physical arrival and receiving capacity verified; synchronous pre-commit counters");
            if(!_fleets.Deliver(lease.Station.Fleet,lease.Id,destination.Fleet,tour.Id))break;
            _providerLeases.Remove(lease.Id);delivered++;
            ServiceEvent("bike_delivered",tour,lease,"Confirmed native arrival; atomic source-to-destination stock transfer");
        }
        destination.Inventory.CancelInbound(tour.Id);
        if(Cargo(tour).Count>0)
        {
            _distributionCooldown[destination.Fleet.Epoch]=frame+4096;
            tour.DestinationEpoch="";tour.RetryAt=frame+512;RouteDelivery(tour,transport,frame);
        }
        else ReturnDepot(tour,transport);
    }
    private void ReturnDepot(DistributionTour tour,DistributionVanSystem transport)
    {
        CancelUnloaded(tour);tour.State=2;
        var source=Account(tour.SourceEpoch);
        if(!Accessible(source))source=_stations.Values.FirstOrDefault(s=>Accessible(s));
        var trip = transport.Get(tour.Id);
        if (source != null && trip != null && transport.AtPickup(trip, source.Building))
        {
            ServiceEvent("tour_completed",tour,null,"Delivery ended at the dispatch depot; empty van retired at its actual road endpoint");
            transport.Remove(tour.Id);return;
        }
        if(source==null||!transport.Route(tour.Id,source.Building))
        {ServiceEvent("empty_van_retired",tour,null,"No reachable depot available; no cargo aboard");transport.Remove(tour.Id);}
    }
    private bool PickupReady(string key,uint frame) => !_pickupCooldown.TryGetValue(key,out var until)||frame>=until;
    private bool LoadingPending(DistributionTour tour) => tour.Assets.Any(id =>
        _providerLeases.TryGetValue(id, out var l) && l.ServiceState == 3 && DistributionPolicy.OwnsClaim(l.Operation, tour.Id));
    private bool EnsureRecoveryPoint(DistributionTour tour)
    {
        if (Live(tour.Recovery))
        {
            if (!tour.RecoveryPositionKnown) { tour.RecoveryPosition = Position(tour.Recovery); tour.RecoveryPositionKnown = true; }
            return true;
        }
        if (!tour.RecoveryPositionKnown) return false;
        tour.Recovery = EntityManager.CreateEntity(typeof(Transform), typeof(CityBikesRecoveryPoint));
        EntityManager.SetComponentData(tour.Recovery, new Transform(tour.RecoveryPosition, quaternion.identity));
        return true;
    }
    private void HandleRouteFailure(DistributionTour tour,DistributionTrip trip,DistributionVanSystem transport,uint frame)
    {
        var action = DistributionPolicy.FailureAction(LoadingPending(tour), Cargo(tour).Count, Live(trip.Van), tour.State == 3);
        if (action == DistributionFailureAction.AwaitLoading) { tour.RetryAt = frame + 64; return; }
        tour.Reason=trip.Error;
        if(tour.State==0 && tour.Index<tour.Assets.Count && _providerLeases.TryGetValue(tour.Assets[tour.Index],out var pickup) && pickup.ServiceState==2 && DistributionPolicy.OwnsClaim(pickup.Operation,tour.Id))
        {
            _pickupCooldown[pickup.StationStock?"station:"+pickup.Station.Fleet.Epoch:"asset:"+pickup.AssetId]=frame+32768;
            if(!pickup.StationStock&&Live(pickup.Bike)&&EntityManager.HasComponent<ParkedCar>(pickup.Bike))
                _pickupCooldown["parking:"+ProbeJournal.Key(EntityManager.GetComponentData<ParkedCar>(pickup.Bike).m_Lane)]=frame+4096;
        }
        ServiceEvent("route_failed",tour,null,trip.Error);
        if (action == DistributionFailureAction.RetireEmpty)
        {
            CancelUnloaded(tour);
            var receiverDelay=DistributionPolicy.EmptyFailureReceiverCooldown(tour.State);
            if(receiverDelay>0)_distributionCooldown[tour.DestinationEpoch]=frame+receiverDelay;
            tour.State=2;transport.Remove(tour.Id);return;
        }
        CancelUnloaded(tour);
        tour.Retries++;tour.RetryAt=frame+4096;
        if (action == DistributionFailureAction.RecoverCargo)
        {
            // A failed replacement never carried the cargo: keep its original rendezvous.
            if (tour.State != 3)
            { tour.RecoveryPosition=trip.LastPosition; tour.RecoveryPositionKnown=true; }
            EnsureRecoveryPoint(tour); tour.State=3;
            ServiceEvent("cargo_recovery_required",tour,null,"Van lost; cargo retained at its verified stranded location");
            transport.Remove(tour.Id);return;
        }
        if (action == DistributionFailureAction.RetryRecovery)
        {
            if (EnsureRecoveryPoint(tour)) transport.Route(tour.Id,tour.Recovery);
            else tour.Reason="Cargo quarantined: no verified recovery position";
            return;
        }
        var failedDelivery=DistributionPolicy.FailureInvalidatesReceiver(tour.State);
        if(failedDelivery&&!string.IsNullOrEmpty(tour.DestinationEpoch))_distributionCooldown[tour.DestinationEpoch]=frame+16384;
        var receiver=Account(tour.DestinationEpoch);tour.State=1;
        // A failed collection stop says nothing about access to the receiver.
        // Reclaim its receiving slots and deliver useful cargo before trying elsewhere.
        if(!failedDelivery&&Accessible(receiver)&&ReserveDestination(tour,receiver!,Cargo(tour).Count))
        {
            tour.RetryAt=frame;ServiceEvent("pickup_failed_delivering",tour,null,"Pickup failed; retained original receiver for loaded cargo");
            RouteDelivery(tour,transport,frame);return;
        }
        tour.DestinationEpoch="";RouteDelivery(tour,transport,frame);
    }
    private void RecoverMissingVan(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        if (LoadingPending(tour)) { tour.RetryAt=frame+64; return; }
        if(Cargo(tour).Count==0){CancelUnloaded(tour);_tours.Remove(tour.Id);return;}
        if(!EnsureRecoveryPoint(tour)){tour.Reason="Cargo quarantined: no verified recovery position";tour.RetryAt=frame+4096;return;}
        var source=_stations.Values.FirstOrDefault(s=>Accessible(s) &&
            _tours.Values.Count(t=>t.Id!=tour.Id && t.SourceEpoch==s.Fleet.Epoch)<_distribution.vansPerStation);
        if(source!=null&&transport.Begin(tour.Id,source.Building,tour.Recovery,tour.Heavy))
        {tour.SourceEpoch=source.Fleet.Epoch;tour.State=3;ServiceEvent("recovery_dispatched",tour,null,"Replacement van travelling to stranded cargo");}
        else tour.RetryAt=frame+4096;
    }
    private void ServiceEvent(string name,DistributionTour? tour,ProviderLease? lease,string reason)
    {
        var trip=tour==null?null:World.GetOrCreateSystemManaged<DistributionVanSystem>().Get(tour.Id);
        var inventories=_stations.Values.Select(s=>s.Inventory).ToList();
        var vanPosition = default(float3);
        var hasVanPosition = trip != null && TryServicePosition(trip.Van, out vanPosition);
        var row=new DistributionEvent {session=_distributionSession,eventName=name,tour=tour?.Id??"",asset=lease?.AssetId??"",
            frame=_simulation.frameIndex,van=ProbeJournal.Key(trip?.Van??Entity.Null),target=ProbeJournal.Key(trip?.Target??Entity.Null),
            plannedBikes=tour?.Assets.Count??0,plannedStops=tour?.PlannedStops??0,plannedMetres=tour?.PlannedDistance??0,
            vehicleCapacity=tour?.Capacity??0,heavy=tour?.Heavy??false,
            roadEstimates=World.GetOrCreateSystemManaged<DistributionVanSystem>().CollectionCostRequests,
            pendingRoadEstimates=World.GetOrCreateSystemManaged<DistributionVanSystem>().CollectionCostPending,
            reason=reason,distance=trip?.Distance??0,source=lease?.Station.Fleet.Epoch??"",destination=tour?.DestinationEpoch??"",
            nativeRecovery=lease?.NativeRecoveryPickup??false,recoveryMarker=ProbeJournal.Key(lease?.Custodian??Entity.Null),
            recoveryX=lease?.LastBikePosition.x??0,recoveryY=lease?.LastBikePosition.y??0,recoveryZ=lease?.LastBikePosition.z??0,
            loan=lease?.Id??"",stationStock=lease?.StationStock??false,sourceFleet=lease?.Station.Inventory.FleetSize??0,sourceStored=lease?.Station.Inventory.Stored??0,
            destinationFleet=Account(tour?.DestinationEpoch??"")?.Inventory.FleetSize??0,
            destinationStored=Account(tour?.DestinationEpoch??"")?.Inventory.Stored??0,
            assetState=lease?.ServiceState??-1,bikeExists=lease!=null&&EntityManager.Exists(lease.Bike),
            endpoint=ProbeJournal.Key(trip?.EndpointLane??Entity.Null),
            pathEnd=trip!=null&&Live(trip.Van)&&EntityManager.HasComponent<CarCurrentLane>(trip.Van)&&VehicleUtils.PathEndReached(EntityManager.GetComponentData<CarCurrentLane>(trip.Van)),
            endpointDistance=hasVanPosition?math.distance(vanPosition,trip!.Endpoint):-1,
            fleet=inventories.Sum(i=>i.FleetSize),stored=inventories.Sum(i=>i.Stored),
            offered=inventories.Sum(i=>i.Offered),rented=inventories.Sum(i=>i.Rented),idle=inventories.Sum(i=>i.Idle),
            held=inventories.Sum(i=>i.Held),cargo=inventories.Sum(i=>i.Cargo),cleanup=inventories.Sum(i=>i.CleanupPending),inbound=inventories.Sum(i=>i.Inbound),tours=_tours.Count};
        if (hasVanPosition)
        {
            row.vanX=vanPosition.x; row.vanY=vanPosition.y; row.vanZ=vanPosition.z;
            if (lease != null)
            {
                var pickup = PickupTarget(lease); row.pickupTarget=ProbeJournal.Key(pickup);
                if(name=="loading_started"&&!lease.StationStock&&!lease.NativeRecoveryPickup)
                {
                    row.loadingAccessChecked=true;
                    row.loadingAccessValid=World.GetOrCreateSystemManaged<DistributionVanSystem>().PickupAccessProof(trip!,lease.Bike,out row.loadingWalk,out var loadingRoad);
                    row.loadingRoad=ProbeJournal.Key(loadingRoad);row.loadingLane=ProbeJournal.Key(trip!.EndpointLane);
                    row.loadingHighway=Live(trip.EndpointLane)&&EntityManager.HasComponent<Game.Net.CarLane>(trip.EndpointLane)&&
                        (EntityManager.GetComponentData<Game.Net.CarLane>(trip.EndpointLane).m_Flags&Game.Net.CarLaneFlags.Highway)!=0;
                }
                if (Live(pickup) && EntityManager.HasComponent<Transform>(pickup)) row.pickupDistance=math.distance(vanPosition,Position(pickup));
            }
        }
        var path=Path.Combine(_journal.DirectoryPath,"distribution-events.jsonl");
        try { BoundedJournal.Append(path,JsonUtility.ToJson(row)); }
        catch(IOException e){Mod.Log.Warn("City Bikes evidence journal unavailable: "+e.Message);}
        catch(UnauthorizedAccessException e){Mod.Log.Warn("City Bikes evidence journal inaccessible: "+e.Message);}
    }
    private void SerializeDistribution<TWriter>(TWriter w) where TWriter:IWriter
    {
        w.Write(JsonUtility.ToJson(_distribution)); w.Write(_reliefStations.Count);
        foreach (var id in _reliefStations) w.Write(id);
        w.Write(_tours.Count);
        foreach(var t in _tours.Values)
        {
            w.Write(t.Id);w.Write(t.SourceEpoch);w.Write(t.DestinationEpoch);w.Write(t.Reason);w.Write(t.State);w.Write(t.Index);w.Write(t.Retries);w.Write(t.RetryAt);w.Write(t.Recovery);w.Write(t.RecoveryPosition);w.Write(t.RecoveryPositionKnown);
            w.Write(t.Capacity);w.Write(t.Heavy);
            w.Write(t.Assets.Count);foreach(var a in t.Assets)w.Write(a);
        }
    }
    private void DeserializeDistribution<TReader>(TReader r, int schema) where TReader:IReader
    {
        _tours.Clear();r.Read(out string settings);_distribution=JsonUtility.FromJson<DistributionSettings>(settings);
        if(!_distribution.Valid())throw new InvalidOperationException("Invalid saved service settings");
        _reliefStations.Clear();
        if (schema >= 2)
        {
            r.Read(out int reliefCount); CheckCount(reliefCount);
            for (var i = 0; i < reliefCount; i++) { r.Read(out string id); _reliefStations.Add(id); }
        }
        r.Read(out int count);CheckCount(count);
        for(var n=0;n<count;n++)
        {
            var t=new DistributionTour();r.Read(out t.Id);r.Read(out t.SourceEpoch);r.Read(out t.DestinationEpoch);r.Read(out t.Reason);r.Read(out t.State);r.Read(out t.Index);r.Read(out t.Retries);r.Read(out t.RetryAt);r.Read(out t.Recovery);
            if(schema>=4){r.Read(out t.RecoveryPosition);r.Read(out t.RecoveryPositionKnown);}
            if(schema>=6){r.Read(out t.Capacity);r.Read(out t.Heavy);}else t.Capacity=_distribution.vanCapacity;
            if(t.Capacity<1||t.Capacity>200||t.Heavy&&t.Capacity!=200&&t.Capacity!=90)throw new InvalidOperationException("Invalid saved collector capacity");
            t.ExtraBatches=2; // Existing saved tours deliver their manifest without expanding it.
            r.Read(out int assets);CheckCount(assets);for(var i=0;i<assets;i++){r.Read(out string id);t.Assets.Add(id);}_tours.Add(t.Id,t);
        }
        _distributionRestored=true;
    }
}
