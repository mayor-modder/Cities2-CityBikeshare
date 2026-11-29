using System;
using Bikeshareprototype;
internal static class LoadingAccessTests
{
    internal static void Run(Action<bool,string> check)
    {
        check(RecoveryLanePolicy.CanPin(true,0),"Exact observed roadside cargo position can bind its lane");
        check(RecoveryLanePolicy.CanPin(true,9),"Lane within 3m observation tolerance can be pinned");
        check(!RecoveryLanePolicy.CanPin(true,9.01f),"Cargo must not move to a more distant road");
        check(!RecoveryLanePolicy.CanPin(true,32.1f*32.1f),"Historical source endpoint32m away is not cargo access");
        check(!RecoveryLanePolicy.CanPin(false,0),"Highway/restricted or unknown lane is not cargo access");
        check(!RecoveryLanePolicy.CanPin(true,float.NaN)&&!RecoveryLanePolicy.CanPin(true,float.PositiveInfinity)&&!RecoveryLanePolicy.CanPin(true,-1),"Unknown or invalid recovery geometry is rejected");
        check(!DistributionPolicy.ValidLoadingAccess(false,false,12),"Nearby but disconnected stacked road is not loading access");
        check(!DistributionPolicy.ValidLoadingAccess(true,true,12),"A highway cannot be used as a loading point");
        check(DistributionPolicy.ValidLoadingAccess(false,true,200),"Connected local access at walking limit is allowed");
        check(!DistributionPolicy.ValidLoadingAccess(false,true,200.1f),"Long pedestrian detour is rejected");
        check(!DistributionPolicy.ValidLoadingAccess(false,true,float.NaN),"Unknown walk geometry fails closed");
        check(!DistributionPolicy.ValidLoadingAccess(false,true,float.PositiveInfinity),"Infinite walking geometry fails closed");
        check(!DistributionPolicy.ValidLoadingAccess(false,true,-1),"Negative walk length fails closed");
        check(DistributionPolicy.VehicleTitle(false)=="City Bikes Distribution Van","Van uses approved name without cargo suffix");
        check(DistributionPolicy.VehicleTitle(true)=="City Bikes Distribution Truck","Truck uses approved name without cargo suffix");
    }
}
