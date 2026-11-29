using System;
using System.Linq;
using Bikeshareprototype;

internal static class StationCatalogTests
{
    public static void Run(Action<bool,string> check)
    {
        check(CityBikesStationCatalog.Stations.Count==6,"Offer exactly the six enclosed storage and hub variants");
        foreach(var source in new[]{"BicycleStorage01","BicycleStorage02","BicycleStorage03","BicycleParkingHall01","BicycleParkingHall02","BicycleParkingHall03"})
        {
            check(CityBikesStationCatalog.TryGet(source,out var station),"Retain enclosed station "+source);
            var expected=source=="BicycleParkingHall03"?"BikesharePrototype_UndergroundStation":"BikesharePrototype_"+source;
            check(station.PrefabName==expected,"Preserve saved prefab identity for "+source);
            check(station.DisplayName.StartsWith("City Bikes - ")&&!station.DisplayName.Contains("Prototype"),"Every station has a player-facing City Bikes name");
            check(station.IconUri.StartsWith("coui://citybikes/")&&station.IconUri.EndsWith(".svg"),"Every station uses dedicated menu artwork");
        }
        foreach(var source in new[]{"BicycleParkingArea01","BicycleParkingArea02","BicycleParkingArea03","BicyclePark01","BicycleStorageFuture","CarParkingHall01","BikesharePrototype_BicycleStorage01"})
            check(!CityBikesStationCatalog.TryGet(source,out _),"Never register a retired, open, unknown or already cloned station: "+source);
        check(CityBikesStationCatalog.Stations.Select(s=>s.IconUri).Distinct().Count()==6,"Each enclosed station has its own artwork");
        check(CityBikesStationCatalog.Stations[0].DisplayName=="City Bikes - Small Bicycle Storage","Small Bicycle Storage is the first and smallest option");
    }
}
