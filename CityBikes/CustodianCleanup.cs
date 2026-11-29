using System;
using System.Collections.Generic;
using Game.Citizens;
using Game.Common;
using Game.Vehicles;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;

namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private const int CleanupBatch = 256;
    private EntityQuery _custodianMarkers, _keeperVehicles;
    private readonly Queue<Entity> _retiredKeepers = new Queue<Entity>();
    private readonly HashSet<Entity> _protectedKeepers = new HashSet<Entity>();
    private readonly HashSet<Entity> _cleanupBatch = new HashSet<Entity>();
    private CustodianSweepCursor _keeperCursor;
    private bool _loadedForCleanup, _cleanupFailed;
    private long _keepersExamined, _keepersReclaimed, _keepersDeferred;

    private void InitializeCustodianCleanup()
    {
        _custodianMarkers = GetEntityQuery(ComponentType.ReadOnly<CityBikesCustodian>(), ComponentType.Exclude<Deleted>());
        _keeperVehicles = GetEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadOnly<PersonalCar>() },
            Options = EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IncludePrefab |
                      EntityQueryOptions.IgnoreComponentEnabledState
        });
    }

    private void ResetCustodianCleanup()
    {
        _loadedForCleanup = _cleanupFailed = false;
        _keeperCursor = default;
        _keepersExamined = _keepersReclaimed = _keepersDeferred = 0;
        _retiredKeepers.Clear();
        _protectedKeepers.Clear();
        _cleanupBatch.Clear();
    }

    private void GatherCustodianBatch()
    {
        _cleanupBatch.Clear();
        // Leave room to visit older saves even when many rentals end at once.
        for (int i = 0; i < CleanupBatch / 2 && _retiredKeepers.Count > 0; i++)
            _cleanupBatch.Add(_retiredKeepers.Dequeue());

        using var chunks = _custodianMarkers.ToArchetypeChunkArray(Allocator.Temp);
        if (chunks.Length == 0) return;
        var handle = GetEntityTypeHandle();
        int examined = 0;
        while (examined < CleanupBatch && _cleanupBatch.Count < CleanupBatch)
        {
            if (!_keeperCursor.HasChunk(chunks.Length)) break;
            var entities = chunks[_keeperCursor.Chunk].GetNativeArray(handle);
            int budget = Math.Min(CleanupBatch - examined, CleanupBatch - _cleanupBatch.Count);
            int count = _keeperCursor.Take(entities.Length, budget, out int start);
            for (int i = start; i < start + count; i++) _cleanupBatch.Add(entities[i]);
            examined += count;
        }
    }

    private void ProtectServiceKeepers()
    {
        _protectedKeepers.Clear();
        foreach (var lease in _providerLeases.Values) _protectedKeepers.Add(lease.Custodian);
        _protectedKeepers.Add(_custodyCustodian);
        _protectedKeepers.Add(_custodyHeldLease?.Custodian ?? Entity.Null);
        _protectedKeepers.Add(_custodySelectedLease?.Custodian ?? Entity.Null);
        _protectedKeepers.Add(_collectionLease?.Custodian ?? Entity.Null);
        foreach (var tour in _tours.Values)
        {
            _protectedKeepers.Add(tour.Recovery);
            _protectedKeepers.Add(tour.CollectionArea);
        }
        foreach (var trip in World.GetOrCreateSystemManaged<DistributionVanSystem>().Trips)
        {
            _protectedKeepers.Add(trip.Target);
            _protectedKeepers.Add(trip.LoadingPoint);
            _protectedKeepers.Add(trip.Source);
        }
    }

    private bool DisposableCustodian(Entity keeper, bool vehicleReference = false)
    {
        if (!Live(keeper) || !EntityManager.HasComponent<CityBikesCustodian>(keeper) ||
            !EntityManager.HasComponent<BicycleOwner>(keeper)) return false;
        var exactMarker = EntityManager.GetComponentCount(keeper) == 2 &&
            !EntityManager.IsComponentEnabled<BicycleOwner>(keeper);
        var markedBike = EntityManager.GetComponentData<CityBikesCustodian>(keeper).Bike;
        var ownedBike = EntityManager.GetComponentData<BicycleOwner>(keeper).m_Bicycle;
        // BicycleOwner is empty-serialized. An empty link after loading is normal.
        bool consistent = ownedBike == Entity.Null || ownedBike == markedBike;
        bool exists = EntityManager.Exists(markedBike);
        bool hasCar = exists && EntityManager.HasComponent<PersonalCar>(markedBike);
        var nativeKeeper = hasCar ? EntityManager.GetComponentData<PersonalCar>(markedBike).m_Keeper : Entity.Null;
        bool detached = CustodianCleanupPolicy.Detached(exists, hasCar, Live(nativeKeeper), nativeKeeper == keeper);
        return CustodianCleanupPolicy.Unused(exactMarker, _protectedKeepers.Contains(keeper), consistent, detached, vehicleReference);
    }

    // A different surviving bike can still reference an otherwise unclaimed marker.
    // Scan just native keeper fields in parallel, once for the whole candidate batch.
    [BurstCompile]
    private struct FindKeeperReferences : IJobChunk
    {
        [ReadOnly] public ComponentTypeHandle<PersonalCar> Cars;
        [ReadOnly] public NativeParallelHashSet<Entity> Candidates;
        public NativeParallelHashSet<Entity>.ParallelWriter Found;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var cars = chunk.GetNativeArray(ref Cars);
            for (int i = 0; i < cars.Length; i++)
            {
                var keeper = cars[i].m_Keeper;
                if (Candidates.Contains(keeper)) Found.Add(keeper);
            }
        }
    }

    private void TickCustodianCleanup(uint frame)
    {
        if (!_loadedForCleanup || _restoreOwnership || _cleanupFailed || (frame & 63) != 0) return;
        try
        {
            GatherCustodianBatch();
            if (_cleanupBatch.Count == 0) return;
            ProtectServiceKeepers();
            using var candidates = new NativeParallelHashSet<Entity>(CleanupBatch, Allocator.TempJob);
            using var referenced = new NativeParallelHashSet<Entity>(CleanupBatch, Allocator.TempJob);
            foreach (var keeper in _cleanupBatch)
                if (DisposableCustodian(keeper)) candidates.Add(keeper);
            _keepersExamined += _cleanupBatch.Count;
            if (!candidates.IsEmpty)
            {
                var job = new FindKeeperReferences {
                    Cars = GetComponentTypeHandle<PersonalCar>(true),
                    Candidates = candidates, Found = referenced.AsParallelWriter()
                };
                job.ScheduleParallel(_keeperVehicles, Dependency).Complete();
            }
            int reclaimed = 0;
            foreach (var keeper in candidates)
            {
                if (!DisposableCustodian(keeper, referenced.Contains(keeper))) continue;
                EntityManager.DestroyEntity(keeper);
                reclaimed++;
            }
            _keepersReclaimed += reclaimed;
            _keepersDeferred += _cleanupBatch.Count - reclaimed;
        }
        catch (Exception error)
        {
            _cleanupFailed = true;
            Mod.Log.Warn($"Custodian cleanup paused for this city session: {error}");
        }
    }
}
