using System;
using System.Collections.Generic;
using Colossal.Serialization.Entities;
using Game.Common;
using Game.Serialization;
using Game.Citizens;
using Game.Prefabs;
using Game.Vehicles;
using PersonalCar = Game.Vehicles.PersonalCar;
using Unity.Collections;
using Unity.Entities;

namespace Bikeshareprototype;

// Native save serialization remaps all references. Raw index strings never cross a save boundary.
public partial class BikeshareProbeSystem : IDefaultSerializable, ISerializable, IPostDeserialize
{
    private bool _restoreOwnership;
    private bool _savedLending;
    private bool _saveMetadataRead;
    private bool _legacyScanPending = true;
    private readonly HashSet<Entity> _legacyStations = new HashSet<Entity>();
    private readonly HashSet<Entity> _unresolvedLegacyBuildings = new HashSet<Entity>();
    public void SetDefaults(Context context)
    {
        _saveMetadataRead = false; _legacyScanPending = true;
        _loadedForCleanup = true;
        _distribution = new DistributionSettings(); _distributionRestored = true;
        _journal.Configuration.armed = false; _journal.Configuration.providerEnabled = true;
        _journal.Configuration.routingMode = "offerOnly"; _journal.Configuration.controlledShopVisit = false;
        _savedLending = true;
    }
    public void PostDeserialize(Context context) { _restoreOwnership = _saveMetadataRead; _legacyScanPending = true; }

