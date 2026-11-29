using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Vehicles;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace Bikeshareprototype;

public partial class VanProbeSystem
{
    private string LaneOwners(Entity lane)
    {
        var result = VanProbeJournal.Key(lane);
        for (var depth = 0; depth < 6 && ProbeExists(lane) && EntityManager.HasComponent<Owner>(lane); depth++)
        {
            var next = EntityManager.GetComponentData<Owner>(lane).m_Owner;
            result += ">" + VanProbeJournal.Key(next);
            if (next == lane || next == Entity.Null) break;
            lane = next;
        }
        return result;
    }

    private void ReadStationRouteGeometry(Entity pathEntity, VanProbeObservation row)
    {
        if (!IsStation(_destination)) return;
        var transform = EntityManager.GetComponentData<Transform>(_destination);
        var prefab = EntityManager.GetComponentData<PrefabRef>(_destination).m_Prefab;
        if (!EntityManager.HasComponent<BuildingData>(prefab)) return;
        var data = EntityManager.GetComponentData<BuildingData>(prefab);
        var front = Game.Buildings.BuildingUtils.CalculateFrontPosition(transform, data.m_LotSize.y);
        var building = EntityManager.GetComponentData<Game.Buildings.Building>(_destination);
        row.stationValid = true;
        row.stationX = transform.m_Position.x; row.stationY = transform.m_Position.y; row.stationZ = transform.m_Position.z;
        row.rotationX = transform.m_Rotation.value.x; row.rotationY = transform.m_Rotation.value.y;
        row.rotationZ = transform.m_Rotation.value.z; row.rotationW = transform.m_Rotation.value.w;
        row.lotWidth = data.m_LotSize.x; row.lotDepth = data.m_LotSize.y;
        row.frontX = front.x; row.frontY = front.y; row.frontZ = front.z;
        row.roadEdge = VanProbeJournal.Key(building.m_RoadEdge);
        row.roadCurvePosition = building.m_CurvePosition;
        var access = default(float3);
        var accessValid = ProbeExists(building.m_RoadEdge) && EntityManager.HasComponent<Curve>(building.m_RoadEdge);
        if (accessValid)
        {
            access = MathUtils.Position(EntityManager.GetComponentData<Curve>(building.m_RoadEdge).m_Bezier, building.m_CurvePosition);
            row.roadAccessX = access.x; row.roadAccessY = access.y; row.roadAccessZ = access.z;
        }
        if (ProbeExists(pathEntity) && EntityManager.HasComponent<PathInformation>(pathEntity))
            row.pathDestination = VanProbeJournal.Key(EntityManager.GetComponentData<PathInformation>(pathEntity).m_Destination);
        if (ProbeExists(pathEntity) && EntityManager.HasBuffer<PathElement>(pathEntity))
        {
            var path = EntityManager.GetBuffer<PathElement>(pathEntity);
            if (path.Length > 0) row.lastPathTarget = VanProbeJournal.Key(path[path.Length - 1].m_Target);
            for (var i = path.Length - 1; i >= 0; i--)
            {
                var element = path[i];
                if (!ProbeExists(element.m_Target) || !EntityManager.HasComponent<Game.Net.CarLane>(element.m_Target) ||
                    !EntityManager.HasComponent<Curve>(element.m_Target)) continue;
                var position = MathUtils.Position(EntityManager.GetComponentData<Curve>(element.m_Target).m_Bezier, element.m_TargetDelta.y);
                row.pathEndpointValid = math.all(math.isfinite(position));
                row.endpointLane = VanProbeJournal.Key(element.m_Target);
                row.endpointOwners = LaneOwners(element.m_Target);
                row.endpointCurvePosition = element.m_TargetDelta.y;
                row.endpointX = position.x; row.endpointY = position.y; row.endpointZ = position.z;
                row.endpointToCenter = math.distance(position, transform.m_Position);
                row.endpointToFront = math.distance(position, front);
                if (accessValid) row.endpointToRoadAccess = math.distance(position, access);
                if (Live(_van)) row.actualToEndpoint = math.distance(EntityManager.GetComponentData<Transform>(_van).m_Position, position);
                break;
            }
        }
        if (Live(_van) && EntityManager.HasComponent<CarCurrentLane>(_van))
        {
            var lane = EntityManager.GetComponentData<CarCurrentLane>(_van);
            row.currentLane = VanProbeJournal.Key(lane.m_Lane);
            row.currentLaneOwners = LaneOwners(lane.m_Lane);
            row.currentCurvePosition = lane.m_CurvePosition.x;
            row.actualToFront = math.distance(EntityManager.GetComponentData<Transform>(_van).m_Position, front);
        }
    }
}
