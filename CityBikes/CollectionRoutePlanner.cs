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
    public int Bikes,Anchor;
    public float Distance;
    public bool Pending;
    internal bool NeedsVanRoute(int vanCapacity) => Pending || Bikes<=vanCapacity;
}
internal sealed class CollectionSeedSearch
{
    private const int SeedsPerPage = 5;
    private const uint PageWaitFrames = 2048;
    private const uint DispatchIntervalFrames = 512;
    public const int MaxRackGroups = 48;
    public const int MaxGroups = MaxRackGroups + 1; // One optional donor.

    // Five fresh seeds leave one evaluation for the best partial plan from an earlier page.
    public readonly CandidateSweep<int> Pages = new CandidateSweep<int>(SeedsPerPage, PageWaitFrames);
    public CollectionPlan? BestPlan;

    public void Reset()
    {
        Pages.Reset();
        BestPlan = null;
    }

    public static uint SweepLifetime(int groups)
    {
        var pages = (uint)((groups + SeedsPerPage - 1) / SeedsPerPage);
        // Reserve time for the shared return leg before seed queries can start.
        return 8192 + pages * (PageWaitFrames + DispatchIntervalFrames);
    }

    public IEnumerable<CollectionStop> Batch(CollectionStop[] ranked)
    {
        var bestSeed = BestPlan?.Stops[0];
        var previous = ranked.FirstOrDefault(s=>s.Id==bestSeed);
        if(previous!=null)yield return previous;
        foreach (var id in Pages.Batch(() => ranked.Select(seed => seed.Id)))
        {
            if (id == bestSeed) continue;
            var seed = ranked.FirstOrDefault(stop => stop.Id == id);
            if (seed != null) yield return seed;
        }
    }
}
internal static class CollectionRoutePlanner
{
    public static CollectionPlan Plan(IReadOnlyList<CollectionStop> stops,CollectionStop start,CollectionStop receiver,
        int limit,int maxStops,bool night,Func<int,int,float> drive,float budget=-1,bool alreadyLoaded=false,int minimumBatch=1,
        int fullLoad=0,float locality=float.PositiveInfinity,int? fixedAnchor=null,int? depot=null,CollectionSeedSearch? seedWindow=null,uint frame=0,
        bool dispatchTruck=false)
    {
        if(fullLoad<=0)fullLoad=limit;
        if (dispatchTruck)
        {
            // A standalone truck cannot dispatch with a van-sized manifest.
            fullLoad++;
            minimumBatch = Math.Max(minimumBatch, fullLoad);
        }
        if(limit<minimumBatch)return new CollectionPlan();
        fullLoad = Math.Min(fullLoad, limit);
        var returnLeg=depot.HasValue?drive(receiver.Id,depot.Value):0;
        if(float.IsNaN(returnLeg))return new CollectionPlan{Pending=true,};
        if(float.IsInfinity(returnLeg)||returnLeg<0)return new CollectionPlan();
        if(budget<0)budget=night?8000:4500;
        if(returnLeg>budget)return new CollectionPlan();
        var best=new CollectionPlan();var pending=false;
        var previous = seedWindow?.BestPlan;
        var fallback = previous == null ? null : PlanGreedy(stops, start, receiver, limit, maxStops, night,
            drive, budget - returnLeg, alreadyLoaded, locality: locality, fixedAnchor: fixedAnchor, fixedSequence: previous.Stops);
        if (fallback != null) Consider(fallback);
        var seeds=stops.Where(s=>s.Count>0).OrderBy(s=>
            (Distance(start,s)+Distance(s,receiver)-Distance(start,receiver)+20)/Math.Min(s.Count,limit)).ThenBy(s=>s.Id).ToArray();
        foreach(var seed in seedWindow?.Batch(seeds)??seeds)
            Consider(PlanGreedy(stops,start,receiver,limit,maxStops,night,drive,budget-returnLeg,alreadyLoaded,seed.Id,locality,fixedAnchor));
        if (seedWindow != null && (fallback?.Pending != true || Better(best, previous!, fullLoad)))
            seedWindow.BestPlan = best.Bikes > 0 ? best : null;
        // A known full load need not wait for unrelated route estimates. Partial
        // plans wait for this bounded seed set so an unknown full load is not missed.
        if(pending&&best.Bikes<fullLoad && (seedWindow==null||!seedWindow.Pages.WaitExpired(frame)))
        {
            seedWindow?.Pages.AfterAttempt(true,frame);
            return new CollectionPlan{Pending=true};
        }
        best.Pending = seedWindow != null && best.Bikes < fullLoad && seedWindow.Pages.AfterAttempt(false, frame);
        return best;

        void Consider(CollectionPlan candidate)
        {
            candidate.Distance += returnLeg;
            pending |= candidate.Pending;
            if (candidate.Bikes >= minimumBatch && Better(candidate, best, fullLoad)) best = candidate;
        }
    }
    internal static bool Better(CollectionPlan candidate,CollectionPlan current,int fullLoad)
    {
        if(candidate.Bikes==0)return false;
        if(current.Bikes==0)return true;
        if((candidate.Bikes>=fullLoad)!=(current.Bikes>=fullLoad))return candidate.Bikes>=fullLoad;
        return candidate.Distance/candidate.Bikes<current.Distance/current.Bikes ||
            candidate.Distance/candidate.Bikes==current.Distance/current.Bikes&&candidate.Bikes>current.Bikes;
    }
    private static CollectionPlan PlanGreedy(IReadOnlyList<CollectionStop> stops,CollectionStop start,CollectionStop receiver,
        int limit,int maxStops,bool night,Func<int,int,float> drive,float budget,bool alreadyLoaded,int? firstPickup=null,
        float locality=float.PositiveInfinity,int? fixedAnchor=null,IReadOnlyList<int>? fixedSequence=null)
    {
        var result=new CollectionPlan();
        if(limit<=0||maxStops<=0)return result;
        if(budget<0)budget=night?8000:4500;
        var current=start;
        var back=drive(current.Id,receiver.Id);
        if(float.IsNaN(back)){result.Pending=true;return result;}
        if(float.IsInfinity(back)||back<0){return result;}
        if(back>budget){return result;}
        result.Distance=back;
        var anchor = fixedAnchor ?? (fixedSequence == null ? firstPickup : fixedSequence[0]);
        result.Anchor=anchor??-1;
        var remaining=stops.Where(s=>s.Count>0).OrderBy(s=>s.Id).ToList();
        while(remaining.Count>0&&result.Bikes<limit&&result.Stops.Count<maxStops&&
            (fixedSequence==null||result.Stops.Count<fixedSequence.Count))
        {
            // Straight-line geometry only shortlists; directed native road costs decide.
            var requiredStop = fixedSequence != null ? fixedSequence[result.Stops.Count] :
                result.Stops.Count == 0 ? firstPickup : null;
            var shortlist=requiredStop.HasValue?remaining.Where(s=>s.Id==requiredStop.Value).ToArray():remaining.OrderBy(s=>(Distance(current,s)+Distance(s,receiver)-Distance(current,receiver)+20)/Math.Min(s.Count,limit-result.Bikes)).Take(6).ToArray();
            CollectionStop? best=null;float bestScore=float.PositiveInfinity,bestExtra=0,bestBack=0;
            foreach(var stop in shortlist)
            {
                if(anchor.HasValue&&!float.IsPositiveInfinity(locality))
                {
                    var outbound=drive(anchor.Value,stop.Id);var inbound=drive(stop.Id,anchor.Value);
                    if(float.IsNaN(outbound)||float.IsNaN(inbound)){result.Pending=true;continue;}
                    if(outbound<0||inbound<0||outbound>locality||inbound>locality)continue;
                }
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
            if(best==null)
            {
                if(requiredStop.HasValue){return result;}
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