    private void DiscoverLegacyStations()
    {
        if (!_legacyScanPending) return;
        using var query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Game.Buildings.Building>(), ComponentType.ReadOnly<PrefabRef>(),
            ComponentType.Exclude<Deleted>(),ComponentType.Exclude<Game.Tools.Temp>());
        using var buildings = query.ToEntityArray(Allocator.Temp);
        var skipped=0;
        foreach (var building in buildings)
        {
            if(_stations.ContainsKey(building))continue;
            if(!TryResolveProviderPrefab(building,out var prefab))
            {
                // If this later resolves to an old station, it must not mint a new fleet.
                _unresolvedLegacyBuildings.Add(building);skipped++;continue;
            }
            if(BikeshareStationPrefabSystem.IsBikeshare(prefab.name))_legacyStations.Add(building);
        }
        _legacyScanPending=false;
        if(skipped>0)Mod.Log.Warn($"City Bikes: skipped {skipped} buildings with unavailable prefab data during station discovery; service continues.");
        if (_legacyStations.Count > 0)
            Mod.Log.Warn($"City Bikes: {_legacyStations.Count} legacy stations start with zero new allocation. Existing unmarked legacy bikes are not identifiable after reload; use explicit fleet funding or place new stations.");
    }
    private ProviderFleetBook.Fleet OpenStationFleet(Entity building, int capacity) =>
        (_legacyStations.Contains(building)||_unresolvedLegacyBuildings.Contains(building))
            ? _fleets.Restore(ProbeJournal.Key(building), Guid.NewGuid().ToString("N"),
                new ProviderInventorySnapshot { Capacity = capacity, Balance = -capacity })
            : _fleets.Open(ProbeJournal.Key(building), capacity);

    private void RestoreSavedOwnership()
    {
        if (!_restoreOwnership) return;
        Dependency.Complete(); EntityManager.CompleteAllTrackedJobs();
        foreach (var lease in _providerLeases.Values)
        {
            if (lease.NativeRecoveryPickup || !Live(lease.Bike) || !EntityManager.HasComponent<PersonalCar>(lease.Bike)) continue;
            var keeper = lease.ServiceState > 0 ? lease.Custodian : lease.Citizen;
            if (!Live(keeper)) continue;
            var car = EntityManager.GetComponentData<PersonalCar>(lease.Bike);
            // Never overwrite a different surviving keeper.
            if (car.m_Keeper != keeper && car.m_Keeper != Entity.Null) { lease.ServiceState = 5; continue; }
            if (!EntityManager.HasComponent<BicycleOwner>(keeper)) EntityManager.AddComponent<BicycleOwner>(keeper);
            var owner = EntityManager.GetComponentData<BicycleOwner>(keeper);
            if (owner.m_Bicycle != Entity.Null && owner.m_Bicycle != lease.Bike && Live(owner.m_Bicycle))
            { lease.ServiceState = 5; continue; }
            EntityManager.SetComponentData(keeper, new BicycleOwner { m_Bicycle = lease.Bike });
            EntityManager.SetComponentEnabled<BicycleOwner>(keeper, lease.ServiceState == 0 && !lease.PlacementPending);
            car.m_Keeper = keeper; EntityManager.SetComponentData(lease.Bike, car);
            NameSharedRental(lease.Bike);
        }
        _journal.Configuration.providerEnabled = _savedLending; _journal.PersistConfiguration();
        _restoreOwnership = false;
        _loadedForCleanup = true;
        WriteServiceState("service-restored-snapshot.json");
        ServiceEvent("service_restored", null, null, "Native per-save fleet and ownership restoration completed");
        Mod.Log.Info($"City Bikes restored {_stations.Count} fleet accounts and {_providerLeases.Count} assets from the native save.");
    }
    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        Dependency.Complete(); EntityManager.CompleteAllTrackedJobs();
        WriteServiceState("service-save-snapshot.json");
        writer.Write(7);
        writer.Write(_journal.Configuration.providerEnabled);
        writer.Write(_stations.Count);
        foreach (var station in _stations.Values)
        {
            writer.Write(station.Building); writer.Write(station.Prefab); writer.Write(station.Fleet.Epoch); writer.Write(station.LegacyQuarantined);
            var inventory = station.Inventory.Snapshot();
            writer.Write(inventory.Capacity); writer.Write(inventory.Balance); writer.Write(inventory.Entries.Count);
            foreach (var entry in inventory.Entries)
            {
                writer.Write(entry.Token); writer.Write(entry.State);
                VanProbeConfiguration.TryEntity(entry.Customer, out var customer); writer.Write(customer);
            }
            writer.Write(inventory.Inbound.Count);
            foreach (var entry in inventory.Inbound) { writer.Write(entry.Operation); writer.Write(entry.Count); }
        }
        writer.Write(_providerLeases.Count);
        foreach (var lease in _providerLeases.Values)
        {
            writer.Write(lease.Id); writer.Write(lease.AssetId); writer.Write(lease.Station.Fleet.Epoch);
            writer.Write(lease.Citizen); writer.Write(lease.Actor); writer.Write(lease.Bike); writer.Write(lease.Provider);
            writer.Write(lease.PickupLane); writer.Write(lease.Home); writer.Write(lease.Destination); writer.Write(lease.Custodian);
            writer.Write((int)lease.Purpose); writer.Write(lease.PreviousOwner.m_Bicycle); writer.Write(lease.PreviousOwnerEnabled);
            writer.Write(lease.PickupPosition); writer.Write(lease.RideStart); writer.Write(lease.StartFrame); writer.Write(lease.BoardFrame);
            writer.Write(lease.NativeReplans); writer.Write(lease.PlacementPending); writer.Write(lease.Rented); writer.Write(lease.Returning);
            writer.Write(lease.RouteAccepted); writer.Write(lease.MovementObserved); writer.Write(lease.StopObserved); writer.Write(lease.WasDriving);
            writer.Write(lease.HomewardObserved); writer.Write(lease.ServiceState); writer.Write(lease.Operation); writer.Write(lease.ReturnFrame); writer.Write(lease.StationStock); writer.Write(lease.ReusedFrom); writer.Write(lease.PreviousRider);
            writer.Write(lease.LastBikePosition); writer.Write(lease.LastBikePositionKnown); writer.Write(lease.NativeRecoveryPickup);
        }
        SerializeDistribution(writer);
    }
    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        _loadedForCleanup = false;
        _saveMetadataRead = true;
        reader.Read(out int schema); if (schema < 1 || schema > 7) throw new InvalidOperationException("Unsupported City Bikes save schema.");
        _stations.Clear(); _fleets.Clear(); _providerLeases.Clear(); _legacyStations.Clear(); _unresolvedLegacyBuildings.Clear(); _offerHistory.Clear();_stationReturns.Clear();
        reader.Read(out bool enabled); _savedLending = enabled; _journal.Configuration.providerEnabled = enabled;
        reader.Read(out int count); CheckCount(count);
        var accounts = new Dictionary<string, ProviderStation>();
        for (var n = 0; n < count; n++)
        {
            reader.Read(out Entity building); reader.Read(out string prefab); reader.Read(out string epoch); reader.Read(out bool legacy);
            var state = new ProviderInventorySnapshot();
            reader.Read(out state.Capacity); reader.Read(out state.Balance); reader.Read(out int entries); CheckCount(entries);
            for (var i = 0; i < entries; i++)
            {
                reader.Read(out string token); reader.Read(out int status); reader.Read(out Entity customer);
                state.Entries.Add(new ProviderInventoryEntry { Token = token, State = status, Customer = customer == Entity.Null ? (status <= 2 ? "missing:" + token : "") : ProbeJournal.Key(customer) });
            }
            reader.Read(out int inbound); CheckCount(inbound);
            for (var i = 0; i < inbound; i++)
            { reader.Read(out string operation); reader.Read(out int amount); state.Inbound.Add(new ProviderInboundEntry { Operation = operation, Count = amount }); }
            var station = new ProviderStation { Building = building, Prefab = prefab, LegacyQuarantined = legacy,
                Fleet = _fleets.Restore(building == Entity.Null ? "retired:" + epoch : ProbeJournal.Key(building), epoch, state) };
            // Removed accounts need a dictionary identity even if their serialized building maps to null.
            var key = building == Entity.Null ? new Entity { Index = -1 - n, Version = 1 } : building;
            _stations.Add(key, station); accounts.Add(epoch, station);
        }
        reader.Read(out count); CheckCount(count);
        for (var n = 0; n < count; n++)
        {
            var lease = new ProviderLease();
            reader.Read(out lease.Id); reader.Read(out lease.AssetId); reader.Read(out string epoch); lease.Station = accounts[epoch];
            reader.Read(out lease.Citizen); reader.Read(out lease.Actor); reader.Read(out lease.Bike); reader.Read(out lease.Provider);
            reader.Read(out lease.PickupLane); reader.Read(out lease.Home); reader.Read(out lease.Destination); reader.Read(out lease.Custodian);
            reader.Read(out int purpose); lease.Purpose = (Game.Citizens.Purpose)purpose;
            reader.Read(out Entity previous); lease.PreviousOwner = new BicycleOwner { m_Bicycle = previous }; reader.Read(out lease.PreviousOwnerEnabled);
            reader.Read(out lease.PickupPosition); reader.Read(out lease.RideStart); reader.Read(out lease.StartFrame); reader.Read(out lease.BoardFrame);
            reader.Read(out lease.NativeReplans); reader.Read(out lease.PlacementPending); reader.Read(out lease.Rented); reader.Read(out lease.Returning);
            reader.Read(out lease.RouteAccepted); reader.Read(out lease.MovementObserved); reader.Read(out lease.StopObserved); reader.Read(out lease.WasDriving);
            reader.Read(out lease.HomewardObserved); reader.Read(out lease.ServiceState); reader.Read(out lease.Operation); reader.Read(out lease.ReturnFrame); if (schema >= 2) reader.Read(out lease.StationStock);
            if (schema >= 3) { reader.Read(out lease.ReusedFrom); reader.Read(out lease.PreviousRider); lease.PreviousCitizen = ProbeJournal.Key(lease.PreviousRider); }
            if (schema >= 5) { reader.Read(out lease.LastBikePosition); reader.Read(out lease.LastBikePositionKnown); reader.Read(out lease.NativeRecoveryPickup); }
            _providerLeases.Add(lease.Id, lease);
        }
        DeserializeDistribution(reader, schema);
        _restoreOwnership = true; _legacyScanPending = true;
    }
    private static void CheckCount(int count)
    { if (count < 0 || count > 1000000) throw new InvalidOperationException("Invalid City Bikes save count."); }
}

// A saved native entity anchor for the non-citizen keeper pair.
public struct CityBikesCustodian : IComponentData, ISerializable
{
    public Entity Bike;
    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(Bike);
    public void Deserialize<TReader>(TReader reader) where TReader : IReader => reader.Read(out Bike);
}
