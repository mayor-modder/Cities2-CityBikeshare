using System;
using Bikeshareprototype;
internal static class LoadingAccessTests
{
    internal static void Run(Action<bool,string> check)
    {
        check(!DistributionPolicy.ValidLoadingAccess(false,false,12),"Nearby but disconnected stacked road is not loading access");
        check(!DistributionPolicy.ValidLoadingAccess(true,true,12),"A highway cannot be used as a loading point");
        check(DistributionPolicy.ValidLoadingAccess(false,true,200),"Connected local access at walking limit is allowed");
        check(!DistributionPolicy.ValidLoadingAccess(false,true,200.1f),"Long pedestrian detour is rejected");
        check(!DistributionPolicy.ValidLoadingAccess(false,true,float.NaN),"Unknown walk geometry fails closed");
        check(!DistributionPolicy.ValidLoadingAccess(false,true,float.PositiveInfinity),"Infinite walking geometry fails closed");
        check(!DistributionPolicy.ValidLoadingAccess(false,true,-1),"Negative walk length fails closed");
        check(DistributionPolicy.VehicleTitle(false)=="Bikeshare Distribution Van","Van uses approved name without cargo suffix");
        check(DistributionPolicy.VehicleTitle(true)=="Bikeshare Distribution Truck","Truck uses approved name without cargo suffix");
    }
}
