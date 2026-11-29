using System;
namespace Bikeshareprototype;

internal static class IndoorReturnPolicy
{
    private const string Prefix="indoor-return:";
    public static string Operation(string epoch)=>Prefix+epoch;
    public static string Reservation(string token)=>Prefix+token;
    public static bool TryDestination(string operation,out string epoch)
    {
        epoch="";
        if(!operation.StartsWith(Prefix,StringComparison.Ordinal))return false;
        var value=operation.Substring(Prefix.Length);
        if(!Guid.TryParseExact(value,"N",out _))return false;
        epoch=value;return true;
    }
}
