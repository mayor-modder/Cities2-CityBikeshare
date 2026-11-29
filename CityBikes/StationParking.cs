using System.Collections.Generic;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Vehicles;
using Unity.Entities;
using ConnectionLane=Game.Net.ConnectionLane;
using SubLane=Game.Net.SubLane;
using SubNet=Game.Net.SubNet;
namespace Bikeshareprototype;

internal struct StationParkingCounts
{
    public int IndoorCapacity,IndoorParked,PublicCapacity,PublicParked;
}
public partial class BikeshareProbeSystem
{
    internal bool IsCityBikesStation(Entity building)=>Live(building)&&EntityManager.HasComponent<Game.Buildings.Building>(building)&&
        TryResolveProviderPrefab(building,out var prefab)&&BikeshareStationPrefabSystem.IsBikeshare(prefab.name);
    internal bool IsCityBikesGarage(Entity lane)=>Live(lane)&&EntityManager.HasComponent<GarageLane>(lane)&&
        EntityManager.HasComponent<ConnectionLane>(lane)&&
        EntityManager.GetComponentData<ConnectionLane>(lane).m_RoadTypes==RoadTypes.Bicycle&&BikeshareProvider(lane)!=Entity.Null;
    // Follow the same owned buffers as native parking statistics, with cycle/work bounds.
    internal StationParkingCounts StationParking(Entity building)
    {
        var counts=new StationParkingCounts();var visited=new HashSet<Entity>();var pending=new Stack<(Entity Entity,int Depth)>();
        pending.Push((building,0));
        while(pending.Count>0&&visited.Count<4096)
        {
            var item=pending.Pop();var entity=item.Entity;
            if(item.Depth>16||!Live(entity)||!visited.Add(entity))continue;
            if(EntityManager.HasComponent<GarageLane>(entity)&&EntityManager.HasComponent<ConnectionLane>(entity))
            {
                var connection=EntityManager.GetComponentData<ConnectionLane>(entity);
                if(connection.m_RoadTypes==RoadTypes.Bicycle)
                {
                    var garage=EntityManager.GetComponentData<GarageLane>(entity);
                    counts.IndoorCapacity+=garage.m_VehicleCapacity;counts.IndoorParked+=SourceOccupancy(entity);
                }
            }
            else if(EntityManager.HasComponent<Game.Net.ParkingLane>(entity)&&EntityManager.HasComponent<PrefabRef>(entity)&&EntityManager.HasComponent<Curve>(entity))
            {
                var parking=EntityManager.GetComponentData<Game.Net.ParkingLane>(entity);
                var prefab=EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab;
                if(Live(prefab)&&EntityManager.HasComponent<ParkingLaneData>(prefab))
                {
                    var data=EntityManager.GetComponentData<ParkingLaneData>(prefab);
                    if((data.m_RoadTypes&RoadTypes.Bicycle)!=0&&data.m_SlotInterval>0&&
                        (parking.m_Flags&(ParkingLaneFlags.VirtualLane|ParkingLaneFlags.ParkingDisabled|ParkingLaneFlags.SpecialVehicles))==0)
                    {
                        counts.PublicCapacity+=NetUtils.GetParkingSlotCount(EntityManager.GetComponentData<Curve>(entity),parking,data);
                        if(EntityManager.HasBuffer<LaneObject>(entity))
                        {
                            var objects=EntityManager.GetBuffer<LaneObject>(entity,true);
                            foreach(var entry in objects)
                            {
                                var bike=entry.m_LaneObject;
                                if(Live(bike)&&!EntityManager.HasComponent<Game.Objects.Unspawned>(bike)&&EntityManager.HasComponent<ParkedCar>(bike)&&
                                    EntityManager.GetComponentData<ParkedCar>(bike).m_Lane==entity)counts.PublicParked++;
                            }
                        }
                    }
                }
            }
            if(EntityManager.HasBuffer<SubLane>(entity))foreach(var lane in EntityManager.GetBuffer<SubLane>(entity,true))pending.Push((lane.m_SubLane,item.Depth+1));
            if(EntityManager.HasBuffer<SubNet>(entity))foreach(var net in EntityManager.GetBuffer<SubNet>(entity,true))pending.Push((net.m_SubNet,item.Depth+1));
            if(EntityManager.HasBuffer<Game.Objects.SubObject>(entity))foreach(var obj in EntityManager.GetBuffer<Game.Objects.SubObject>(entity,true))pending.Push((obj.m_SubObject,item.Depth+1));
        }
        return counts;
    }
}
