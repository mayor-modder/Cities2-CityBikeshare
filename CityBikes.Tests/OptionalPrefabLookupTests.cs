using System;
using System.Collections.Generic;
using Bikeshareprototype;
internal static class OptionalPrefabLookupTests
{
    public static void Run(Action<bool,string> check)
    {
        var registry=new List<string>{"Ordinary building","BikesharePrototype_UndergroundStation"};
        check(OptionalPrefabLookup.Resolve(()=>registry[1])=="BikesharePrototype_UndergroundStation","Valid prefab lookup preserves the station identity");
        check(OptionalPrefabLookup.Resolve(()=>registry[-1])==null,"Unavailable negative prefab index is skipped");
        check(OptionalPrefabLookup.Resolve(()=>registry[registry.Count])==null,"Positive index beyond the current prefab registry is skipped");
        check(OptionalPrefabLookup.Resolve<string>(()=>null)==null,"Missing prefab result is skipped");
        var found=new List<string>();
        foreach(var index in new[]{-1,0,5,1}){var name=OptionalPrefabLookup.Resolve(()=>registry[index]);if(name!=null&&name.StartsWith("BikesharePrototype_"))found.Add(name);}
        check(found.Count==1&&found[0]==registry[1],"Invalid unrelated prefabs do not prevent discovery of the next valid station");
        var unexpected=false;
        try{OptionalPrefabLookup.Resolve<string>(()=>throw new InvalidOperationException("unrelated failure"));}catch(InvalidOperationException){unexpected=true;}
        check(unexpected,"Unexpected failures are not silently swallowed");
    }
}
