using System;
using System.Collections.Generic;
namespace Bikeshareprototype;
// Broad phase only: callers revalidate live ownership and exact distance before using a candidate.
internal sealed class SpatialCandidateIndex<T>
{
    private readonly Dictionary<long,List<T>> _cells=new Dictionary<long,List<T>>();
    private float _size;
    public SpatialCandidateIndex(float size) => Clear(size);
    public void Clear(float size)
    {
        if(float.IsNaN(size)||float.IsInfinity(size)||size<=0)throw new ArgumentOutOfRangeException(nameof(size));
        _size=size;_cells.Clear();
    }
    private static long Key(int x,int z) => ((long)x<<32)|(uint)z;
    private bool Cell(float x,float z,out int cx,out int cz)
    {
        cx=cz=0;var a=Math.Floor((double)x/_size);var b=Math.Floor((double)z/_size);
        if(double.IsNaN(a)||double.IsNaN(b)||a<=int.MinValue||a>=int.MaxValue||b<=int.MinValue||b>=int.MaxValue)return false;
        cx=(int)a;cz=(int)b;return true;
    }
    public bool Add(T item,float x,float z)
    {
        if(!Cell(x,z,out var cx,out var cz))return false;
        var key=Key(cx,cz);
        if(!_cells.TryGetValue(key,out var list)){list=new List<T>();_cells.Add(key,list);}
        list.Add(item);return true;
    }
    public IEnumerable<T> Nearby(float x,float z)
    {
        if(!Cell(x,z,out var cx,out var cz))yield break;
        for(var dx=-1;dx<=1;dx++)for(var dz=-1;dz<=1;dz++)
            if(_cells.TryGetValue(Key(cx+dx,cz+dz),out var list))foreach(var item in list)yield return item;
    }
}

internal sealed class ProviderSearchBudget
{
    public int Actors { get; private set; }
    public int Returned { get; private set; }
    public int Pickups { get; private set; }
    public bool CanContinue => Actors<2048 && Returned<8192 && Pickups<8192;
    public void Reset(){Actors=Returned=Pickups=0;}
    public bool TryActor(){if(Actors>=2048)return false;Actors++;return true;}
    public bool TryPickup(){if(Pickups>=8192)return false;Pickups++;return true;}
    public bool TryReturned(){if(Returned>=8192)return false;Returned++;return true;}
}
