using System;
using System.IO;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Vehicles;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Transform = Game.Objects.Transform;

namespace Bikeshareprototype;

public enum CollectionProbeLoadResult { Waiting, Loaded, Failed }

[Serializable]
internal sealed class CollectionProbeObservation
{
    public int schema = 1;
    public string session = "", transferId = "", eventName = "", state = "", note = "";
    public uint frame;
    public string bike = "0:0", van = "0:0", sourceStation = "0:0", destinationStation = "0:0";
    public bool bikeExists, ownerSweepProven, pathEndReached;
    public float arrivalDistance = -1;
    public int sourceFleet, sourceStored, sourceHeld, sourceCargo, destinationFleet, destinationStored;
}

// A single explicitly selected research transfer. Failed cargo is held for inspection, never refunded.
public partial class BikeshareProbeSystem
{
    private ProviderLease? _collectionLease;
    private ProviderStation? _collectionDestination;
    private Entity _collectionVan;
    private string _collectionId = "";
    private string _collectionState = "Idle";

    private void ResetCollectionProbe()
    {
        _collectionLease = null;
        _collectionDestination = null;
        _collectionVan = Entity.Null;
        _collectionId = "";
        _collectionState = "Idle";
    }

    internal bool CanStartCollectionProbe(Entity bike, Entity source, Entity destination, out string reason)
    {
        reason = "";
        var vanProbe = World.GetExistingSystemManaged<VanProbeSystem>();
        if (vanProbe == null || !vanProbe.EmptyDriveProven)
            reason = "An empty native van round trip must pass in this city session first.";
        else if (_collectionState != "Idle")
            reason = "This session already has a collection attempt; inspect its outcome before resetting the city.";
        else if (!CustodyOwnerSweepProven || !TryGetCustodyProbePickup(out var retained, out _) || retained != bike)
            reason = "Select the retained bike after its full native ownership sweep has been observed.";
        else if (!_stations.TryGetValue(source, out var sourceStation) || !sourceStation.Ready || !Live(source))
            reason = "Dispatch station is not ready.";
        else if (!_stations.TryGetValue(destination, out var target) || !DestinationAcceptsCollection(target))
            reason = "Destination is not ready or has no free storage/parking capacity.";
        else if (HeldCustodyProbeLease == null || HeldCustodyProbeLease.Provider == destination)
            reason = "This proof requires delivery to a station other than the bike's original source.";
        else
        {
            _collectionLease = HeldCustodyProbeLease;
            _collectionDestination = target;
            _collectionId = Guid.NewGuid().ToString("N");
            _collectionState = "Admitted";
            CollectionEvent("collection_admitted", _simulation.frameIndex,
                "Finished rental and native owner sweep verified; no stock or custody mutation at dispatch.");
            return true;
        }
        return false;
    }

    private bool DestinationAcceptsCollection(ProviderStation station)
    {
        if (!station.Ready || !Live(station.Building) || !station.Inventory.CanAcceptDelivery) return false;
        var parking=StationParking(station.Building);
        return parking.IndoorCapacity>0&&parking.IndoorParked<parking.IndoorCapacity;
    }

    private bool CollectionVanAt(Entity van, Entity target, float3 position, out float distance)
    {
        distance = -1;
        var controller = World.GetExistingSystemManaged<VanProbeSystem>();
        if (controller == null || controller.Van != van || controller.TargetBike != _collectionLease?.Bike ||
            !Live(van) || !EntityManager.HasComponent<VanProbeVehicle>(van) ||
            !EntityManager.HasComponent<CarCurrentLane>(van) || !EntityManager.HasComponent<PathOwner>(van) ||
            !EntityManager.HasComponent<Target>(van) || EntityManager.GetComponentData<Target>(van).m_Target != target ||
            !VehicleUtils.PathEndReached(EntityManager.GetComponentData<CarCurrentLane>(van))) return false;
        var path = EntityManager.GetComponentData<PathOwner>(van);
        if ((path.m_State & (PathFlags.Pending | PathFlags.Failed | PathFlags.Stuck | PathFlags.Obsolete)) != 0) return false;
        distance = math.distance(EntityManager.GetComponentData<Transform>(van).m_Position, position);
        return math.isfinite(distance) && distance <= 30;
    }

