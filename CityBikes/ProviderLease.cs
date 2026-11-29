using System;
using Game.Citizens;
using Unity.Entities;
using Unity.Mathematics;

namespace Bikeshareprototype;

internal sealed class ProviderLease
{
    public string Id = "";
    public string AssetId = Guid.NewGuid().ToString("N");
    public Entity Custodian;
    public bool HomewardObserved;
    public bool RackHomePrepared; // Session-only: saved routes are rechecked after load.
    public float3 LastBikePosition;
    public bool LastBikePositionKnown;
    public bool NativeRecoveryPickup;
    public int ServiceState; // 0 rental, 1 returned, 2 collection reserved, 3 loading, 4 cargo, 5 recovery, 6 stranded native asset
    public string Operation = "";
    public uint ReturnFrame;
    public uint PathReturnCheckAt; // Transient scan cooldown, rechecked after load.
    public bool StationStock;
    public ProviderStation Station = null!;
    public Entity Citizen;
    public Entity Actor;
    public Entity Bike;
    public string ReusedFrom = "";
    public string PreviousCitizen = "";
    public Entity PreviousRider;
    public Entity Provider;
    public Entity PickupLane;
    public Entity Home;
    public Entity Destination;
    public Purpose Purpose;
    public BicycleOwner PreviousOwner;
    public bool PreviousOwnerEnabled;
    public float3 PickupPosition;
    public float3 RideStart;
    public uint StartFrame;
    public uint BoardFrame;
    public int NativeReplans = 1;
    public bool PlacementPending;
    public bool Rented;
    public bool Returning;
    public bool RouteAccepted;
    public bool MovementObserved;
    public bool StopObserved;
    public bool WasDriving;
}
