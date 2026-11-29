using System.Collections.Generic;
namespace Bikeshareprototype;

internal readonly struct StationReturnAvailability
{
    public readonly string Asset;
    public readonly int State;
    public readonly bool Intact,Here;
    public StationReturnAvailability(string asset,int state,bool intact,bool here)
    {Asset=asset;State=state;Intact=intact;Here=here;}
}
internal static class StationAvailability
{
    public static int Count(int stored,IEnumerable<StationReturnAvailability> returns)
    {
        var counted=new HashSet<string>();
        foreach(var bike in returns)
            if(bike.State==1&&bike.Intact&&bike.Here&&counted.Add(bike.Asset))stored++;
        return stored;
    }
}
