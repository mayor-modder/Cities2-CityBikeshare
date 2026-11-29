using System;

namespace Bikeshareprototype;

// Chunk membership may change between batches. Retain offsets only, never native chunk handles.
internal struct CustodianSweepCursor
{
    public int Chunk { get; private set; }
    private int _offset;

    public bool HasChunk(int count)
    {
        if (Chunk < count) return true;
        this = default;
        return false;
    }

    public int Take(int length, int budget, out int start)
    {
        start = Math.Min(_offset, length);
        int count = Math.Min(length - start, budget);
        _offset = start + count;
        if (_offset == length) { Chunk++; _offset = 0; }
        return count;
    }
}

internal static class CustodianCleanupPolicy
{
    // A surviving bike with a missing or stale keeper has ambiguous ownership.
    internal static bool Detached(bool bikeExists, bool hasVehicleData, bool keeperIsLive, bool sameKeeper)
        => !bikeExists || (hasVehicleData && keeperIsLive && !sameKeeper);

    internal static bool Unused(bool exactMarker, bool serviceReference, bool ownerLinkConsistent,
        bool detached, bool anyVehicleReference)
        => exactMarker && !serviceReference && ownerLinkConsistent && detached && !anyVehicleReference;
}
