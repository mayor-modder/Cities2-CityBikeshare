using System;
using System.Collections.Generic;
using Game.Citizens;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Game.Vehicles;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Collections;
using PersonalCar = Game.Vehicles.PersonalCar;
using Transform = Game.Objects.Transform;
using ConnectionLane = Game.Net.ConnectionLane;
using Unspawned = Game.Objects.Unspawned;

namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private void RebuildIdleIndex()
    {
        _idleGrid.Clear();
        var ready = new List<ProviderLease>();
        var sourceGarageAvailable = false;
        foreach (var idle in _idleBikes.Values)
        {
            if (!CanBorrowIdle(idle)) continue;
            ready.Add(idle);
            var lane = EntityManager.GetComponentData<ParkedCar>(idle.Bike).m_Lane;
            sourceGarageAvailable |= _sourceSpaces.ContainsKey(lane) && EntityManager.HasComponent<GarageLane>(lane);
        }
        foreach (var idle in ready)
        {
            var lane = EntityManager.GetComponentData<ParkedCar>(idle.Bike).m_Lane;
            // Use the station's garage pickup before its surface overflow stock.
            // Returned bikes away from the source retain normal nearest-bike selection.
            if (sourceGarageAvailable && _sourceSpaces.ContainsKey(lane) && !EntityManager.HasComponent<GarageLane>(lane)) continue;
            idle.IdlePosition = EntityManager.GetComponentData<Transform>(idle.Bike).m_Position;
            var cell = (int2)math.floor(idle.IdlePosition.xz / _journal.Configuration.pickupRadius);
            if (!_idleGrid.TryGetValue(cell, out var list))
            { list = new List<ProviderLease>(); _idleGrid.Add(cell, list); }
            list.Add(idle);
        }
    }

    private int SourceOccupancy(Entity lane)
    {
        if (!Live(lane)) return int.MaxValue;
        var count = 0;
        using var parked = _allParkedVehicles.ToComponentDataArray<ParkedCar>(Allocator.Temp);
        foreach (var item in parked) if (item.m_Lane == lane) count++;
        return EntityManager.HasComponent<GarageLane>(lane) ?
            Math.Max(count, EntityManager.GetComponentData<GarageLane>(lane).m_VehicleCount) : count;
    }

    private bool FreeSourceLane(out Entity lane)
    {
        foreach (var space in _sourceSpaces)
            if (SourceOccupancy(space.Key) < space.Value) { lane = space.Key; return true; }
        lane = Entity.Null;
        return false;
    }

    private void ScheduleParkingCorrection(Entity bike, Entity oldLane, Entity lane)
    {
        if (EntityManager.HasComponent<GarageLane>(lane))
        { if (!EntityManager.HasComponent<Unspawned>(bike)) EntityManager.AddComponent<Unspawned>(bike); }
        else if (EntityManager.HasComponent<Unspawned>(bike)) EntityManager.RemoveComponent<Unspawned>(bike);
        if (EntityManager.HasComponent<FixParkingLocation>(bike)) EntityManager.SetComponentData(bike, new FixParkingLocation(oldLane, bike));
        else EntityManager.AddComponentData(bike, new FixParkingLocation(oldLane, bike));
        if (!EntityManager.HasComponent<Updated>(bike)) EntityManager.AddComponent<Updated>(bike);
        foreach (var changed in new[] { oldLane, lane })
            if (Live(changed) && !EntityManager.HasComponent<PathfindUpdated>(changed)) EntityManager.AddComponent<PathfindUpdated>(changed);
    }

    private void RefillPhysicalStock(uint frame)
    {
        if (_inventory == null || _inventory.Stored == 0 || !Live(_stockLane)) return;
        for (var i = 0; i < 32 && _inventory.Stored > 0 && FreeSourceLane(out var lane); i++)
        {
            var custodian = EntityManager.CreateEntity();
            EntityManager.AddComponent<BicycleOwner>(custodian);
            if (!_inventory.TryReserve("stored-" + ProbeJournal.Key(custodian), out var token))
            { EntityManager.DestroyEntity(custodian); break; }
            var stock = new ProviderLease { Id = token, Custodian = custodian, Provider = _stockProvider,
                PickupLane = lane, StartFrame = frame };
            try
            {
                stock.Bike = CreateBicycle(custodian, lane, frame, bike => stock.Bike = bike);
                stock.PickupPosition = EntityManager.GetComponentData<Transform>(stock.Bike).m_Position;
                EntityManager.SetComponentData(custodian, new BicycleOwner { m_Bicycle = stock.Bike });
                EntityManager.SetComponentEnabled<BicycleOwner>(custodian, true);
                if (!EntityManager.HasComponent<GarageLane>(lane)) ScheduleParkingCorrection(stock.Bike, Entity.Null, lane);
                _inventory.MarkIdle(token);
                _idleBikes.Add(token, stock);
                ProviderEvent("provider_stocked", stock, frame, "Physical shared bicycle stocked in a source parking space; no resident owns it.");
            }
            catch
            {
                if (stock.Bike == Entity.Null || !EntityManager.Exists(stock.Bike))
                { _inventory.Release(token); DestroyCustodian(stock); }
                else
                {
                    _inventory.MarkIdle(token);
                    _idleBikes[token] = stock;
                    if (!EntityManager.HasComponent<Deleted>(stock.Bike)) EntityManager.AddComponent<Deleted>(stock.Bike);
                }
                throw;
            }
        }
    }

    private void ProtectParkedProviderBikes()
    {
        foreach (var lease in _providerLeases.Values)
        {
            if (!lease.Rented || !Live(lease.Bike) || !EntityManager.HasComponent<ParkedCar>(lease.Bike) ||
                !Live(lease.Citizen) || !EntityManager.HasComponent<TravelPurpose>(lease.Citizen) ||
                EntityManager.GetComponentData<TravelPurpose>(lease.Citizen).m_Purpose != Purpose.GoingHome ||
                !EntityManager.HasComponent<PersonalCar>(lease.Bike)) continue;
            var car = EntityManager.GetComponentData<PersonalCar>(lease.Bike);
            if (car.m_Keeper != lease.Citizen) continue;
            // ResidentAISystem otherwise deletes a non-HomeTarget bicycle on home arrival.
            // Only parked prototype rentals are protected; no route/destination is changed.
            car.m_State |= PersonalCarFlags.HomeTarget;
            EntityManager.SetComponentData(lease.Bike, car);
        }
    }

    private bool IntactIdleBike(ProviderLease lease) => Live(lease.Bike) && Live(lease.Custodian) &&
        EntityManager.HasComponent<ParkedCar>(lease.Bike) && EntityManager.HasComponent<PersonalCar>(lease.Bike) &&
        EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper == lease.Custodian &&
        EntityManager.HasComponent<BicycleOwner>(lease.Custodian) &&
        EntityManager.GetComponentData<BicycleOwner>(lease.Custodian).m_Bicycle == lease.Bike;

    private bool CanBorrowIdle(ProviderLease lease)
    {
        if (!IntactIdleBike(lease) || EntityManager.HasComponent<FixParkingLocation>(lease.Bike)) return false;
        var lane = EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane;
        if (!Live(lane) || !EntityManager.HasComponent<Curve>(lane)) return false;
        if (EntityManager.HasComponent<GarageLane>(lane) && EntityManager.HasComponent<ConnectionLane>(lane))
        {
            var connection = EntityManager.GetComponentData<ConnectionLane>(lane);
            var access = ConnectionLaneFlags.AllowEnter | ConnectionLaneFlags.AllowExit;
            return (connection.m_RoadTypes & RoadTypes.Bicycle) != 0 &&
                (connection.m_Flags & ConnectionLaneFlags.Disabled) == 0 && (connection.m_Flags & access) == access;
        }
        if (!EntityManager.HasComponent<Game.Net.ParkingLane>(lane) || !EntityManager.HasComponent<PrefabRef>(lane)) return false;
        var data = EntityManager.GetComponentData<PrefabRef>(lane).m_Prefab;
        var parking = EntityManager.GetComponentData<Game.Net.ParkingLane>(lane);
        return EntityManager.HasComponent<ParkingLaneData>(data) &&
            (EntityManager.GetComponentData<ParkingLaneData>(data).m_RoadTypes & RoadTypes.Bicycle) != 0 &&
            (parking.m_Flags & (ParkingLaneFlags.VirtualLane | ParkingLaneFlags.ParkingDisabled)) == 0;
    }

    private void MakeBikeAvailable(ProviderLease lease, uint frame, string reason)
    {
        if (!Live(lease.Bike) || !EntityManager.HasComponent<ParkedCar>(lease.Bike) || Driving(LeaseActor(lease), lease.Bike)) return;
        var car = EntityManager.GetComponentData<PersonalCar>(lease.Bike);
        if (car.m_Keeper != lease.Citizen && car.m_Keeper != Entity.Null) return;
        RestoreProviderBorrower(lease);
        if (!Live(lease.Custodian))
        { lease.Custodian = EntityManager.CreateEntity(); EntityManager.AddComponent<BicycleOwner>(lease.Custodian); }
        // This account is not a Citizen or Household and never appears in population or trip queries.
        EntityManager.SetComponentData(lease.Custodian, new BicycleOwner { m_Bicycle = lease.Bike });
        EntityManager.SetComponentEnabled<BicycleOwner>(lease.Custodian, true);
        car.m_Keeper = lease.Custodian;
        car.m_State &= ~PersonalCarFlags.HomeTarget;
        EntityManager.SetComponentData(lease.Bike, car);
        if (!_inventory!.MarkIdle(lease.Id)) throw new InvalidOperationException("Invalid return-to-idle transition.");
        _providerLeases.Remove(lease.Id);
        _idleBikes.Add(lease.Id, lease);
        ProviderEvent("provider_available", lease, frame, reason);
    }

    private void DestroyCustodian(ProviderLease lease)
    {
        if (lease.Custodian != Entity.Null && EntityManager.Exists(lease.Custodian)) EntityManager.DestroyEntity(lease.Custodian);
        lease.Custodian = Entity.Null;
    }

    private void ObserveIdleBikes(uint frame)
    {
        foreach (var idle in new List<ProviderLease>(_idleBikes.Values))
        {
            if (EntityManager.Exists(idle.Bike))
            {
                if (Live(idle.Bike) && Live(idle.Custodian) && EntityManager.HasComponent<ParkedCar>(idle.Bike) &&
                    EntityManager.HasComponent<PersonalCar>(idle.Bike))
                {
                    var car = EntityManager.GetComponentData<PersonalCar>(idle.Bike);
                    if (car.m_Keeper == Entity.Null)
                    { car.m_Keeper = idle.Custodian; EntityManager.SetComponentData(idle.Bike, car); }
                }
                continue;
            }
            DestroyCustodian(idle);
            _inventory!.Release(idle.Id);
            _idleBikes.Remove(idle.Id);
            ProviderEvent("provider_idle_lost", idle, frame, "Native parked entity disappeared; its existing fleet credit is stored at the source again.");
        }
    }

    private void CollectOvernight(uint frame)
    {
        if (!Live(_stockLane) || !Live(_stockProvider)) return;
        var now = World.GetOrCreateSystemManaged<TimeSystem>().GetCurrentDateTime();
        if (!_collectionClock.ShouldCollect(now)) return;
        var moved = 0;
        foreach (var idle in _idleBikes.Values)
        {
            // Only unreserved, physically parked shared bikes. Active loans are in another dictionary.
            if (!IntactIdleBike(idle)) continue;
            var parked = EntityManager.GetComponentData<ParkedCar>(idle.Bike);
            if (_sourceSpaces.ContainsKey(parked.m_Lane) || !FreeSourceLane(out var destination)) continue;
            var oldLane = parked.m_Lane;
            EntityManager.SetComponentData(idle.Bike, new ParkedCar(destination, 0.5f));
            EntityManager.SetComponentData(idle.Bike, VehicleUtils.CalculateTransform(EntityManager.GetComponentData<Curve>(destination), 0.5f));
            ScheduleParkingCorrection(idle.Bike, oldLane, destination);
            moved++;
            ProviderEvent("provider_collected", idle, frame, "03:00-05:00 overnight reset moved this idle bicycle back to its source; same entity, no van yet.");
        }
        ProviderEvent("provider_collection_completed", null, frame, $"Overnight collection moved {moved} idle bicycles; all active offers and rentals excluded.");
    }
}
