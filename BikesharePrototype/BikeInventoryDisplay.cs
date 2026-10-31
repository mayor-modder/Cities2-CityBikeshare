using Unity.Entities;
using Game.Vehicles;
namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    // A read-only projection: station stock excludes offered/rented/held/inbound bikes.
    internal bool TryGetBikeInventory(Entity selected,out string kind,out int amount,out int capacity)
    {
        kind="";amount=capacity=0;
        if(!Live(selected))return false;
        if(_stations.TryGetValue(selected,out var station))
        {
            kind="station";amount=station.Inventory.Stored;capacity=station.Inventory.Capacity;return true;
        }
        if(!TrySelectedDistributionTour(selected,out var tour,out _))return false;
        kind="vehicle";amount=Cargo(tour).Count;capacity=tour.Capacity>0?tour.Capacity:_distribution.vanCapacity;
        return true;
    }
    private bool TrySelectedDistributionTour(Entity selected,out DistributionTour tour,out DistributionTrip trip)
    {
        tour=null!;trip=null!;
        var transport=World.GetExistingSystemManaged<DistributionVanSystem>();
        if(transport==null||!Live(selected))return false;
        foreach(var candidate in transport.Trips)
        {
            if(candidate.Van!=selected&&candidate.Trailer!=selected)continue;
            if(!Live(candidate.Van)||!EntityManager.HasComponent<CityBikesVan>(candidate.Van)||EntityManager.GetComponentData<CityBikesVan>(candidate.Van).Token!=candidate.Token)continue;
            if(selected==candidate.Trailer&&(!EntityManager.HasComponent<CityBikesTrailer>(selected)||EntityManager.GetComponentData<CityBikesTrailer>(selected).Token!=candidate.Token||!EntityManager.HasComponent<Controller>(selected)||EntityManager.GetComponentData<Controller>(selected).m_Controller!=candidate.Van))continue;
            if(!_tours.TryGetValue(candidate.Id,out tour))continue;
            trip=candidate;return true;
        }
        return false;
    }
    internal void DistributionInspector(Entity selected,out string status,out Entity destination,out string destinationLabel)
    {
        status="";destinationLabel="";destination=Entity.Null;
        if(!TrySelectedDistributionTour(selected,out var tour,out var trip))return;
        switch(tour.State)
        {
            case 0:status=LoadingPending(tour)?"Loading bikes":trip.State==3?"Collection delayed":"Collecting bikes";break;
            case 1:status=trip.State==3?"Delivery delayed":"Delivering bikes";break;
            case 2:status="Returning to depot";break;
            case 3:status="Recovering cargo";break;
        }
        destinationLabel=tour.State==2?"Depot":tour.State==3?"Recovery location":"Delivery destination";
        var station=Account(tour.State==2?tour.SourceEpoch:tour.DestinationEpoch);
        if(tour.State!=3&&station!=null&&Live(station.Building))destination=station.Building;
    }
}
