using System;
using System.Collections.Generic;
namespace Bikeshareprototype;

internal sealed class CityBikesStationDefinition
{
    public readonly string SourceName,PrefabName,DisplayName,IconUri,Description;
    public readonly int MenuOrder;
    public CityBikesStationDefinition(string source,string label,string artwork,int order,string description)
    {
        SourceName=source;
        // Retained identities deliberately match the existing saved buildings.
        PrefabName=source=="BicycleParkingHall03"?"BikesharePrototype_UndergroundStation":"BikesharePrototype_"+source;
        DisplayName="City Bikes - "+label;IconUri="coui://citybikes/"+artwork+".svg";
        MenuOrder=4000+order;Description=description;
    }
}
internal static class CityBikesStationCatalog
{
    private const string StorageDescription="An enclosed City Bikes station with a finite shared fleet of bicycles and scooters. Bikes are stored inside the building. Provide walking and bicycle connections; connect a local road for collection and deliveries.";
    private const string HubDescription="A City Bikes hub for busy destinations, with a finite shared fleet stored inside. Travelers borrow bicycles and scooters for their journeys; service vehicles collect and redistribute completed rentals. Requires walking, bicycle and local-road access.";
    public static IReadOnlyList<CityBikesStationDefinition> Stations {get;}=Array.AsReadOnly(new[]
    {
        new CityBikesStationDefinition("BicycleStorage01","Small Bicycle Storage","small-bicycle-storage",0,StorageDescription),
        new CityBikesStationDefinition("BicycleStorage02","Medium Bicycle Storage","medium-bicycle-storage",1,StorageDescription),
        new CityBikesStationDefinition("BicycleStorage03","Large Bicycle Storage","large-bicycle-storage",2,StorageDescription),
        new CityBikesStationDefinition("BicycleParkingHall01","Bicycle Hub","bicycle-hub",3,HubDescription),
        new CityBikesStationDefinition("BicycleParkingHall02","Large Bicycle Hub","large-bicycle-hub",4,HubDescription),
        new CityBikesStationDefinition("BicycleParkingHall03","Underground Bicycle Hub","underground-bicycle-hub",5,HubDescription)
    });
    public static bool TryGet(string source,out CityBikesStationDefinition station)
    {
        foreach(var candidate in Stations)if(candidate.SourceName==source){station=candidate;return true;}
        station=null!;return false;
    }
}
