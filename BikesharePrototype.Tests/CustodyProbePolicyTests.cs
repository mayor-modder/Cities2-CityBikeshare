using System;
using Bikeshareprototype;

internal static class CustodyProbePolicyTests
{
    private static CustodyProbeEvidence Completed() => new CustodyProbeEvidence
    {
        Enabled = true, Retain = true, Selected = true, Rented = true,
        BikeLive = true, Parked = true, ParkingLaneLive = true, RackParking = true, OwnerPaired = true,
        AtHome = true, HomewardObserved = true, NativeHomeTarget = true,
        PassengerCountKnown = true
    };

    public static void Run(Action<bool, string> check)
    {
        for(var mask=0;mask<8;mask++)
        {
            var e=Completed();e.HomewardObserved=(mask&1)!=0;e.Parked=(mask&4)!=0;var goingHome=(mask&2)!=0;
            var canMutate=CustodyProbePolicy.BlockReason(e).Length==0||CustodyProbePolicy.CanProtectHomebound(e,goingHome,true,false);
            check(!canMutate||CustodyProbePolicy.NeedsFullHomeCheck(e.HomewardObserved,goingHome,e.Parked),"fast home filter cannot omit any valid custody or protection transition");
        }
        check(!CustodyProbePolicy.NeedsFullHomeCheck(false,false,true),"parked intermediate stop avoids full home snapshot");
        check(!CustodyProbePolicy.NeedsFullHomeCheck(true,true,false),"moving bike avoids full home snapshot");
        check(CustodyProbePolicy.NeedsFullHomeCheck(false,true,true),"newly homebound parked bike still gets immediate protection");
        var transitRenter=Completed();transitRenter.AtHome=false;transitRenter.HomewardObserved=false;transitRenter.ActorInVehicle=true;
        check(CustodyProbePolicy.CanProtectRack(transitRenter),"Empty rack-parked rental stays protected while its renter takes transit");
        check(CustodyProbePolicy.BlockReason(transitRenter)!="","Protecting a parked rental never releases it during a temporary stop");
        transitRenter.RackParking=false;check(!CustodyProbePolicy.CanProtectRack(transitRenter),"Protection never certifies off-rack parking");
        transitRenter.RackParking=true;transitRenter.OwnerPaired=false;check(!CustodyProbePolicy.CanProtectRack(transitRenter),"Foreign keeper is never changed by rack protection");
        var offRack=Completed();offRack.RackParking=false;
        check(CustodyProbePolicy.BlockReason(offRack)!="","Parking on a live non-rack lane cannot finish a rental");
        check(!CustodyProbePolicy.CanProtectHomebound(offRack,true,true,false),"Off-rack parking cannot qualify as a completed rack return");
        var walkingHome = Completed(); walkingHome.AtHome = false; walkingHome.NativeHomeTarget = false;
        check(CustodyProbePolicy.CanProtectHomebound(walkingHome, true, true, false), "Own empty legally parked homebound bike can survive doorstep walk");
        check(!CustodyProbePolicy.CanProtectHomebound(walkingHome, false, true, false), "Shopping stop is not homebound");
        check(!CustodyProbePolicy.CanProtectHomebound(walkingHome, true, false, false), "Homeward history cannot override current target");
        check(!CustodyProbePolicy.CanProtectHomebound(walkingHome, true, true, true), "Active native diversion remains authoritative");
        walkingHome.OwnerPaired = false;
        check(!CustodyProbePolicy.CanProtectHomebound(walkingHome, true, true, false), "Foreign keeper never guarded");
        walkingHome.OwnerPaired = true; walkingHome.PassengerCount = 1;
        check(!CustodyProbePolicy.CanProtectHomebound(walkingHome, true, true, false), "Occupied bike never guarded");
        walkingHome.PassengerCount = 0; walkingHome.ParkingCorrection = true;
        check(!CustodyProbePolicy.CanProtectHomebound(walkingHome, true, true, false), "Unstable parking never guarded");
        check(CustodyProbePolicy.BlockReason(Completed()) == "", "A selected, fully parked native home completion may transfer custody");
        Block(check, e => e.Enabled = false, "Disabled control cannot transfer custody");
        Block(check, e => e.Retain = false, "Observation-only mode cannot transfer custody");
        Block(check, e => e.Selected = false, "Another rental cannot be retained");
        Block(check, e => e.Rented = false, "An unused offer is not a completed rental");
        Block(check, e => e.Returning = true, "Cleanup already scheduled cannot be rescued");
        Block(check, e => e.BikeLive = false, "Deleted or missing bikes cannot be retained");
        Block(check, e => e.Parked = false, "Deferred parking conversion is not parked evidence");
        Block(check, e => e.ParkingLaneLive = false, "An invalid parking lane cannot prove collectible parking");
        Block(check, e => e.ParkingCorrection = true, "Pending correction can change keeper and parking");
        Block(check, e => e.PlacementPending = true, "Unfinished offer placement cannot transfer custody");
        Block(check, e => e.OwnerPaired = false, "A mismatched keeper pair cannot be claimed");
        Block(check, e => e.AtHome = false, "A school or shop stop stays reserved");
        Block(check, e => e.HomewardObserved = false, "A stale home location is not a homeward completion");
        Block(check, e => e.NativeHomeTarget = false, "Native home deletion risk must fail closed");
        Block(check, e => e.ActorInVehicle = true, "A rider still in a vehicle cannot be detached");
        Block(check, e => e.PassengerCountKnown = false, "Unknown passenger state cannot prove dismount");
        Block(check, e => e.PassengerCount = 1, "A bicycle carrying any passenger cannot be detached");
    }

    private static void Block(Action<bool, string> check, Action<CustodyProbeEvidence> change, string name)
    {
        var evidence = Completed();
        change(evidence);
        check(CustodyProbePolicy.BlockReason(evidence) != "", name);
    }
}