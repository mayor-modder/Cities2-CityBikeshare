using System;

namespace Bikeshareprototype;

internal sealed class OvernightCollectionClock
{
    private DateTime _lastDate = DateTime.MinValue;
    public void Reset() => _lastDate = DateTime.MinValue;
    public bool ShouldCollect(DateTime now)
    {
        if (now.Hour < 3 || now.Hour >= 5 || now.Date == _lastDate) return false;
        _lastDate = now.Date;
        return true;
    }
}
