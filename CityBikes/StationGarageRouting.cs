using Game.Pathfind;

namespace Bikeshareprototype;

internal static class StationGarageRouting
{
    // Native loop garage: secondary bicycle start -> primary pedestrian end.
    // Forward parks; backward retrieves. Preserve every other native flag.
    internal static EdgeFlags PickupOnly(EdgeFlags nativeFlags) => nativeFlags & ~EdgeFlags.Forward;
    internal static bool IsParkingApproach(float start, float end) => start < end;
}
