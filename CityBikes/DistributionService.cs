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

public struct CityBikesRecoveryPoint : IComponentData, ISerializable
{
    public int Marker;
    public void Serialize<TWriter>(TWriter w) where TWriter:IWriter => w.Write(Marker);
    public void Deserialize<TReader>(TReader r) where TReader:IReader => r.Read(out Marker);
}
[Serializable]
internal sealed class DistributionCaptureTour
{
    public string tour = "", van = "", recoveryTarget = "";
    public bool cargoDetached;
}

[Serializable]
internal sealed class DistributionCaptureCargo
{
    public string tour = "", asset = "", loan = "", source = "", van = "";
    public bool stationStock;
}

[Serializable]
internal sealed class DistributionCaptureStranded
{
    public string asset = "", loan = "", recoveryMarker = "";
    public float recoveryX, recoveryY, recoveryZ;
}

[Serializable]
internal sealed class DistributionEvent
{
    public string session="", eventName="", tour="", van="", target="", asset="", reason="", source="", destination="", loan="", endpoint="";
    public uint frame;
    public int captureSchema = 1;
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
    public bool localRound,widerDelivery;
    public int tourCargo,receivingSlots,batchTarget,pickupFailures;
    public float eligibleWaitMinutes,partialWaitMinutes,localityMetres,tripBudgetMetres,fallbackMetres;
    public DistributionCaptureTour[]? inheritedTours;
    public DistributionCaptureCargo[]? inheritedCargo;
    public DistributionCaptureCargo[]? pendingLoads;
    public DistributionCaptureStranded[]? strandedBikes;
}

