using System;
using Bikeshareprototype;
internal static class StationSignPlacementTests
{
    public static void Run(Action<bool,string> check)
    {
        check(StationSignPlacement.TryPlace(15,-0.35f,16,0.6f,0.3f,Array.Empty<SignHedgeBounds>(),out var x)&&x==15,"Clear preferred corner retains its approved position");
        var hedge=new[]{new SignHedgeBounds(14,-1,16,1)};
        check(StationSignPlacement.TryPlace(15,-0.35f,16,0.6f,0.3f,hedge,out x)&&x<13.4f,"Sign moves away from a hedge at the original front-right anchor");
        check(StationSignPlacement.TryPlace(0,-0.35f,16,0.6f,0.3f,hedge,out x)&&x==0,"An existing clear entrance-side placement stays put");
        check(StationSignPlacement.TryPlace(15,-3,16,0.6f,0.3f,hedge,out x)&&x==15,"Hedges behind the frontage do not move a clear sign");
        var gap=new[]{new SignHedgeBounds(-16,-1,-2,1),new SignHedgeBounds(2,-1,16,1)};
        check(StationSignPlacement.TryPlace(15,-0.35f,16,0.6f,0.3f,gap,out x)&&x>-1.4f&&x<1.4f,"A central gap is used instead of either hedge row");
        check(!StationSignPlacement.TryPlace(15,-0.35f,16,0.6f,0.3f,new[]{new SignHedgeBounds(-17,-1,17,1)},out x),"A fully blocked frontage never receives a sign on the hedge");
        check(!StationSignPlacement.TryPlace(float.NaN,0,16,0.6f,0.3f,hedge,out x),"Unknown coordinates do not manufacture a placement");
        check(!StationSignPlacement.TryPlace(0,0,0.4f,0.6f,0.3f,hedge,out x),"The whole sign footprint must fit inside the frontage");
    }
}
