using Unity.Entities;
using Game.Vehicles;
using System.Collections.Generic;
namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    // Rebuilt alongside the returned-bike spatial grid, never a full fleet scan per UI frame.
    private readonly Dictionary<Entity,List<ProviderLease>> _stationReturns=new Dictionary<Entity,List<ProviderLease>>();
    private void IndexStationReturn(ProviderLease lease)
    {if(lease.ServiceState==1&&IntactReturned(lease))IndexStationReturn(lease,EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane);}
    private void IndexStationReturn(ProviderLease lease,Entity lane)
    {
        var station=BikeshareProvider(lane);
        if(station==Entity.Null)return;
        if(!_stationReturns.TryGetValue(station,out var list))_stationReturns[station]=list=new List<ProviderLease>();
        if(!list.Contains(lease))list.Add(lease);
    }
    private IEnumerable<StationReturnAvailability> ReturnsAt(Entity station)
    {
        if(!_stationReturns.TryGetValue(station,out var returns))yield break;
        foreach(var lease in returns)
        {
            var intact=lease.ServiceState==1&&IntactReturned(lease);
            var here=intact&&BikeshareProvider(EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane)==station;
            yield return new StationReturnAvailability(lease.AssetId,lease.ServiceState,intact,here);
        }
    }
    private int AvailableAt(ProviderStation station)=>StationAvailability.Count(station.Inventory.Stored,ReturnsAt(station.Building));
    // Read-only local supply; exclude reservations, active rentals, held cargo and inbound credits.
    internal bool TryGetBikeInventory(Entity selected,out string kind,out int amount,out int capacity)
    {
        kind="";amount=capacity=0;
        if(!Live(selected))return false;
        if(_stations.TryGetValue(selected,out var station))
        {
            kind="station";amount=AvailableAt(station);capacity=station.Inventory.Capacity;return true;
        }
        if(IsCityBikesStation(selected))
        {
            // UI is read-only: registration and fleet allocation remain service work.
            kind="stationPending";capacity=StationParking(selected).IndoorCapacity;return true;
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
    internal string StationVehicleStatesJson(Entity selected)
    {
        if(!Live(selected)||!IsCityBikesStation(selected))return "{}";
        var transport=World.GetExistingSystemManaged<DistributionVanSystem>();
        if(transport==null)return "{}";
        var states=new Dictionary<string,string>();
        foreach(var candidate in transport.Trips)
        {
            var van=candidate.Van;
            if(candidate.Source!=selected||!Live(van)||!EntityManager.HasComponent<Game.Common.Owner>(van)||
                EntityManager.GetComponentData<Game.Common.Owner>(van).m_Owner!=selected||
                !TrySelectedDistributionTour(van,out var tour,out var trip))continue;
            states[ProbeJournal.Key(van)]=CollectorPresentation.Key(tour.State,trip.State,LoadingPending(tour),tour.DeliveryPending);
        }
        return Newtonsoft.Json.JsonConvert.SerializeObject(states);
    }
    internal void DistributionInspector(Entity selected,out string status,out Entity destination,out string destinationLabel,out string destinationText)
    {
        status="";destinationLabel="";destinationText="";destination=Entity.Null;
        if(!TrySelectedDistributionTour(selected,out var tour,out var trip))return;
        status=CollectorPresentation.Labels[CollectorPresentation.Key(tour.State,trip.State,LoadingPending(tour),tour.DeliveryPending)];
        destinationLabel=tour.State==2?"Depot":tour.State==3?"Recovery location":"Delivery destination";
        if(tour.State==3)
        {
            destinationText=CollectorPresentation.RecoveryLocation(tour);
            return;
        }
        if(tour.State==2)
        {
            if(Live(trip.Target))destination=trip.Target;
            return;
        }
        var station=Account(tour.DestinationEpoch);
        if(station!=null&&Live(station.Building))destination=station.Building;
    }
}
