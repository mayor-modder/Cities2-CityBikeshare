using System;
using System.Collections.Generic;
using Bikeshareprototype;
internal static class SpatialCandidateIndexTests
{
    public static void Run(Action<bool,string> check)
    {
        var budget=new ProviderSearchBudget();
        for(var i=0;i<2048;i++)check(budget.TryActor(),"candidate work is admitted within budget");
        check(!budget.TryActor()&&budget.Actors==2048,"examined candidates stay bounded even with zero successful offers");
        for(var i=0;i<8192;i++)check(budget.TryReturned(),"returned-candidate work admitted within budget");
        check(!budget.TryReturned()&&budget.Returned==8192&&!budget.CanContinue,"crowded returned-bike cells cannot create unlimited work");
        budget.Reset();
        for(var i=0;i<8192;i++)check(budget.TryPickup(),"station candidate work admitted within budget");
        check(!budget.TryPickup()&&budget.Pickups==8192&&!budget.CanContinue,"dense station cells cannot bypass provider work bound");
        budget.Reset();check(budget.TryActor()&&budget.TryReturned()&&budget.Actors==1&&budget.Returned==1,"next provider tick gets a fresh work budget");
        var index=new SpatialCandidateIndex<int>(25);
        var points=new List<(float x,float z)>();var random=new Random(42);
        for(var i=0;i<10000;i++)
        {var x=(float)(random.NextDouble()*2000-1000);var z=(float)(random.NextDouble()*2000-1000);points.Add((x,z));index.Add(i,x,z);}
        var examined=0;
        for(var q=0;q<100;q++)
        {
            var x=(float)(random.NextDouble()*2000-1000);var z=(float)(random.NextDouble()*2000-1000);
            var candidates=new HashSet<int>();foreach(var candidate in index.Nearby(x,z)){check(candidates.Add(candidate),"nearby candidates contain no duplicate");examined++;}
            for(var i=0;i<points.Count;i++)
            {var dx=x-points[i].x;var dz=z-points[i].z;if(dx*dx+dz*dz<=625)check(candidates.Contains(i),"spatial candidates never omit an in-radius point across negative cells and boundaries");}
        }
        Console.WriteLine($"INDEX_WORKLOAD: indexed=10000 queries=100 broadPhaseCandidates={examined} naiveCandidates=1000000");
        check(examined<10000,"nearby queries avoid repeated full-city scans");
        index.Clear(10);index.Add(42,-10,-10);index.Add(43,0,0);index.Add(44,10,10);
        var boundary=new HashSet<int>(index.Nearby(0,0));check(boundary.Contains(42)&&boundary.Contains(43)&&boundary.Contains(44),"adjacent and exact negative cell boundaries included");
        index.Clear(10);check(!new List<int>(index.Nearby(0,0)).Contains(42),"rebuild discards stale references");
        var bad=false;try{index.Clear(0);}catch(ArgumentOutOfRangeException){bad=true;}check(bad,"zero radius rejected");
        check(!index.Add(1,float.NaN,0),"invalid bike position excluded");
        check(new List<int>(index.Nearby(float.NaN,0)).Count==0,"invalid query has no candidates");
    }
}
