using System;
using System.Collections;
using System.Reflection;
using Game;
using Game.Citizens;
using Game.Pathfind;
using Game.Net;
using Game.SceneFlow;
using Game.Simulation;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
namespace Bikeshareprototype;

// Preserve native route choice/costs. Only remove the home-at-the-door bicycle endpoint.
public sealed partial class RackReturnPathSystem : GameSystemBase
{
    public override int GetUpdateInterval(SystemUpdatePhase phase)=>1;
    protected override void OnUpdate()
    {
        if(GameManager.instance.gameMode==GameMode.Game)
            World.GetOrCreateSystemManaged<BikeshareProbeSystem>().ConstrainRentalHomeQueries();
    }
}
public partial class BikeshareProbeSystem
{
    private static readonly FieldInfo? RentalQueues=typeof(PathfindSetupSystem).GetField("m_ActiveQueues",BindingFlags.Instance|BindingFlags.NonPublic);
    private static readonly FieldInfo? RentalWriters=typeof(PathfindSetupSystem).GetField("m_QueueDependencies",BindingFlags.Instance|BindingFlags.NonPublic);
    private readonly System.Collections.Generic.Dictionary<Entity,ProviderLease> _rentalPathOwners=new System.Collections.Generic.Dictionary<Entity,ProviderLease>();
    private bool _rackQueueFailure;
    private void PrepareRackHomeRoute(ProviderLease lease)
    {
        if(lease.RackHomePrepared||!lease.Rented||!Live(lease.Home)||!Live(lease.Bike)||!Live(lease.Citizen)||
            !EntityManager.HasComponent<PersonalCar>(lease.Bike)||!EntityManager.HasComponent<BicycleOwner>(lease.Citizen)||
            EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper!=lease.Citizen||
            EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle!=lease.Bike)return;
        var actor=LeaseActor(lease);
        if(!Live(actor)||!EntityManager.HasComponent<Game.Common.Target>(actor)||
            Property(EntityManager.GetComponentData<Game.Common.Target>(actor).m_Target)!=lease.Home||
            EntityManager.HasComponent<Game.Creatures.Divert>(actor)&&EntityManager.GetComponentData<Game.Creatures.Divert>(actor).m_Purpose!=Purpose.None)return;
        var parked=EntityManager.HasComponent<ParkedCar>(lease.Bike);
        var car=EntityManager.GetComponentData<PersonalCar>(lease.Bike);
        // Saved rentals have no session preparation flag. Let native boarding copy
        // the resident path and clear the garage/parking connection before replanning.
        if((car.m_State&(PersonalCarFlags.Boarding|PersonalCarFlags.Disembarking))!=0)return;
        if(!parked&&EntityManager.HasComponent<CarCurrentLane>(lease.Bike)&&
            (EntityManager.GetComponentData<CarCurrentLane>(lease.Bike).m_LaneFlags&
             (Game.Vehicles.CarLaneFlags.ParkingSpace|Game.Vehicles.CarLaneFlags.Connection))!=0)return;
        var owner=parked?actor:lease.Bike;
        if(!EntityManager.HasComponent<PathOwner>(owner))return;
        var path=EntityManager.GetComponentData<PathOwner>(owner);
        if((path.m_State&PathFlags.Pending)!=0)return;
        path.m_State|=PathFlags.Obsolete;EntityManager.SetComponentData(owner,path);
        lease.RackHomePrepared=true;
        ServiceEvent("rack_return_route_review",null,lease,"Existing homeward route invalidated once so native replanning observes the rack-return requirement.");
    }
    internal void ConstrainRentalHomeQueries()
    {
        if(_providerLeases.Count==0||_rackQueueFailure)return;
        if(RentalQueues==null||RentalWriters==null)
        {
            _rackQueueFailure=true;_journal.Configuration.providerEnabled=false;
            Mod.Log.Error("Rack-return path queue API unavailable; new lending disabled.");return;
        }
        var active=(IEnumerable)RentalQueues.GetValue(_pathfind);
        var relevant=false;
        foreach(var entry in active)
        {
            var producer=entry.GetType().GetField("m_System").GetValue(entry);
            if(producer is ResidentAISystem||producer is PersonalCarAISystem){relevant=true;break;}
        }
        if(!relevant)return;
        // These are the same producer jobs the native consumer completes before draining.
        ((JobHandle)RentalWriters.GetValue(_pathfind)).Complete();
        EntityManager.CompleteAllTrackedJobs();
        _rentalPathOwners.Clear();
        foreach(var lease in _providerLeases.Values)
        {
            if(lease.ServiceState!=0||lease.Returning||!Live(lease.Citizen)||!Live(lease.Bike)||
                !EntityManager.HasComponent<PersonalCar>(lease.Bike)||!EntityManager.HasComponent<BicycleOwner>(lease.Citizen)||
                EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper!=lease.Citizen||
                EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle!=lease.Bike)continue;
            var home=Home(lease.Citizen);if(Live(home))lease.Home=home;
            var actor=LeaseActor(lease);if(Live(actor))_rentalPathOwners[actor]=lease;
            _rentalPathOwners[lease.Bike]=lease;
        }
        if(_rentalPathOwners.Count==0)return;
        foreach(var entry in active)
        {
            var type=entry.GetType();var producer=type.GetField("m_System").GetValue(entry);
            if(producer is not ResidentAISystem&&producer is not PersonalCarAISystem)continue;
            var queue=(NativeQueue<SetupQueueItem>)type.GetField("m_Queue").GetValue(entry);
            if(queue.IsEmpty())continue;
            using var snapshot=queue.ToArray(Allocator.Temp);
            var requests=snapshot;
            var changed=false;
            for(var i=0;i<requests.Length;i++)
            {
                var request=requests[i];
                if(!_rentalPathOwners.TryGetValue(request.m_Owner,out var lease))continue;
                if(!Live(lease.Home)||
                    Property(request.m_Destination.m_Entity)!=lease.Home||
                    (request.m_Parameters.m_Methods&PathMethod.BicycleParking)==0||
                    (request.m_Destination.m_Methods&PathMethod.Bicycle)==0||
                    (request.m_Destination.m_Methods&PathMethod.Pedestrian)==0)continue;
                request.m_Destination.m_Methods&=~PathMethod.Bicycle;
                request.m_Destination.m_RoadTypes&=~RoadTypes.Bicycle;
                requests[i]=request;changed=true;
                // This homeward route already requires rack parking. Preserve its native
                // walking-to-bicycle handoff instead of invalidating it again at boarding.
                lease.RackHomePrepared=true;
                ServiceEvent("rack_return_path_required",null,lease,"Native home query retains original methods, costs and target; final arrival requires walking after bicycle parking.");
            }
            if(!changed)continue;
            // No producer can write now. Preserve request order and all other fields byte-for-byte.
            queue.Clear();foreach(var request in requests)queue.Enqueue(request);
        }
    }
}
