using System;
using Bikeshareprototype;
internal static class PaintBufferTests
{
    public static void Run(Action<bool,string> check)
    {
        var trailer=PaintBufferPolicy.RequiredSlots(1,3,2,0);
        check(trailer>2,"Both container parts and chassis have readable colors before hover");
        check(PaintBufferPolicy.RequiredSlots(1,3,5,0)>5,"Existing render batches never reference beyond repaired paint buffer");
        check(PaintBufferPolicy.RequiredSlots(1,3,2,11)>=11,"Grouped meshes retain color-offset capacity before new batches are built");
        check(PaintBufferPolicy.RequiredSlots(32,3,2,0)>=32,"Painting never truncates already initialized native color entries");
        check(PaintBufferPolicy.RequiredSlots(0,4,-1,0)>=4,"New vehicle has colors for every prefab mesh before its first render batch");
        check(PaintBufferPolicy.RequiredSlots(1,1,0,0)==1,"Single-mesh vehicles keep their ordinary one-entry layout");
    }
}
