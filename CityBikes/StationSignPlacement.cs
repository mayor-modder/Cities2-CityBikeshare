using System;
using System.Collections.Generic;
namespace Bikeshareprototype;

internal readonly struct SignHedgeBounds
{
    public readonly float MinX,MinZ,MaxX,MaxZ;
    public SignHedgeBounds(float minX,float minZ,float maxX,float maxZ)
    {MinX=minX;MinZ=minZ;MaxX=maxX;MaxZ=maxZ;}
}
internal static class StationSignPlacement
{
    private static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
    public static bool TryPlace(float preferredX,float frontZ,float lotHalfWidth,float halfWidth,float halfDepth,
        IReadOnlyList<SignHedgeBounds> hedges,out float x)
    {
        x=preferredX;
        if(!Finite(preferredX)||!Finite(frontZ)||!Finite(lotHalfWidth)||!Finite(halfWidth)||!Finite(halfDepth)||
            halfWidth<=0||halfDepth<=0||lotHalfWidth<halfWidth)return false;
        var limit=lotHalfWidth-halfWidth;
        var candidates=new List<float>{Math.Max(-limit,Math.Min(limit,preferredX))};
        foreach(var hedge in hedges)
        {
            if(!Finite(hedge.MinX)||!Finite(hedge.MaxX)||!Finite(hedge.MinZ)||!Finite(hedge.MaxZ)||
                hedge.MinX>hedge.MaxX||hedge.MinZ>hedge.MaxZ)return false;
            if(frontZ+halfDepth<hedge.MinZ||frontZ-halfDepth>hedge.MaxZ)continue;
            candidates.Add(hedge.MinX-halfWidth-0.01f);
            candidates.Add(hedge.MaxX+halfWidth+0.01f);
        }
        candidates.Sort((a,b)=>Math.Abs(a-preferredX).CompareTo(Math.Abs(b-preferredX)));
        foreach(var candidate in candidates)
        {
            if(candidate < -limit||candidate>limit)continue;
            var clear=true;
            foreach(var hedge in hedges)
                if(candidate+halfWidth>=hedge.MinX&&candidate-halfWidth<=hedge.MaxX&&
                    frontZ+halfDepth>=hedge.MinZ&&frontZ-halfDepth<=hedge.MaxZ){clear=false;break;}
            if(clear){x=candidate;return true;}
        }
        return false;
    }
}
