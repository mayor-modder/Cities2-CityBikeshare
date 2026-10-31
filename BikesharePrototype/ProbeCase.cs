using System;
using System.Collections.Generic;
using Game.Citizens;
using Unity.Entities;
using Unity.Mathematics;

namespace Bikeshareprototype;

internal sealed class TrainWitness
{
    public Entity Actor;
    public Entity Citizen;
    public Entity Train;
    public uint FirstFrame;
    public uint LastFrame;
    public Entity OriginalTarget;
    public Purpose OriginalPurpose;
    public bool TripCaptured;
    public bool ExitObserved;
    public readonly HashSet<string> Rejections = new HashSet<string>();
}

internal sealed class ProbeCase
{
    public readonly string Id = Guid.NewGuid().ToString("N");
    public Entity Citizen;
    public Entity Actor;
    public Entity Train;
    public Entity Bike;
    public Entity Pickup;
    public Entity PickupLane;
    public Entity Home;
    public Entity Stop;
    public Entity StopParkingLane;
    public Purpose StopPurpose;
    public float3 PickupPosition;
    public float3 FirstRidePosition;
    public float3 SecondRidePosition;
    public float3 StopParkedPosition;
    public uint StartFrame;
    public uint StopFrame;
    public uint BoardFrame;
    public int Stage;
    public Entity WitnessTarget;
    public Purpose WitnessPurpose;
    public bool WitnessTripCaptured;
    public string RoutingMode = "controlled";
    public bool ItineraryControlled;
    public int ExplicitPathRequests;
    public int NativeReplans;
    public uint LastRouteDiagnosticFrame;
    public bool RetrievalPathRequested;
}