public partial class BikeshareProbeSystem
{
    private readonly Dictionary<string,DistributionTour> _tours=new Dictionary<string,DistributionTour>();
    private DistributionSettings _distribution=new DistributionSettings();
    private DateTime _nextDistributionRead;
    private uint _lastDispatch, _lastDistributionStatus;
    private readonly CandidateSweep<string> _dispatchReceivers = new CandidateSweep<string>(
        waitFrames: CollectionSeedSearch.SweepLifetime(CollectionSeedSearch.MaxGroups));
    private readonly Dictionary<string,uint> _distributionCooldown=new Dictionary<string,uint>();
    private readonly Dictionary<Entity,bool> _dispatchLoadingAccess=new Dictionary<Entity,bool>();
    private readonly Dictionary<string,uint> _pickupCooldown=new Dictionary<string,uint>();
    private string _distributionSession=Guid.NewGuid().ToString("N");
    private string? _distributionInterruptedSession;
    private string _distributionRecordedSession = "";
    private DateTime _distributionJournalRetryAt;
    private uint? _distributionCaptureRevision;
    private bool _distributionCaptureMarkerPending;
    internal bool FollowDistributionVan => _distribution.focusVan;
    private bool _distributionRestored;
    private readonly CollectionWaitBook _collectionWaits=new CollectionWaitBook();
    private readonly HashSet<string> _reliefStations = new HashSet<string>();
    private string DistributionControl => Path.Combine(_journal.DirectoryPath,"distribution-control.json");
    private ProviderStation? Account(string epoch) => _stations.Values.FirstOrDefault(s=>s.Fleet.Epoch==epoch);
    internal string DistributionSummary { get; private set; } = "Waiting for city";
    private bool Accessible(ProviderStation? station) => station!=null&&station.Ready&&Live(station.Building)&&
        EntityManager.HasComponent<Game.Buildings.Building>(station.Building)&&
        World.GetOrCreateSystemManaged<DistributionVanSystem>().StationRoadAccess(station.Building,out _,out _);
    private int ReceivingSlots(ProviderStation? station,string reservation="")
    {
        // Legacy stations receive existing finite credits through physical deliveries.
        // Quarantine prevents automatic allocation, not inbound redistribution.
        if(station==null||!Accessible(station))return 0;
        var parking=StationParking(station.Building);
        var capacity=parking.IndoorCapacity;var parked=parking.IndoorParked;
        var own=station.Inventory.InboundFor(reservation);
        return DistributionPolicy.ReceivingSlots(station.Inventory.DeliverySlotsFor(reservation),capacity,parked,station.Inventory.Inbound-own,station.Inventory.Stored);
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
        var ledgers = CityBikesDiagnostics.Enabled
            ? _stations.Values.ToDictionary(station => station, station => station.Inventory.LedgerRevision)
            : null;
        ServiceFaultBoundary.Run(() => TickDistribution(frame), error =>
        {
            _distributionRetryAt = frame + 4096;
            Mod.Log.Error(error, "City Bikes distribution paused for retry; rentals remain active");
        }, error => Mod.Log.Error(error, "City Bikes distribution error reporting failed"));
        if (ledgers != null)
            foreach (var entry in ledgers)
                if (entry.Key.Inventory.LedgerRevision != entry.Value)
                    WriteProviderLedger(entry.Key, frame, "provider_ledger_checkpoint");
    }
    private void ResetDistribution()
    {
        _distributionSession=Guid.NewGuid().ToString("N");
        _distributionCaptureRevision = null;
        _distributionCaptureMarkerPending = false;
        _distributionRetryAt=0;
        _tours.Clear();_collectionWaits.Reset();_roundDrafts.Clear();_reliefStations.Clear();_distributionCooldown.Clear();_pickupCooldown.Clear();_distributionRestored=false;
        _lastDispatch=_lastDistributionStatus=0;_nextDistributionRead=default;
        _dispatchReceivers.Reset();
        _depotRouteCooldown.Clear();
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
        try {var settings=new DistributionSettings();JsonUtility.FromJsonOverwrite(File.ReadAllText(DistributionControl),settings);if(settings.Valid())_distribution=settings;}
        catch(Exception e){Mod.Log.Warn("City Bikes keeping valid service settings: "+e.Message);}

        if(_distribution.fundLegacyStations&&_stations.Count>0)
        {
            foreach(var s in _stations.Values.Where(s=>s.LegacyQuarantined&&s.Inventory.FleetSize==0))
            {
                for(var i=0;i<s.Inventory.Capacity;i++)s.Inventory.ReceiveDeliveredBike();
                if (CityBikesDiagnostics.Enabled)
                    _journal.Write(new Observation
                    {
                        eventName = "provider_ledger_funded", frame = _simulation.frameIndex,
                        poolEpoch = s.Fleet.Epoch, sourceStation = ProbeJournal.Key(s.Building),
                        capacity = s.Inventory.Capacity,
                    });
                WriteProviderLedger(s, _simulation.frameIndex, "provider_ledger_checkpoint");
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
        // Collect completed estimates before any caller spends the next bounded budget.
        transport.BeginCollectionPlanning(frame/512*512);
        // Cargo already blocking a loading point gets route work before new pickups.
        foreach(var tour in _tours.Values.OrderBy(t=>DistributionPolicy.TourWorkPriority(t.State,Cargo(t).Count>0)).ToArray())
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
        if(frame-_lastDispatch>=512)
        {
            _lastDispatch=frame;
            var clock=World.GetOrCreateSystemManaged<TimeSystem>().GetCurrentDateTime();
            UpdateReliefStations();
            var enabled=_distribution.enabled&&_journal.Configuration.providerEnabled;
            _collectionWaits.Tick(clock.TimeOfDay.TotalMinutes,enabled,_stations.Values.Any(s=>_reliefStations.Contains(s.Fleet.Epoch)&&ReceivingSlots(s)>0),_distribution.nightStart,_distribution.nightEnd);
            _collectionWaits.Prune(_providerLeases.Values.Where(CollectibleReturn).Select(l=>l.Id)
                .Concat(_stations.Values.Where(s=>s.Inventory.Stored>DistributionPolicy.Target(s.Inventory.Capacity,
                    DistributionPolicy.IsNight(clock.TimeOfDay.TotalHours,_distribution.nightStart,_distribution.nightEnd),_distribution.dayTargetPercent,_distribution.nightTargetPercent)).Select(s=>"donor:"+s.Fleet.Epoch)));
            if(enabled)Dispatch(transport,frame);
        }
        if(frame-_lastDistributionStatus>=2048)
        {
            _lastDistributionStatus=frame; WriteServiceState("service-state.json");
            var now=World.GetOrCreateSystemManaged<TimeSystem>().GetCurrentDateTime();
            DistributionSummary=$"City Bikes: {(_distribution.enabled?"collection enabled":"collection draining")}, time={now:HH:mm}, tours={_tours.Count}, returned={_providerLeases.Values.Count(l=>l.ServiceState==1)}, cargo={_providerLeases.Values.Count(l=>l.ServiceState==4)}";
            CityBikesSettings.StatusText = DistributionSummary+"\n"+string.Join("\n",_stations.Values.Select(s=>$"{StationLabel(s)}: {AvailableAt(s)} available at station, {s.Inventory.Rented} rented, {s.Inventory.Idle+s.Inventory.Held} awaiting pickup, {s.Inventory.Cargo} in transit, {s.Inventory.Inbound} inbound. {(s.LegacyQuarantined?"Awaiting shared-bike delivery or explicit fleet initialization":!Accessible(s)?"No van road access":"Ready")}"))+
                string.Concat(_tours.Values.Where(t=>!string.IsNullOrEmpty(t.Reason)).Select(t=>"\nCollection van: "+t.Reason));
            if(CityBikesDiagnostics.Enabled)File.WriteAllText(Path.Combine(_journal.DirectoryPath,"distribution-status.txt"),DistributionSummary+"\n"+
                string.Join("\n",_stations.Values.Select(s=>$"{s.Prefab} {ProbeJournal.Key(s.Building)}: fleet={s.Inventory.FleetSize}, stored={s.Inventory.Stored}, offered={s.Inventory.Offered}, rented={s.Inventory.Rented}, returned={s.Inventory.Idle}, inbound={s.Inventory.Inbound}, cargo={s.Inventory.Cargo}, road={Accessible(s)}, legacy={s.LegacyQuarantined}"))+"\n"+
                string.Join("\n",_tours.Values.Select(t=>$"{t.Id}: state={t.State}, assets={t.Assets.Count}, next={t.Index}, reason={t.Reason}")));
        }
    }
    private string StationLabel(ProviderStation station)
    {
        var localization=Game.SceneFlow.GameManager.instance.localizationManager;
        return localization.activeDictionary.TryGetValue($"Assets.NAME[{station.Prefab}]",out var label)?label:"Bikeshare station";
    }
    private void UpdateReliefStations()
    {
        foreach (var station in _stations.Values)
        {
            if (DistributionPolicy.ContinueRelief(station.Inventory.Stored, station.Inventory.Capacity,
                _distribution.shortagePercent, _distribution.dayTargetPercent, _reliefStations.Contains(station.Fleet.Epoch)))
                _reliefStations.Add(station.Fleet.Epoch);
            else _reliefStations.Remove(station.Fleet.Epoch);
        }
    }
    // A stranded manifest is cargo custody, not an active vehicle. Pre-spawn
    // requests do reserve slots so recovery and ordinary dispatch share one limit.
    private int ActiveCollectors(DistributionVanSystem transport)=>transport.Trips.Count(t=>DistributionPolicy.UsesCollectorSlot(t.State,Live(t.Van)));
    private int SourceCollectors(string epoch,DistributionVanSystem transport)=>_tours.Values.Count(t=>
        t.SourceEpoch==epoch&&transport.Get(t.Id) is DistributionTrip trip&&DistributionPolicy.UsesCollectorSlot(trip.State,Live(trip.Van)));
    private void Dispatch(DistributionVanSystem transport,uint frame)
    {
        if(ActiveCollectors(transport)>=_distribution.maxVans)return;
        _dispatchLoadingAccess.Clear();
        transport.BeginCollectionPlanning(frame);
        var now=World.GetOrCreateSystemManaged<TimeSystem>().GetCurrentDateTime();
        var night=DistributionPolicy.IsNight(now.TimeOfDay.TotalHours,_distribution.nightStart,_distribution.nightEnd);
        var returnedAvailable=_providerLeases.Values.Any(l=>CollectiblePickup(l,transport,frame));
        bool Eligible(ProviderStation s) => ReceivingSlots(s)>0&&
            (night?returnedAvailable||s.Inventory.Stored+s.Inventory.Inbound<DistributionPolicy.Target(s.Inventory.Capacity,true,_distribution.dayTargetPercent,_distribution.nightTargetPercent):
            _reliefStations.Contains(s.Fleet.Epoch));
        DispatchCandidate? best=null;
        var pending=false;
        foreach (var epoch in _dispatchReceivers.Batch(() => _stations.Values.Where(Eligible)
            .OrderBy(s => (double)(s.Inventory.Stored+s.Inventory.Inbound)/s.Inventory.Capacity)
            .ThenBy(s => s.Fleet.Epoch, StringComparer.Ordinal).Select(s => s.Fleet.Epoch)))
        {
            var destination = Account(epoch);
            if (destination == null || !Eligible(destination)) continue;
            if(_distributionCooldown.TryGetValue(destination.Fleet.Epoch,out var retry)&&frame<retry)continue;
            var sources=_stations.Values.Where(s=>Accessible(s)&&SourceCollectors(s.Fleet.Epoch,transport)<_distribution.vansPerStation&&
                DistributionPolicy.CanServeOtherStation(s==destination,_reliefStations.Contains(s.Fleet.Epoch),
                    s.Inventory.Stored,s.Inventory.Inbound,DistributionPolicy.Target(s.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)))
                .OrderBy(s=>math.distancesq(Position(s.Building),Position(destination.Building))).Take(3);
            foreach(var source in sources)
            {
                var vehicleCapacity=DistributionPolicy.CollectorCapacity(source.Inventory.Capacity,transport.HeavyReady,_distribution.vanCapacity);
                var deficit=Math.Max(0,DistributionPolicy.Target(destination.Inventory.Capacity,night,_distribution.dayTargetPercent,_distribution.nightTargetPercent)-destination.Inventory.Stored-destination.Inventory.Inbound);
                var needed=DistributionPolicy.PickupAllowance(night,returnedAvailable,ReceivingSlots(destination),deficit,vehicleCapacity);
                if(needed<1)continue;
                var minimum=DistributionPolicy.MinimumDispatchLoad(_distribution.vanCapacity);
                var key="dispatch:"+source.Fleet.Epoch+":"+destination.Fleet.Epoch+":"+night;
                var tryTruck=needed>_distribution.vanCapacity;
                var ready=PlanCollectionRound(key,source.Building,destination,transport,frame,night,needed,
                    tryTruck?Math.Max(32,_distribution.maxStops):_distribution.maxStops,
                    tryTruck,_distribution.tripBudgetMetres,false,out var draft,out var plan,minimum);
                // A van-sized manifest must use van route costs and its own stop limit.
                if(tryTruck&&plan.NeedsVanRoute(_distribution.vanCapacity))
                {
                    pending|=plan.Pending;
                    ready=PlanCollectionRound(key,source.Building,destination,transport,frame,night,Math.Min(needed,_distribution.vanCapacity),
                        _distribution.maxStops,false,_distribution.tripBudgetMetres,false,out draft,out plan,minimum);
                }
                pending|=plan.Pending;
                if(!ready||draft==null||draft.Wait==null)continue;
                if(!DistributionPolicy.CanDispatch(plan.Bikes,_distribution.vanCapacity,draft.Wait.Minutes,_distribution.partialWaitMinutes))
                {
                    if(!draft.Wait.Announced)
                    {draft.Wait.Announced=true;ServiceEvent("collection_waiting",null,null,$"Local group has {plan.Bikes} bikes; waiting up to {_distribution.partialWaitMinutes} eligible game minutes for a fuller van; bikes remain available to renters");}
                    continue;
                }
                if(best==null||CollectionRoutePlanner.Better(plan,best.Plan,_distribution.vanCapacity))
                    best=new DispatchCandidate{Source=source,Destination=destination,Draft=draft,Plan=plan,Key=key};
            }
        }
        _dispatchReceivers.AfterAttempt(best==null&&pending,frame);
        if(best==null)return;
        var wait=best.Draft.Wait!;
        var tour=new DistributionTour {Id=Guid.NewGuid().ToString("N"),SourceEpoch=best.Source.Fleet.Epoch,DestinationEpoch=best.Destination.Fleet.Epoch,
            Night=night,PlannedStops=best.Plan.Stops.Count,PlannedDistance=best.Plan.Distance,LocalRound=true,
            Locality=_distribution.localityMetres,TripBudget=_distribution.tripBudgetMetres,FallbackDistance=_distribution.fallbackMetres,WaitMinutes=wait.Minutes,BatchTarget=_distribution.vanCapacity,WaitThreshold=_distribution.partialWaitMinutes};
        if(!best.Destination.Inventory.TryReserveInbound(tour.Id,best.Plan.Bikes))return;
        ReserveRound(tour,best.Draft,best.Plan,transport,frame);_roundDrafts.Remove(best.Key);
        if(!DistributionPolicy.CanDispatch(tour.Assets.Count,_distribution.vanCapacity,wait.Minutes,_distribution.partialWaitMinutes))
        {CancelUnloaded(tour);return;}
        best.Destination.Inventory.ResizeInbound(tour.Id,tour.Assets.Count);
        tour.Heavy=DistributionPolicy.UseHeavy(tour.Assets.Count,_distribution.vanCapacity);
        tour.Capacity=tour.Heavy?90:_distribution.vanCapacity;
        var anchor=best.Draft.Groups[best.Plan.Anchor].Anchor;
        tour.CollectionArea=transport.RetainCollectionArea(anchor);tour.AreaPosition=anchor.Position;
        if(tour.CollectionArea==Entity.Null){CancelUnloaded(tour);return;}
        _tours.Add(tour.Id,tour);
        if(!transport.Begin(tour.Id,best.Source.Building,PickupTarget(_providerLeases[tour.Assets[0]]),tour.Heavy))
        {CancelUnloaded(tour);transport.ReleaseCollectionArea(tour.CollectionArea);_tours.Remove(tour.Id);return;}
        _collectionWaits.Dispatched(wait);
        _dispatchReceivers.Reset();
        ServiceEvent("tour_dispatched",tour,null,$"{(night?"Overnight collection":"Daytime shortage relief")}; {(tour.Assets.Count>=_distribution.vanCapacity?"full load":"partial load after eligible wait")}; waited {wait.Minutes:F2} game minutes");
    }
    private sealed class DispatchCandidate
    {
        public ProviderStation Source=null!,Destination=null!;
        public RoundDraft Draft=null!;
        public CollectionPlan Plan=null!;
        public string Key="";
    }
    private bool CollectiblePickup(ProviderLease lease,DistributionVanSystem transport,uint frame)
    {
        if(!CollectibleReturn(lease)||!PickupReady("asset:"+lease.AssetId,frame))return false;
        var lane=EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane;
        var key="parking:"+ProbeJournal.Key(lane);
        if(!PickupReady(key,frame))return false;
        if(_dispatchLoadingAccess.TryGetValue(lane,out var accessible))return accessible;
        var access=transport.CheckLoadingAccess(lease.Bike);
        accessible=access==LoadingAccess.Reachable;
        _dispatchLoadingAccess[lane]=accessible;
        if(access==LoadingAccess.Unknown)return false; // Retry on the next dispatch pass.
        if(!accessible)
        {
            if(BeginUnreachableReturn(lease, access))return false;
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
            if(CargoDepotPolicy.CanForgetReturn(tour.State,Cargo(tour).Count))
            {transport.ReleaseCollectionArea(tour.CollectionArea);_tours.Remove(tour.Id);return;}
            RecoverMissingVan(tour,transport,frame);return;
        }
        if(ResumeTourWork(tour,trip,transport,frame))return;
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
            if(Cargo(tour).Count>0){StageCargoAtDepot(tour,transport,frame);return;}
            ServiceEvent("tour_completed",tour,null,"Van returned to depot after physical deliveries");
            transport.Remove(tour.Id);return;
        }
        if(tour.State==1){Unload(tour,transport,frame);return;}
        if(tour.Index>=tour.Assets.Count){NextPickup(tour,transport,frame);return;}
        var token=tour.Assets[tour.Index];
        if(!_providerLeases.TryGetValue(token,out var lease)){tour.PickupFailures++;ServiceEvent("pickup_skipped",tour,null,"Reserved pickup no longer exists; delivering only surviving physical cargo");tour.Index++;NextPickup(tour,transport,frame);return;}
        if (!DistributionPolicy.OwnsClaim(lease.Operation, tour.Id) || lease.ServiceState != 2 && lease.ServiceState != 3)
        { tour.Index++; NextPickup(tour, transport, frame); return; }
        if(lease.ServiceState==2)
        {
            if (lease.NativeRecoveryPickup)
            {
                if (lease.Operation != tour.Id || !IntactNativeRecovery(lease) || !transport.AtPickup(trip, lease.Custodian))
                { SkipCollectionPickup(tour,lease,"Recovery pickup changed or could not be reached"); tour.Index++; NextPickup(tour, transport, frame); return; }
                if (!_fleets.MarkCargo(lease.Station.Fleet, lease.Id)) throw new InvalidOperationException("Native-loss recovery loading refused");
                lease.ServiceState = 4;
                ServiceEvent("bike_loaded", tour, lease, "Van reached verified native-loss recovery marker; held asset became cargo");
                RemoveCustodian(lease); tour.Index++; NextPickup(tour, transport, frame); return;
            }
            if (lease.StationStock)
            {
                if (lease.Operation != tour.Id || !Accessible(lease.Station) || !transport.AtPickup(trip, lease.Provider))
                { SkipCollectionPickup(tour,lease,"Donor pickup changed or could not be reached"); tour.Index++; NextPickup(tour,transport,frame); return; }
                if (!_fleets.MarkCargo(lease.Station.Fleet, lease.Id)) throw new InvalidOperationException("Donor loading refused");
                lease.ServiceState=4; ServiceEvent("bike_loaded",tour,lease,"Physical donor-station arrival; reserved stored asset became cargo");
                tour.Index++; NextPickup(tour,transport,frame); return;
            }
            if(lease.Operation!=tour.Id||!IntactReturned(lease)||!transport.AtPickup(trip,lease.Bike))
            {
                SkipCollectionPickup(tour,lease,"Custody or location changed");tour.Index++;NextPickup(tour,transport,frame);return;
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
    private void SkipCollectionPickup(DistributionTour tour,ProviderLease lease,string reason)
    {ReleasePickup(lease,tour.Id);tour.PickupFailures++;ServiceEvent("pickup_skipped",tour,lease,reason);}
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
        var failureDetails=trip.Error;
        try{if(CityBikesDiagnostics.Enabled)failureDetails=transport.DescribeRouteFailure(trip);}
        catch(Exception diagnosticError){Mod.Log.Warn("City Bikes route detail unavailable; preserving original failure: "+trip.Error+"; "+diagnosticError.Message);}
        ServiceEvent("route_failed",tour,null,failureDetails);
        if(tour.State==2&&Cargo(tour).Count>0&&Live(trip.Van))
        {
            _depotRouteCooldown[tour.SourceEpoch]=frame+16384;
            ReturnCargoToDepot(tour,transport,frame);return;
        }
        if(tour.LocalRound&&tour.State==0&&Live(trip.Van))
        {
            // A failed loading point does not cancel healthy stops elsewhere in the round.
            var failed=trip.Target;var lane=Entity.Null;
            if(Live(failed)&&EntityManager.HasComponent<ParkedCar>(failed))lane=EntityManager.GetComponentData<ParkedCar>(failed).m_Lane;
            foreach(var id in tour.Assets.Skip(tour.Index).ToArray())
            {
                if(!_providerLeases.TryGetValue(id,out var claim)||claim.ServiceState!=2)continue;
                var target=PickupTarget(claim);
                if(target==failed||lane!=Entity.Null&&Live(target)&&EntityManager.HasComponent<ParkedCar>(target)&&EntityManager.GetComponentData<ParkedCar>(target).m_Lane==lane)
                    ReleasePickup(claim,tour.Id);
            }
            tour.PickupFailures++;tour.Index=Math.Min(tour.Assets.Count,tour.Index+1);tour.RetryAt=frame;
            ServiceEvent("pickup_failed_continuing",tour,null,"Failed loading-point claims released; retaining healthy pickups and exact cargo");
            NextPickup(tour,transport,frame);return;
        }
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
            var failedReplacement=tour.State==3;
            if (!failedReplacement)
            { tour.RecoveryPosition=trip.LastPosition; tour.RecoveryPositionKnown=true; }
            EnsureRecoveryPoint(tour); tour.State=3;
            ServiceEvent(failedReplacement?"recovery_route_failed":"cargo_recovery_required",tour,null,failedReplacement?
                "Replacement did not reach stranded cargo; original location and cargo retained":"Van lost; cargo retained at its verified stranded location");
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
        if(Cargo(tour).Count==0){CancelUnloaded(tour);transport.ReleaseCollectionArea(tour.CollectionArea);_tours.Remove(tour.Id);return;}
        if(!EnsureRecoveryPoint(tour)){tour.Reason="Cargo quarantined: no verified recovery position";tour.RetryAt=frame+4096;return;}
        if(ActiveCollectors(transport)>=_distribution.maxVans)
        {tour.Reason="Waiting for a recovery vehicle slot; cargo retained";tour.RetryAt=frame+512;return;}
        var depots=_stations.Values.Where(s=>Accessible(s)&&SourceCollectors(s.Fleet.Epoch,transport)<_distribution.vansPerStation)
            .OrderBy(s=>s.Fleet.Epoch==tour.SourceEpoch?0:1)
            .ThenBy(s=>math.distancesq(Position(s.Building),tour.RecoveryPosition))
            .ThenBy(s=>s.Fleet.Epoch,StringComparer.Ordinal).ToList();
        var source=CargoDepotPolicy.FindRecoveryDepot(depots,tour,frame,s=>s.Fleet.Epoch,
            s=>PrepareCargoRecovery(tour,s,transport,frame));
        if(source!=null&&transport.Begin(tour.Id,source.Building,tour.Recovery,tour.Heavy))
        {tour.SourceEpoch=source.Fleet.Epoch;tour.State=3;ServiceEvent("recovery_dispatched",tour,null,"Replacement van travelling to stranded cargo");}
        else
        {
            tour.Reason="Cargo retained at its verified location; waiting for a feasible whole-load delivery";
            tour.RetryAt=frame+512;
        }
    }
    private void UpdateDistributionCapture(uint frame)
    {
        if (!CityBikesDiagnostics.Enabled) return;
        var revision = CityBikesDiagnostics.PreferenceRevision;
        var recoveringWrite = _distributionInterruptedSession == _distributionSession &&
            DateTime.UtcNow >= _distributionJournalRetryAt;
        if (_distributionCaptureRevision != revision || recoveringWrite)
        {
            var resumed = _distributionCaptureRevision.HasValue;
            if (resumed) _distributionSession = Guid.NewGuid().ToString("N");
            _distributionCaptureRevision = revision;
            _distributionCaptureMarkerPending = true;
            if (resumed) WriteServiceState("service-state.json");
        }
        if (!_distributionCaptureMarkerPending || DateTime.UtcNow < _distributionJournalRetryAt) return;

        _distributionCaptureMarkerPending = !WriteDistributionJournal(DistributionCaptureMarker(frame));
    }

    private DistributionEvent DistributionCaptureMarker(uint frame)
    {
        var transport = World.GetOrCreateSystemManaged<DistributionVanSystem>();
        var tours = _tours.Values.Select(tour => (Tour: tour, Trip: transport.Get(tour.Id))).ToArray();
        return new DistributionEvent
        {
            session = _distributionSession, eventName = "capture_started", frame = frame,
            inheritedTours = tours.Select(item => new DistributionCaptureTour
            {
                tour = item.Tour.Id,
                van = ProbeJournal.Key(item.Trip?.Van ?? Entity.Null),
                recoveryTarget = item.Tour.State == 3 && Live(item.Tour.Recovery) && item.Trip?.Target == item.Tour.Recovery
                    ? ProbeJournal.Key(item.Tour.Recovery) : "",
                cargoDetached = item.Tour.State == 3 ||
                    ((item.Trip == null || !Live(item.Trip.Van)) && Cargo(item.Tour).Count > 0),
            }).ToArray(),
            inheritedCargo = tours.SelectMany(item => Cargo(item.Tour)
                .Where(lease => lease.Station.Inventory.State(lease.Id) == 5 && !EntityManager.Exists(lease.Bike))
                .Select(lease => new DistributionCaptureCargo
                {
                    tour = item.Tour.Id, asset = lease.AssetId, loan = lease.Id, source = lease.Station.Fleet.Epoch,
                    stationStock = lease.StationStock,
                })).ToArray(),
            pendingLoads = tours.Where(item => item.Trip != null && item.Trip.Van != Entity.Null)
                .SelectMany(item => item.Tour.Assets.Where(id =>
                    _providerLeases.TryGetValue(id, out var lease) && lease.ServiceState == 3 &&
                    lease.Operation == item.Tour.Id && lease.Station.Inventory.State(id) == 4)
                .Select(id =>
                {
                    var lease = _providerLeases[id];
                    return new DistributionCaptureCargo
                    {
                        tour = item.Tour.Id, asset = lease.AssetId, loan = lease.Id, source = lease.Station.Fleet.Epoch,
                        van = ProbeJournal.Key(item.Trip!.Van), stationStock = lease.StationStock,
                    };
                })).ToArray(),
            strandedBikes = _providerLeases.Values.Where(lease => lease.NativeRecoveryPickup &&
                    (lease.ServiceState == 2 || lease.ServiceState == 6) && lease.Station.Inventory.State(lease.Id) == 4 &&
                    lease.LastBikePositionKnown && Live(lease.Custodian) && !EntityManager.Exists(lease.Bike))
                .Select(lease => new DistributionCaptureStranded
                {
                    asset = lease.AssetId, loan = lease.Id, recoveryMarker = ProbeJournal.Key(lease.Custodian),
                    recoveryX = lease.LastBikePosition.x, recoveryY = lease.LastBikePosition.y, recoveryZ = lease.LastBikePosition.z,
                }).ToArray(),
        };
    }

    private void ServiceEvent(string name,DistributionTour? tour,ProviderLease? lease,string reason)
    {
        if (!CityBikesDiagnostics.Enabled || _distributionCaptureMarkerPending || _distributionInterruptedSession != null ||
            DateTime.UtcNow < _distributionJournalRetryAt) return;
        var trip=tour==null?null:World.GetOrCreateSystemManaged<DistributionVanSystem>().Get(tour.Id);
        var inventories=_stations.Values.Select(s=>s.Inventory).ToList();
        var vanPosition = default(float3);
        var hasVanPosition = trip != null && TryServicePosition(trip.Van, out vanPosition);
        var row=new DistributionEvent {session=_distributionSession,eventName=name,tour=tour?.Id??"",asset=lease?.AssetId??"",
            frame=_simulation.frameIndex,van=ProbeJournal.Key(trip?.Van??Entity.Null),target=ProbeJournal.Key(trip?.Target??Entity.Null),
            plannedBikes=tour?.Assets.Count??0,plannedStops=tour?.PlannedStops??0,plannedMetres=tour?.PlannedDistance??0,
            vehicleCapacity=tour?.Capacity??0,heavy=tour?.Heavy??false,
            localRound=tour?.LocalRound??false,widerDelivery=tour?.WiderDelivery??false,tourCargo=tour==null?0:Cargo(tour).Count,
            receivingSlots=tour==null?0:ReceivingSlots(Account(tour.DestinationEpoch),tour.Id),batchTarget=tour?.BatchTarget??0,
            pickupFailures=tour?.PickupFailures??0,eligibleWaitMinutes=(float)(tour?.WaitMinutes??0),partialWaitMinutes=tour?.WaitThreshold??0,
            localityMetres=tour?.Locality??0,tripBudgetMetres=tour?.TripBudget??0,fallbackMetres=tour?.FallbackDistance??0,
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
        WriteDistributionJournal(row);
    }

    private bool WriteDistributionJournal(DistributionEvent row)
    {
        var path=Path.Combine(_journal.DirectoryPath,"distribution-events.jsonl");
        void Warn(string reason) => Mod.Log.Warn("City Bikes distribution evidence unavailable: " + reason);
        if (_distributionInterruptedSession != null)
        {
            var gap = new DistributionEvent { session = _distributionInterruptedSession, eventName = "journal_interrupted" };
            if (!BoundedJournal.TryAppend(path, JsonUtility.ToJson(gap), ref _distributionJournalRetryAt, Warn,
                startOnNewLine: true)) return false;
            _distributionInterruptedSession = null;
        }
        if (BoundedJournal.TryAppend(path, JsonUtility.ToJson(row), ref _distributionJournalRetryAt, Warn,
            startOnNewLine: _distributionRecordedSession != row.session))
        {
            _distributionRecordedSession = row.session;
            return true;
        }
        if (row.eventName != "capture_started")
            _distributionInterruptedSession = row.session;
        return false;
    }
}
