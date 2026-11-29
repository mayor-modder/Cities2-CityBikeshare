using System;
using System.Collections.Generic;
using System.Linq;
namespace Bikeshareprototype;

internal sealed class CandidateWindow
{
    private readonly int _limit;
    private readonly uint _waitFrames;
    private int _offset;
    private uint? _pendingSince;
    public CandidateWindow(int limit=16,uint waitFrames=8192) { _limit=limit; _waitFrames=waitFrames; }
    public bool WaitExpired(uint frame) => _pendingSince.HasValue && frame-_pendingSince.Value >= _waitFrames;

    public IEnumerable<T> Batch<T>(IReadOnlyList<T> ranked)
    {
        if (_offset >= ranked.Count) Reset();
        for (int i = _offset; i < Math.Min(ranked.Count, _offset + _limit); i++)
            yield return ranked[i];
    }

    public bool AfterAttempt(int count, bool pending, uint frame)
    {
        // Poll asynchronous road estimates before leaving this page, but a stalled page must yield.
        if (pending)
        {
            _pendingSince ??= frame;
            if (!WaitExpired(frame)) return true;
        }
        _pendingSince = null;
        _offset = _offset + _limit < count ? _offset + _limit : 0;
        return _offset != 0;
    }

    public void Reset() { _offset = 0; _pendingSince = null; }
}

// Pin identities for one pass while callers check live eligibility on each page.
internal sealed class CandidateSweep<T>
{
    private readonly CandidateWindow _pages;
    private T[]? _ranking;
    public CandidateSweep(int pageSize = 16, uint waitFrames = 8192) =>
        _pages = new CandidateWindow(pageSize, waitFrames);

    public int Count => _ranking?.Length ?? 0;
    public IEnumerable<T> Batch(Func<IEnumerable<T>> rank) =>
        _pages.Batch(_ranking ??= rank().ToArray());
    public bool WaitExpired(uint frame) => _pages.WaitExpired(frame);

    public bool AfterAttempt(bool pending, uint frame)
    {
        if (_pages.AfterAttempt(Count, pending, frame)) return true;
        _ranking = null;
        return false;
    }

