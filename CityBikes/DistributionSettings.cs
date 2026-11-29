using System;
namespace Bikeshareprototype;
[Serializable]
public sealed class DistributionSettings
{
    public bool enabled = true;
    public int nightStart = 1, nightEnd = 5, shortagePercent = 20, dayTargetPercent = 60, nightTargetPercent = 80;
    public int vanCapacity = 8, maxStops = 8, maxVans = 8, vansPerStation = 1;
    public int partialWaitMinutes=5, localityMetres=750, tripBudgetMetres=2500, fallbackMetres=1500;
    public void SetLocalDefaults(){partialWaitMinutes=5;localityMetres=750;tripBudgetMetres=2500;fallbackMetres=1500;}
    public bool fundLegacyStations = false;
    public bool focusVan = false;
    public bool Valid() => nightStart >= 0 && nightStart <= 23 && nightEnd >= 0 && nightEnd <= 23 && nightStart != nightEnd &&
        shortagePercent >= 0 && shortagePercent < dayTargetPercent && dayTargetPercent <= 100 &&
        nightTargetPercent >= dayTargetPercent && nightTargetPercent <= 100 &&
        vanCapacity >= 1 && vanCapacity <= 50 && maxStops >= 1 && maxStops <= 32 && maxVans >= 1 && maxVans <= 64 &&
        vansPerStation >= 1 && vansPerStation <= 8 && partialWaitMinutes>=0 && partialWaitMinutes<=60 &&
        localityMetres>=100 && localityMetres<=5000 && tripBudgetMetres>=500 && tripBudgetMetres<=20000 && fallbackMetres>=100 && fallbackMetres<=5000;
}
