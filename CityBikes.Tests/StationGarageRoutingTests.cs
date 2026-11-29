using System;
using Bikeshareprototype;
using Game.Pathfind;

// Only the enum is stubbed. Values match the installed Game.dll; production
// StationGarageRouting is compiled into this harness unchanged.
namespace Game.Pathfind
{
    [Flags]
    internal enum EdgeFlags : ushort
    {
        Forward=1, Backward=2, AllowMiddle=4, SecondaryStart=0x10,
        SecondaryEnd=0x20, FreeBackward=0x80, RequireAuthorization=0x4000
    }
}

internal static class StationGarageRoutingTests
{
    public static void Run(Action<bool,string> check)
    {
        // Native loop garage: same raw PathNode, distinct graph namespaces.
        // Pedestrian lanes use primary nodes; bicycle walking uses secondary.
        // SecondaryStart alone makes start=bicycle, end=pedestrian.
        const EdgeFlags native=EdgeFlags.Forward|EdgeFlags.Backward|
            EdgeFlags.SecondaryStart|EdgeFlags.FreeBackward|EdgeFlags.RequireAuthorization;
        var projected=StationGarageRouting.PickupOnly(native);
        check(CanTravel(projected,false,true),"A pedestrian can retrieve an indoor bike through the native garage edge");
        check(!CanTravel(projected,true,false),"A riding bike cannot park in shared stock storage");
        check((projected&~(EdgeFlags.Forward|EdgeFlags.Backward))==(native&~(EdgeFlags.Forward|EdgeFlags.Backward)),"Keep native topology, free retrieval and access restrictions");
        check(StationGarageRouting.PickupOnly(projected)==projected,"Repeated native graph projection remains pickup-only");
        check((StationGarageRouting.PickupOnly(native&~EdgeFlags.Backward)&EdgeFlags.Backward)==0,"Do not enable a direction disabled by the native graph");
        check(StationGarageRouting.IsParkingApproach(0,1),"A saved bicycle-to-pedestrian parking route must be replanned");
        check(StationGarageRouting.IsParkingApproach(0.25f,0.75f),"Partial incoming garage traversal must be replanned");
        check(!StationGarageRouting.IsParkingApproach(1,0),"A saved pedestrian-to-bicycle pickup route remains valid");
        check(!StationGarageRouting.IsParkingApproach(0.75f,0.25f),"Partial pickup traversal remains valid");
        check(!StationGarageRouting.IsParkingApproach(0.5f,0.5f),"A stationary target is not an incoming traversal");
    }

    private static bool CanTravel(EdgeFlags flags,bool fromSecondary,bool toSecondary)
    {
        var startSecondary=(flags&EdgeFlags.SecondaryStart)!=0;
        var endSecondary=(flags&EdgeFlags.SecondaryEnd)!=0;
        return ((flags&EdgeFlags.Forward)!=0 && fromSecondary==startSecondary && toSecondary==endSecondary)
            || ((flags&EdgeFlags.Backward)!=0 && fromSecondary==endSecondary && toSecondary==startSecondary);
    }
}
