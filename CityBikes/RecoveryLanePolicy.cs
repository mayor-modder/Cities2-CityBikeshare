namespace Bikeshareprototype;
internal static class RecoveryLanePolicy
{
    // Bind access to an observed position, never relocate stranded cargo to a nearby road.
    public static bool CanPin(bool localLane,float squaredDistance)=>
        localLane&&!float.IsNaN(squaredDistance)&&!float.IsInfinity(squaredDistance)&&squaredDistance>=0&&squaredDistance<=9;
}
