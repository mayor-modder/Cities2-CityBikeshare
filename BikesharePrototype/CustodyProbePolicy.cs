namespace Bikeshareprototype;

// Fail closed: this first probe retains only a native, fully parked home completion.
// Earlier dismount/doorstep races remain observation-only until runtime timing is proven.
internal sealed class CustodyProbeEvidence
{
    public bool Enabled;
    public bool Retain;
    public bool Selected;
    public bool Rented;
    public bool Returning;
    public bool BikeLive;
    public bool Parked;
    public bool ParkingLaneLive;
    public bool RackParking;
    public bool ParkingCorrection;
    public bool PlacementPending;
    public bool OwnerPaired;
    public bool AtHome;
    public bool HomewardObserved;
    public bool NativeHomeTarget;
    public bool ActorInVehicle;
    public bool PassengerCountKnown;
    public int PassengerCount;
}

internal static class CustodyProbePolicy
{
    public static bool CanProtectRack(CustodyProbeEvidence e)=>
        e.Enabled&&e.Retain&&e.Selected&&e.Rented&&!e.Returning&&e.BikeLive&&
        e.Parked&&e.ParkingLaneLive&&e.RackParking&&!e.ParkingCorrection&&!e.PlacementPending&&
        e.OwnerPaired&&e.PassengerCountKnown&&e.PassengerCount==0;
    public static bool NeedsFullHomeCheck(bool homewardObserved,bool goingHome,bool parked) => parked&&(homewardObserved||goingHome);
    public static bool CanProtectHomebound(CustodyProbeEvidence e, bool goingHome, bool targetHome, bool diverted) =>
        e.Enabled && e.Retain && e.Selected && e.Rented && !e.Returning && e.BikeLive &&
        e.Parked && e.ParkingLaneLive && e.RackParking && !e.ParkingCorrection && !e.PlacementPending && e.OwnerPaired &&
        !e.ActorInVehicle && e.PassengerCountKnown && e.PassengerCount == 0 && goingHome && targetHome && !diverted;
    public static bool CanReconcileMissingBorrower(bool borrowerLive, bool parked, bool laneLive,
        bool parkingCorrection, bool empty, bool foreignKeeper) =>
        !borrowerLive && parked && laneLive && !parkingCorrection && empty && !foreignKeeper;
    public static string BlockReason(CustodyProbeEvidence evidence)
    {
        if (!evidence.Enabled || !evidence.Retain) return "observation_only";
        if (!evidence.Selected) return "not_selected";
        if (!evidence.Rented) return "not_rented";
        if (evidence.Returning || !evidence.BikeLive) return "cleanup_or_deletion";
        if (evidence.PlacementPending || evidence.ParkingCorrection) return "parking_not_stable";
        if (!evidence.Parked || !evidence.ParkingLaneLive) return "not_legally_parked";
        if (!evidence.RackParking) return "not_bicycle_rack_or_station";
        if (!evidence.OwnerPaired) return "owner_pair_mismatch";
        if (!evidence.AtHome || !evidence.HomewardObserved) return "final_home_completion_not_observed";
        if (!evidence.NativeHomeTarget) return "native_home_deletion_risk";
        if (evidence.ActorInVehicle || !evidence.PassengerCountKnown || evidence.PassengerCount != 0) return "dismount_not_proven";
        return "";
    }
}