    public void Reset()
    {
        _ranking = null;
        _pages.Reset();
    }
}
internal enum DistributionFailureAction { AwaitLoading, RetireEmpty, RecoverCargo, RetryRecovery, RerouteDelivery }
internal static class DistributionPolicy
{
    public static int TourWorkPriority(int state,bool loaded)=>loaded?(state==1||state==3?0:1):2;
    public static bool ValidLoadingAccess(bool highway,bool connected,float walk) => !highway&&connected&&!float.IsNaN(walk)&&!float.IsInfinity(walk)&&walk>=0&&walk<=200;
    public static string VehicleTitle(bool heavy) => heavy?"City Bikes Distribution Truck":"City Bikes Distribution Van";
    public static int ReceivingSlots(int sharedFree,int nativeCapacity,int nativeParked,int inbound,int stored=0) =>
        sharedFree<0||nativeCapacity<0||nativeParked<0||inbound<0||stored<0?0:
        Math.Max(0,Math.Min(sharedFree,nativeCapacity-nativeParked-inbound-stored));
    public static int MinimumDispatchLoad(int vanCapacity) => Math.Min(vanCapacity,Math.Max(2,(vanCapacity+1)/2));
    public static bool MissingCollector(bool live,int state)=>!live&&(state==1||state==2||state==3);
    public static bool CanDispatch(int reserved,int vanCapacity,double elapsed,double wait) =>
        reserved>=vanCapacity || reserved>=MinimumDispatchLoad(vanCapacity)&&elapsed>=wait;
    public static bool CanReceiveLoad(int cargo,int slots) => cargo>0&&slots>=cargo;
    public static bool WithinDeliveryBudget(float there,float back,float travelled,float budget,float fallback,bool wider) =>
        !float.IsNaN(there)&&!float.IsInfinity(there)&&there>=0 &&
        (wider?there<=fallback:!float.IsNaN(back)&&!float.IsInfinity(back)&&back>=0&&travelled+there+back<=budget);
    public static bool UsesCollectorSlot(int state,bool vanLive)=>state==0||vanLive&&(state==1||state==2||state==3);
    public static bool UseHeavy(int reserved,int vanCapacity) => reserved>vanCapacity;
    public static int CollectorCapacity(int stationCapacity,bool heavyReady,int vanCapacity) => stationCapacity>=100&&heavyReady?90:vanCapacity;
    public static bool CanRestoreMissingCredit(bool exists,bool stationStock,int service,int inventory) =>
        !exists&&!stationStock&&inventory>=0&&inventory<=4&&
        (service==0||service==1||service==2||service==5||service==6);
    // Native BuildingUtils.MAX_ROAD_CONNECTION_DISTANCE is 8.4m beyond the road half-width.
    public static bool ValidStationAccess(float frontDistance,float roadWidth) =>
        !float.IsNaN(frontDistance)&&!float.IsInfinity(frontDistance)&&frontDistance>=0&&
        !float.IsNaN(roadWidth)&&!float.IsInfinity(roadWidth)&&roadWidth>=0&&frontDistance<=roadWidth*0.5f+8.4f;
    public static bool RequiresPhysicalRecovery(bool rented,bool remoteReused) => rented||remoteReused;
    public static bool CanFaultGarage(string action,bool sessionMatches,bool ownGarage,bool hasCargo,bool arrived) =>
        action=="fullReceiver"&&sessionMatches&&ownGarage&&hasCargo&&arrived;
    public static bool CanFaultReceiver(string action,bool sessionMatches,bool ownStation,bool hasCargo,bool deliveryToReceiver) =>
        (action=="moveReceiver"||action=="removeReceiver")&&sessionMatches&&ownStation&&hasCargo&&deliveryToReceiver;
    public static bool RetireTimedOutVan(bool owned, bool motionKnown, float speedSquared) =>
        owned && motionKnown && speedSquared >= 0 && speedSquared <= 0.01f;
    public static bool OwnsClaim(string owner, string operation) => owner.Length > 0 && owner == operation;
    public static bool CanServeOtherStation(bool sameStation,bool ownRelief,int stored,int inbound,int target)=>
        sameStation||!ownRelief||stored+inbound>=target;
    public static bool FailureInvalidatesReceiver(int tourState)=>tourState==1;
    public static uint EmptyFailureReceiverCooldown(int tourState)=>tourState==0?0u:8192u;
    public static DistributionFailureAction FailureAction(bool loadingPending, int cargo, bool vanLive, bool recovering) =>
        loadingPending ? DistributionFailureAction.AwaitLoading : cargo == 0 ? DistributionFailureAction.RetireEmpty :
        !vanLive ? DistributionFailureAction.RecoverCargo : recovering ? DistributionFailureAction.RetryRecovery : DistributionFailureAction.RerouteDelivery;
    public static int PickupAllowance(bool night,bool returnedAvailable,int free,int deficit,int limit) =>
        Math.Max(0,Math.Min(limit,Math.Min(free,night&&returnedAvailable?free:deficit)));
    public static int DonorAllowance(int deficit,int returns,int limit) => Math.Max(0,Math.Min(limit-returns,deficit-returns));
    public static bool ValidRoadAccess(bool sameRoad, bool connectedRoad, float distance) =>
        (sameRoad || connectedRoad) && !float.IsNaN(distance) && distance >= 0 && distance <= 30;
    public static bool ValidArrival(bool associated, bool pathEnd, float distance, float targetMoved) => associated && pathEnd && !float.IsNaN(distance) && distance <= 30 && targetMoved <= 1;
    public static bool IsNight(double hour, int start, int end) =>
        start < end ? hour >= start && hour < end : hour >= start || hour < end;
    public static int Target(int capacity, bool night, int dayPercent, int nightPercent) =>
        Math.Max(1, (int)Math.Ceiling(capacity * (night ? nightPercent : dayPercent) / 100.0));
    public static bool ContinueRelief(int available, int capacity, int trigger, int target, bool active) =>
        active ? available < Target(capacity, false, target, target) : NeedsRelief(available, capacity, trigger);
    public static bool NeedsRelief(int available, int capacity, int percent) => available * 100L < capacity * (long)percent;
}

// Measures actual displacement across route retries; issuing another path is not progress.
internal sealed class VanProgressWatchdog
{
    public bool Known { get; private set; }
    public uint Frame { get; private set; }
    public float X { get; private set; }
    public float Y { get; private set; }
    public float Z { get; private set; }
    public void Restore(bool known,uint frame,float x,float y,float z)
    { Known=known;Frame=frame;X=x;Y=y;Z=z; }
    public bool Observe(uint frame,float x,float y,float z)
    {
        if(float.IsNaN(x)||float.IsInfinity(x)||float.IsNaN(y)||float.IsInfinity(y)||float.IsNaN(z)||float.IsInfinity(z))return false;
        var dx=x-X;var dy=y-Y;var dz=z-Z;
        if(!Known||dx*dx+dy*dy+dz*dz>=4)Restore(true,frame,x,y,z);
        return true;
    }
    public bool Expired(uint frame,bool owned,bool motionKnown,float speedSquared) =>
        Known && frame-Frame>65536 && DistributionPolicy.RetireTimedOutVan(owned,motionKnown,speedSquared);
}
