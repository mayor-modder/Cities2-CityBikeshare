using System;
using System.Collections.Generic;
using System.Linq;
namespace Bikeshareprototype;
internal sealed class CollectionStop
{
    public readonly int Id,Count;
    public readonly float X,Z;
    public CollectionStop(int id,float x,float z,int count){Id=id;X=x;Z=z;Count=count;}
}
internal sealed class CollectionPlan
{
    public readonly List<int> Stops=new List<int>();
    public readonly Dictionary<int,int> Pickups=new Dictionary<int,int>();
    public int Bikes;
    public float Distance;
    public bool Pending;
}
internal static class CollectionRoutePlanner
{
    public static CollectionPlan Plan(IReadOnlyList<CollectionStop> stops,CollectionStop start,CollectionStop receiver,
        int limit,int maxStops,bool night,Func<int,int,float> drive,float budget=-1,bool alreadyLoaded=false)
    {
        var result=new CollectionPlan();
        if(limit<=0||maxStops<=0)return result;
        if(budget<0)budget=night?8000:4500;
        var current=start;
        var back=drive(current.Id,receiver.Id);
        if(float.IsNaN(back)){result.Pending=true;return result;}
        if(float.IsInfinity(back)||back<0||back>budget)return result;
        result.Distance=back;
        var remaining=stops.Where(s=>s.Count>0).OrderBy(s=>s.Id).ToList();
        while(remaining.Count>0&&result.Bikes<limit&&result.Stops.Count<maxStops)
        {
            // Straight-line geometry only shortlists; directed native road costs decide.
            var shortlist=remaining.OrderBy(s=>(Distance(current,s)+Distance(s,receiver)-Distance(current,receiver)+20)/Math.Min(s.Count,limit-result.Bikes)).Take(6).ToArray();
            CollectionStop? best=null;float bestScore=float.PositiveInfinity,bestExtra=0,bestBack=0;
            foreach(var stop in shortlist)
            {
                var there=drive(current.Id,stop.Id);var home=drive(stop.Id,receiver.Id);
                if(float.IsNaN(there)||float.IsNaN(home)){result.Pending=true;continue;}
                if(float.IsInfinity(there)||float.IsInfinity(home)||there<0||home<0)continue;
                var extra=Math.Max(0,there+home-back);var count=Math.Min(stop.Count,limit-result.Bikes);
                if(result.Distance+extra>budget)continue;
                // A first pickup may justify leaving the depot; once loaded, require
                // a useful density instead of crossing the city for isolated returns.
                if((alreadyLoaded||result.Bikes>0)&&extra/count>(night?200:100))continue;
                var score=(extra+20)/count;
                if(score<bestScore){best=stop;bestScore=score;bestExtra=extra;bestBack=home;}
            }
            if(result.Pending)return result;
            if(best==null)
            {
                // Try the next bounded shortlist when this one is unreachable/inefficient.
                foreach(var stop in shortlist)remaining.Remove(stop);
                continue;
            }
            result.Stops.Add(best.Id);result.Pickups[best.Id]=Math.Min(best.Count,limit-result.Bikes);result.Bikes+=result.Pickups[best.Id];
            result.Distance+=bestExtra;back=bestBack;current=best;remaining.Remove(best);
        }
        return result;
    }
    private static float Distance(CollectionStop a,CollectionStop b)
    {var x=a.X-b.X;var z=a.Z-b.Z;return (float)Math.Sqrt(x*x+z*z);}
}
