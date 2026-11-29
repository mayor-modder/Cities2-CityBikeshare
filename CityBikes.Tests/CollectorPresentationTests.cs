using System;
using Bikeshareprototype;
internal static class CollectorPresentationTests
{
    public static void Run(Action<bool,string> check)
    {
        check(CollectorPresentation.Key(0,1,false,false)=="CityBikesCollecting","Travelling pickup tour reports collection");
        check(CollectorPresentation.Key(0,2,true,false)=="CityBikesLoading","Actual loading outranks the ordinary collecting label");
        check(CollectorPresentation.Key(0,3,false,false)=="CityBikesCollectionDelayed","Failed pickup movement is shown as delayed");
        check(CollectorPresentation.Key(1,1,false,true)=="CityBikesFindingDeliveryRoute","Pending path is not falsely called physical delivery");
        check(CollectorPresentation.Key(1,3,false,false)=="CityBikesDeliveryDelayed","Failed delivery movement is shown as delayed");
        check(CollectorPresentation.Key(1,1,false,false)=="CityBikesDelivering","Confirmed delivery phase has a real service label");
        check(CollectorPresentation.Key(2,1,false,false)=="CityBikesReturning","Depot return retains its distinct label");
        check(CollectorPresentation.Key(3,3,false,false)=="CityBikesRecovering","Cargo recovery remains distinct from delivery");
        var tour=new DistributionTour{RecoveryPosition=new Unity.Mathematics.float3{x=124,y=52,z=987}};
        check(CollectorPresentation.RecoveryLocation(tour)=="","An unknown rendezvous does not display stale coordinates");
        tour.RecoveryPositionKnown=true;
        check(CollectorPresentation.RecoveryLocation(tour)=="Map position (X 124, Z 987)","Show both map coordinates of the verified cargo position");
        check(CollectorPresentation.Key(99,1,false,false)=="CityBikesWaiting","Unrecognized service state does not invent delivery");
        foreach(var key in new[]{"CityBikesCollecting","CityBikesLoading","CityBikesCollectionDelayed","CityBikesFindingDeliveryRoute","CityBikesDeliveryDelayed","CityBikesDelivering","CityBikesReturning","CityBikesRecovering","CityBikesWaiting"})
            check(CollectorPresentation.Labels.ContainsKey(key)&&CollectorPresentation.Labels[key].Length>0,"Every emitted key has a native vehicle-row translation");
    }
}