    internal CollectionProbeLoadResult LoadCollectionProbe(Entity bike, Entity van, Entity destination,
        uint frame, out string reason)
    {
        reason = "";
        if (_collectionLease == null || _collectionDestination == null || bike != _collectionLease.Bike ||
            destination != _collectionDestination.Building || (_collectionVan != Entity.Null && van != _collectionVan))
        { reason = "Collection identities do not match the admitted transfer."; return CollectionProbeLoadResult.Failed; }
        if (_collectionState == "Cargo") return CollectionProbeLoadResult.Loaded;
        if (_collectionState == "Deleting")
        {
            if (EntityManager.Exists(bike)) return CollectionProbeLoadResult.Waiting;
            if (!CompleteCustodyProbeLoading(bike, frame) || !_fleets.MarkCargo(_collectionLease.Station.Fleet, _collectionLease.Id))
            { reason = "Custody or held-credit transition could not be confirmed."; return CollectionProbeLoadResult.Failed; }
            _collectionState = "Cargo";
            WriteProviderLedger(_collectionLease.Station, frame, "provider_ledger_checkpoint");
            CollectionEvent("collection_loaded", frame, "Parked bicycle entity is gone after verified loading; its one credit is cargo, with no source refund.");
            return CollectionProbeLoadResult.Loaded;
        }
        if (_collectionState != "Admitted" || !TryGetCustodyProbePickup(out var retained, out _) || retained != bike ||
            !CustodyOwnerSweepProven || !DestinationAcceptsCollection(_collectionDestination))
        { reason = "Finished bike custody or destination capacity changed before pickup."; return CollectionProbeLoadResult.Failed; }
        var position = EntityManager.GetComponentData<Transform>(bike).m_Position;
        if (!CollectionVanAt(van, bike, position, out var distance))
        { reason = "Van has not reached a native road endpoint within 30 meters of this bike."; return CollectionProbeLoadResult.Failed; }
        _collectionVan = van;
        CollectionEvent("collection_loading_requested", frame, "Native arrival and empty parked-bike custody revalidated; loading this bike only.", distance);
        var lane = EntityManager.GetComponentData<ParkedCar>(bike).m_Lane;
        if (Live(lane) && !EntityManager.HasComponent<PathfindUpdated>(lane)) EntityManager.AddComponent<PathfindUpdated>(lane);
        // The cargo credit stays unavailable until native removal is actually observed on a later update.
        _collectionState = "Deleting";
        EntityManager.AddComponent<Deleted>(bike);
        return CollectionProbeLoadResult.Waiting;
    }

    internal bool DeliverCollectionProbe(Entity bike, Entity van, Entity destination, uint frame, out string reason)
    {
        reason = "";
        if (_collectionState != "Cargo" || _collectionLease == null || _collectionDestination == null ||
            bike != _collectionLease.Bike || van != _collectionVan || destination != _collectionDestination.Building ||
            EntityManager.Exists(bike) || !DestinationAcceptsCollection(_collectionDestination))
        { reason = "Matching cargo and an available destination are required."; return false; }
        var prefab = EntityManager.GetComponentData<PrefabRef>(destination).m_Prefab;
        var front = Game.Buildings.BuildingUtils.CalculateFrontPosition(EntityManager.GetComponentData<Transform>(destination),
            EntityManager.GetComponentData<BuildingData>(prefab).m_LotSize.y);
        if (!CollectionVanAt(van, destination, front, out var distance))
        { reason = "Van has not reached the destination's native road endpoint."; return false; }
        CollectionEvent("collection_delivery_ready", frame, "Native delivery arrival verified; stock has not yet changed.", distance);
        if (!_fleets.Deliver(_collectionLease.Station.Fleet, _collectionLease.Id, _collectionDestination.Fleet))
        { reason = "Atomic fleet transfer was rejected."; return false; }
        RemoveCustodian(_collectionLease);
        _providerLeases.Remove(_collectionLease.Id);
        WriteProviderReceipt(_collectionLease, "delivery", _collectionDestination);
        WriteProviderLedger(_collectionLease.Station, frame, "provider_ledger_checkpoint");
        if (_collectionDestination != _collectionLease.Station)
            WriteProviderLedger(_collectionDestination, frame, "provider_ledger_checkpoint");
        _collectionState = "Delivered";
        CollectionEvent("collection_delivered", frame, "Exactly one allocation moved from the original fleet into destination storage; next rental uses normal on-demand pickup.", distance);
        return true;
    }

    internal void FailCollectionProbe(Entity van, uint frame, string reason)
    {
        if (_collectionLease == null || (_collectionVan != Entity.Null && _collectionVan != van) || _collectionState == "Delivered") return;
        var previous = _collectionState;
        _collectionState = "Failed";
        CollectionEvent("collection_failed", frame, "Failed from " + previous + "; retained/cargo credit remains unavailable. " + reason);
    }

    private void CollectionEvent(string name, uint frame, string note, float distance = -1)
    {
        var source = _collectionLease?.Station.Inventory;
        var destination = _collectionDestination?.Inventory;
        var row = new CollectionProbeObservation
        {
            session = _custodyProbeJournal!.Session, transferId = _collectionId, eventName = name, state = _collectionState,
            frame = frame, bike = ProbeJournal.Key(_collectionLease?.Bike ?? Entity.Null),
            van = ProbeJournal.Key(_collectionVan), sourceStation = ProbeJournal.Key(_collectionLease?.Provider ?? Entity.Null),
            destinationStation = ProbeJournal.Key(_collectionDestination?.Building ?? Entity.Null),
            bikeExists = _collectionLease != null && EntityManager.Exists(_collectionLease.Bike),
            ownerSweepProven = CustodyOwnerSweepProven, arrivalDistance = distance,
            pathEndReached = Live(_collectionVan) && EntityManager.HasComponent<CarCurrentLane>(_collectionVan) &&
                VehicleUtils.PathEndReached(EntityManager.GetComponentData<CarCurrentLane>(_collectionVan)),
            sourceFleet = source?.FleetSize ?? 0, sourceStored = source?.Stored ?? 0,
            sourceHeld = source?.Held ?? 0, sourceCargo = source?.Cargo ?? 0,
            destinationFleet = destination?.FleetSize ?? 0, destinationStored = destination?.Stored ?? 0,
            note = note
        };
        File.AppendAllText(Path.Combine(_journal.DirectoryPath, "collection-probe-observations.jsonl"),
            JsonUtility.ToJson(row) + Environment.NewLine);
    }
}
