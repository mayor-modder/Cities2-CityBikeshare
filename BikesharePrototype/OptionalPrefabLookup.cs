using System;
namespace Bikeshareprototype;
internal static class OptionalPrefabLookup
{
    public static T? Resolve<T>(Func<T?> read) where T:class
    {
        try{return read();}
        // Native TryGetPrefab checks negative indices but does not bound positive ones.
        catch(ArgumentOutOfRangeException){return null;}
    }
}
