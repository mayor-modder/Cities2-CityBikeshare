using System.Collections.Generic;
using System.Globalization;
namespace Bikeshareprototype;

internal static class CollectorPresentation
{
    public static string RecoveryLocation(DistributionTour tour)
    {
        if (!tour.RecoveryPositionKnown) return "";
        var position = tour.RecoveryPosition;
        return string.Format(CultureInfo.CurrentCulture, "Map position (X {0:F0}, Z {1:F0})", position.x, position.z);
    }
    public static IReadOnlyDictionary<string,string> Labels {get;}=new Dictionary<string,string>
    {
        {"CityBikesCollecting","Collecting bikes"},{"CityBikesLoading","Loading bikes"},
        {"CityBikesCollectionDelayed","Collection delayed"},{"CityBikesFindingDeliveryRoute","Finding delivery route"},
        {"CityBikesDeliveryDelayed","Delivery delayed"},{"CityBikesDelivering","Delivering bikes"},
        {"CityBikesReturning","Returning to depot"},{"CityBikesRecovering","Recovering cargo"},{"CityBikesWaiting","Waiting for service"}
    };
    public static string Key(int service,int trip,bool loading,bool deliveryPending)=>service switch
    {
        0=>loading?"CityBikesLoading":trip==3?"CityBikesCollectionDelayed":"CityBikesCollecting",
        1=>deliveryPending?"CityBikesFindingDeliveryRoute":trip==3?"CityBikesDeliveryDelayed":"CityBikesDelivering",
        2=>"CityBikesReturning",3=>"CityBikesRecovering",_=>"CityBikesWaiting"
    };
}
