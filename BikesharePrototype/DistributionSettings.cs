using System;
namespace Bikeshareprototype;
[Serializable]
public sealed class DistributionSettings
{
    public bool enabled = true;
    public int nightStart = 1, nightEnd = 5, shortagePercent = 20, dayTargetPercent = 60, nightTargetPercent = 80;
    public int vanCapacity = 8, maxStops = 8, maxVans = 8, vansPerStation = 1;
    public bool fundLegacyStations = false;
    public bool focusVan = false;
    public bool Valid() => nightStart >= 0 && nightStart <= 23 && nightEnd >= 0 && nightEnd <= 23 && nightStart != nightEnd &&
        shortagePercent >= 0 && shortagePercent < dayTargetPercent && dayTargetPercent <= 100 &&
        nightTargetPercent >= dayTargetPercent && nightTargetPercent <= 100 &&
        vanCapacity >= 1 && vanCapacity <= 50 && maxStops >= 1 && maxStops <= 32 && maxVans >= 1 && maxVans <= 64 &&
        vansPerStation >= 1 && vansPerStation <= 8;
}
