using System;
using System.Collections.Generic;
using Colossal.Serialization.Entities;
using Unity.Mathematics;
using UnityEngine;
namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private void SerializeDistribution<TWriter>(TWriter w) where TWriter:IWriter
    {
        w.Write(JsonUtility.ToJson(_distribution)); w.Write(_reliefStations.Count);
        foreach (var id in _reliefStations) w.Write(id);
        w.Write(_tours.Count);
        foreach(var t in _tours.Values)
        {
            w.Write(t.Id);w.Write(t.SourceEpoch);w.Write(t.DestinationEpoch);w.Write(t.Reason);w.Write(t.State);w.Write(t.Index);w.Write(t.Retries);w.Write(t.RetryAt);w.Write(t.Recovery);w.Write(t.RecoveryPosition);w.Write(t.RecoveryPositionKnown);
            w.Write(t.Capacity);w.Write(t.Heavy);
            w.Write(t.Assets.Count);foreach(var a in t.Assets)w.Write(a);
            w.Write(t.LocalRound);w.Write(t.CollectionArea);w.Write(t.AreaPosition);w.Write(t.Locality);w.Write(t.TripBudget);w.Write(t.FallbackDistance);
            w.Write((float)t.WaitMinutes);w.Write(t.Night);w.Write(t.ExtraBatches);w.Write(t.PlannedStops);w.Write(t.PlannedDistance);
            w.Write(t.DeliveryPending);w.Write(t.WiderDelivery);w.Write(t.PickupPlanning);w.Write(t.PickupFailures);w.Write(t.BatchTarget);w.Write(t.WaitThreshold);
        }
        w.Write(_collectionWaits.Groups.Count);
        foreach(var group in _collectionWaits.Groups)
        {w.Write(group.Id);w.Write((float)group.Minutes);w.Write(group.Members.Count);foreach(var member in group.Members)w.Write(member);}
    }
    private void DeserializeDistribution<TReader>(TReader r, int schema) where TReader:IReader
    {
        _tours.Clear();_collectionWaits.Reset();r.Read(out string settings);_distribution=new DistributionSettings();JsonUtility.FromJsonOverwrite(settings,_distribution);
        if(schema<7)_distribution.SetLocalDefaults();
        if(!_distribution.Valid())throw new InvalidOperationException("Invalid saved service settings");
        _reliefStations.Clear();
        if (schema >= 2)
        {
            r.Read(out int reliefCount); CheckCount(reliefCount);
            for (var i = 0; i < reliefCount; i++) { r.Read(out string id); _reliefStations.Add(id); }
        }
        r.Read(out int count);CheckCount(count);
        for(var n=0;n<count;n++)
        {
            var t=new DistributionTour();r.Read(out t.Id);r.Read(out t.SourceEpoch);r.Read(out t.DestinationEpoch);r.Read(out t.Reason);r.Read(out t.State);r.Read(out t.Index);r.Read(out t.Retries);r.Read(out t.RetryAt);r.Read(out t.Recovery);
            if(schema>=4){r.Read(out t.RecoveryPosition);r.Read(out t.RecoveryPositionKnown);}
            if(schema>=6){r.Read(out t.Capacity);r.Read(out t.Heavy);}else t.Capacity=_distribution.vanCapacity;
            if(t.Capacity<1||t.Capacity>200||t.Heavy&&t.Capacity!=200&&t.Capacity!=90)throw new InvalidOperationException("Invalid saved collector capacity");
            t.ExtraBatches=2; // Existing saved tours deliver their manifest without expanding it.
            r.Read(out int assets);CheckCount(assets);for(var i=0;i<assets;i++){r.Read(out string id);t.Assets.Add(id);}
            if(schema>=7)
            {
                r.Read(out t.LocalRound);r.Read(out t.CollectionArea);r.Read(out t.AreaPosition);r.Read(out t.Locality);r.Read(out t.TripBudget);r.Read(out t.FallbackDistance);
                r.Read(out float waited);t.WaitMinutes=waited;r.Read(out t.Night);r.Read(out t.ExtraBatches);r.Read(out t.PlannedStops);r.Read(out t.PlannedDistance);
                r.Read(out t.DeliveryPending);r.Read(out t.WiderDelivery);r.Read(out t.PickupPlanning);r.Read(out t.PickupFailures);r.Read(out t.BatchTarget);r.Read(out t.WaitThreshold);
                if(t.LocalRound&&(t.BatchTarget<1||t.BatchTarget>50||!math.isfinite(t.WaitThreshold)||t.WaitThreshold<0||t.WaitThreshold>60||!math.all(math.isfinite(t.AreaPosition))||!math.isfinite(t.Locality)||t.Locality<100||t.Locality>5000||
                    !math.isfinite(t.TripBudget)||t.TripBudget<500||t.TripBudget>20000||!math.isfinite(t.FallbackDistance)||t.FallbackDistance<100||t.FallbackDistance>5000)||
                    !math.isfinite(waited)||waited<0||waited>1440||t.Index<0||t.Index>assets||t.ExtraBatches<0||t.ExtraBatches>2)
                    throw new InvalidOperationException("Invalid saved local collection state");
            }
            _tours.Add(t.Id,t);
        }
        if(schema>=7)
        {
            r.Read(out int waits);if(waits<0||waits>128)throw new InvalidOperationException("Invalid saved collection wait count");
            for(var n=0;n<waits;n++)
            {
                r.Read(out string id);r.Read(out float minutes);r.Read(out int members);CheckCount(members);
                var ids=new List<string>();for(var i=0;i<members;i++){r.Read(out string member);ids.Add(member);}
                _collectionWaits.Restore(id,minutes,ids);
            }
        }
        _distributionRestored=true;
    }
}
