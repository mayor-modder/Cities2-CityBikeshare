using System;
using System.Collections.Generic;
using System.Diagnostics;
namespace Bikeshareprototype;

// Soft elapsed-time budget for new offers only; never interrupts an allocation.
internal sealed class ProviderOfferBudget<T> where T : notnull
{
    private readonly Func<long> _clock;
    private readonly long _frequency;
    private readonly Dictionary<T,int> _locations=new Dictionary<T,int>();
    private long _started;
    private bool _actorAdmitted;
    public int Attempts { get; private set; }
    public ProviderOfferBudget():this(Stopwatch.GetTimestamp,Stopwatch.Frequency) { }
    internal ProviderOfferBudget(Func<long> clock,long frequency)
    {
        if(frequency<=0)throw new ArgumentOutOfRangeException(nameof(frequency));
        _clock=clock;_frequency=frequency;
    }
    public double ElapsedMilliseconds => (_clock()-_started)*1000.0/_frequency;
    public bool CanContinue => Attempts<64 && ElapsedMilliseconds<8;
    public void Reset(){Attempts=0;_actorAdmitted=false;_locations.Clear();_started=_clock();}
    public bool TryActor()=>_actorAdmitted=CanContinue;
    public bool TryBegin(T location)
    {
        // Complete one admitted actor even if its search crossed the soft deadline.
        if(!_actorAdmitted)return false;
        _actorAdmitted=false;
        _locations.TryGetValue(location,out var count);
        if(count>=4)return false;
        _locations[location]=count+1;Attempts++;return true;
    }
}

// Transient eligibility history, not inventory or ownership. Entity versions are part of T.
internal sealed class ProviderOfferHistory<T> where T : notnull
{
    private struct Attempt
    {
        public T Location,Destination;
        public float X,Z,PickupX,PickupZ;
        public uint Frame;
        public int Count;
    }
    private readonly Dictionary<T,Attempt> _attempts=new Dictionary<T,Attempt>();
    private static float DistanceSquared(float ax,float az,float bx,float bz)
        => (ax-bx)*(ax-bx)+(az-bz)*(az-bz);
    public bool CanOffer(T actor,T location,T destination,float x,float z,float pickupX,float pickupZ,uint frame)
    {
        if(!_attempts.TryGetValue(actor,out var last))return true;
        if(unchecked(frame-last.Frame)<1024)return false;
        if(!EqualityComparer<T>.Default.Equals(destination,last.Destination))return true;
        if(last.Count>=3)return false;
        return !EqualityComparer<T>.Default.Equals(location,last.Location) ||
            DistanceSquared(x,z,last.X,last.Z)>=75*75 ||
            DistanceSquared(pickupX,pickupZ,last.PickupX,last.PickupZ)>=8*8;
    }
    public void Record(T actor,T location,T destination,float x,float z,float pickupX,float pickupZ,uint frame)
    {
        _attempts.TryGetValue(actor,out var last);
        var count=_attempts.ContainsKey(actor)&&EqualityComparer<T>.Default.Equals(destination,last.Destination)?last.Count+1:1;
        _attempts[actor]=new Attempt{Location=location,Destination=destination,X=x,Z=z,PickupX=pickupX,PickupZ=pickupZ,Frame=frame,Count=count};
    }
    public void RemoveWhere(Predicate<T> predicate)
    {foreach(var key in new List<T>(_attempts.Keys))if(predicate(key))_attempts.Remove(key);}
    public void Clear()=>_attempts.Clear();
}
