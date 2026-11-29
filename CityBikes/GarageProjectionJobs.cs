using Game.Common;
using Game.Net;
using Game.Pathfind;
using PrefabRef = Game.Prefabs.PrefabRef;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace Bikeshareprototype;

internal struct GarageProjectionResult
{
    public Entity Lane;
    public bool Supported;
}

internal struct GarageProjection
{
    public FixedList128Bytes<Entity> StationPrefabs;
    [ReadOnly] public ComponentLookup<GarageLane> Garages;
    [ReadOnly] public ComponentLookup<ConnectionLane> Connections;
    [ReadOnly] public ComponentLookup<Owner> Owners;
    [ReadOnly] public ComponentLookup<PrefabRef> Prefabs;
    [ReadOnly] public ComponentLookup<Deleted> Deleted;
    public NativeList<GarageProjectionResult> Results;

    public bool Apply(Entity lane, PathNode start, PathNode end, PathSpecification primary, ref PathSpecification secondary)
    {
        if (!Garages.HasComponent(lane) || !Connections.TryGetComponent(lane,out var connection) ||
            connection.m_RoadTypes != RoadTypes.Bicycle) return false;
        var owner = lane;
        for (int depth = 0; depth < 12 && !Deleted.HasComponent(owner); depth++)
        {
            if (Prefabs.TryGetComponent(owner,out var prefab) && StationPrefabs.Contains(prefab.m_Prefab))
            {
                var supported = primary.m_Methods == 0 && secondary.m_Methods == PathMethod.BicycleParking &&
                    (secondary.m_Flags & (EdgeFlags.SecondaryStart | EdgeFlags.SecondaryEnd)) == EdgeFlags.SecondaryStart &&
                    start.Equals(end);
                Results.Add(new GarageProjectionResult { Lane = lane, Supported = supported });
                if (supported) secondary.m_Flags = StationGarageRouting.PickupOnly(secondary.m_Flags);
                return supported;
            }
            if (!Owners.TryGetComponent(owner,out var parent)) break;
            owner = parent.m_Owner;
        }
        return false;
    }
}

[BurstCompile]
internal struct ProjectGarageCreates : IJob
{
    public NativeArray<CreateActionData> Rows;
    public GarageProjection Projection;
    public void Execute()
    {
        for (int i=0; i<Rows.Length; i++)
        {
            var row = Rows[i];
            if (Projection.Apply(row.m_Owner,row.m_SecondaryStartNode,row.m_SecondaryEndNode,row.m_Specification,ref row.m_SecondarySpecification))
                Rows[i] = row;
        }
    }
}

[BurstCompile]
internal struct ProjectGarageUpdates : IJob
{
    public NativeArray<UpdateActionData> Rows;
    public GarageProjection Projection;
    public void Execute()
    {
        for (int i=0; i<Rows.Length; i++)
        {
            var row = Rows[i];
            if (Projection.Apply(row.m_Owner,row.m_SecondaryStartNode,row.m_SecondaryEndNode,row.m_Specification,ref row.m_SecondarySpecification))
                Rows[i] = row;
        }
    }
}
