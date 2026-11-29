using System;
namespace Bikeshareprototype;

internal static class PaintBufferPolicy
{
    // Native batches address colors by mesh index plus an optional group offset.
    public static int RequiredSlots(int current,int prefabMeshes,int lastBatchIndex,int groupEnd)=>
        Math.Max(1,Math.Max(Math.Max(current,prefabMeshes),Math.Max(lastBatchIndex+1,groupEnd)));
}
