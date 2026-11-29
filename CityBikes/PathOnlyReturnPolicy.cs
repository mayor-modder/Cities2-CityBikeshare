namespace Bikeshareprototype;

internal enum LoadingAccess { Unknown, Reachable, Unreachable }

internal static class PathOnlyReturnPolicy
{
    public const string Operation = "path-only-return";
    public static string Reservation(string token)=>Operation+":"+token;
    public static bool CanCheck(uint frame,uint nextCheck,int checks,bool justFinished)=>(justFinished||frame>=nextCheck)&&checks<16;
    public static LoadingAccess Classify(bool found, bool complete)
    {
        if (found) return LoadingAccess.Reachable;
        return complete ? LoadingAccess.Unreachable : LoadingAccess.Unknown;
    }

    public static bool CanBegin(int service,bool stationStock,bool intact,LoadingAccess access,bool homeReady,int sharedSlots,int nativeSlots)=>
        service==1&&!stationStock&&intact&&access==LoadingAccess.Unreachable&&homeReady&&sharedSlots>0&&nativeSlots>0;
}
