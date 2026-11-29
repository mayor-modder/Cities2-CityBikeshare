using System;
using System.Collections.Generic;
using System.Linq;
namespace Bikeshareprototype;

internal sealed class CollectionWaitGroup
{
    public string Id="";
    public double Minutes;
    public bool Announced=false;
    public readonly HashSet<string> Members=new HashSet<string>();
}

// Waiting is advisory: membership never holds or reserves a bike away from renters.
internal sealed class CollectionWaitBook
{
    public readonly List<CollectionWaitGroup> Groups=new List<CollectionWaitGroup>();
    private double _minute=double.NaN;
    private bool _enabled,_relief;
    public void Reset(){Groups.Clear();_minute=double.NaN;_enabled=_relief=false;}
    public CollectionWaitGroup Observe(IEnumerable<string> members)
    {
        var current=new HashSet<string>(members);
        var matches=Groups.Where(g=>g.Members.Overlaps(current)).ToArray();
        var group=matches.OrderByDescending(g=>g.Minutes).FirstOrDefault();
        if(group==null)
        {
            group=new CollectionWaitGroup{Id=Guid.NewGuid().ToString("N")};
            // Preserve admitted clocks under sustained overflow. An untracked group
            // may still dispatch a full load, and joins when pruning/dispatch frees space.
            if(Groups.Count<128)Groups.Add(group);
        }
        foreach(var match in matches)
        {group.Members.UnionWith(match.Members);if(match!=group)Groups.Remove(match);}
        group.Members.UnionWith(current);
        return group;
    }
    public void Prune(IEnumerable<string> available)
    {
        var live=new HashSet<string>(available);
        foreach(var group in Groups)group.Members.IntersectWith(live);
        Groups.RemoveAll(g=>g.Members.Count==0);
    }
    public void Dispatched(CollectionWaitGroup group)=>Groups.RemoveAll(g=>g==group||g.Members.Overlaps(group.Members));
    public void Restore(string id,double minutes,IEnumerable<string> members)
    {
        if(string.IsNullOrEmpty(id)||double.IsNaN(minutes)||double.IsInfinity(minutes)||minutes<0||minutes>1440||Groups.Any(g=>g.Id==id))
            throw new InvalidOperationException("Invalid saved collection wait");
        var group=new CollectionWaitGroup{Id=id,Minutes=minutes};group.Members.UnionWith(members);Groups.Add(group);
    }
    public void Tick(double minute,bool enabled,bool daytimeRelief,int start,int end)
    {
        if(double.IsNaN(minute)||minute<0||minute>=1440)return;
        if(!double.IsNaN(_minute)&&_enabled&&enabled)
        {
            var elapsed=(minute-_minute+1440)%1440;
            var eligible=_relief&&daytimeRelief?elapsed:NightMinutes(_minute,elapsed,start*60,end*60);
            foreach(var group in Groups)group.Minutes=Math.Min(1440,group.Minutes+eligible);
        }
        _minute=minute;_enabled=enabled;_relief=daytimeRelief;
    }
    private static double NightMinutes(double from,double elapsed,int start,int end)
    {
        double total=0;
        for(var day=-1;day<=1;day++)
        {
            var begin=day*1440+start;var finish=day*1440+end+(end<=start?1440:0);
            total+=Math.Max(0,Math.Min(from+elapsed,finish)-Math.Max(from,begin));
        }
        return total;
    }
}
