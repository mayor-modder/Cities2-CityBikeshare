using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Serialization.Entities;
using Unity.Entities;
using Unity.Mathematics;

namespace Bikeshareprototype
{
    // Compile the production reader/writer with a small serializer transport. This
    // exercises field order, old-schema gates and entity remapping without a game.
    public partial class BikeshareProbeSystem
    {
        private readonly Dictionary<string,DistributionTour> _tours=new();
        private readonly HashSet<string> _reliefStations=new();
        private readonly CollectionWaitBook _collectionWaits=new();
        private DistributionSettings _distribution=new();
        private bool _distributionRestored;
        private static void CheckCount(int count){if(count<0||count>100000)throw new InvalidOperationException();}
        public static void TestDistributionSaves(Action<bool,string> check)
        {
            for(var schema=1;schema<=6;schema++)
            {
                var wire=new SaveWire();
                wire.Write("{\"vanCapacity\":9,\"nightStart\":2,\"nightEnd\":6}");
                if(schema>=2){wire.Write(1);wire.Write("receiver");}
                wire.Write(1);
                wire.Write("old-tour");wire.Write("source");wire.Write("receiver");wire.Write("carrying bikes");
                wire.Write(1);wire.Write(1);wire.Write(3);wire.Write(123u);wire.Write(new Entity{Index=10,Version=2});
                if(schema>=4){wire.Write(new float3{ x=12,y=2,z=34 });wire.Write(true);}
                if(schema>=6){wire.Write(200);wire.Write(true);}
                wire.Write(2);wire.Write("loaded-a");wire.Write("loaded-b");
                var loaded=new BikeshareProbeSystem();loaded.DeserializeDistribution(wire,schema);
                var tour=loaded._tours["old-tour"];
                check(wire.AtEnd&&loaded._distributionRestored,$"Schema {schema} consumes exactly its existing record layout");
                check(!tour.LocalRound&&tour.ExtraBatches==2&&tour.Assets.SequenceEqual(new[]{"loaded-a","loaded-b"}),$"Schema {schema} preserves legacy manifests without inventing a collection area");
                check(tour.Recovery.Index==1010&&tour.Recovery.Version==2,$"Schema {schema} recovery entities use serializer remapping");
                check(tour.Capacity==(schema>=6?200:9)&&loaded._distribution.vanCapacity==9,$"Schema {schema} preserves old capacities and user settings");
                check(loaded._distribution.partialWaitMinutes==5&&loaded._distribution.localityMetres==750&&loaded._distribution.tripBudgetMetres==2500,$"Schema {schema} migrates only new local settings");
            }
            var original=new BikeshareProbeSystem();
            original._tours.Add("new",new DistributionTour{Id="new",SourceEpoch="source",DestinationEpoch="receiver",Capacity=8,
                Assets=new List<string>{"a","b"},Index=1,State=0,LocalRound=true,CollectionArea=new Entity{Index=20,Version=3},
                AreaPosition=new float3{x=42,y=5,z=18},Locality=750,TripBudget=2500,FallbackDistance=1500,WaitMinutes=5.5,
                Night=true,ExtraBatches=1,PlannedStops=3,PlannedDistance=1240,DeliveryPending=true,PickupPlanning=true,WiderDelivery=true,PickupFailures=2,BatchTarget=8,WaitThreshold=5,PlanningStarted=123});
            original._collectionWaits.Restore("waiting",4.5,new[]{"c","d"});
            var data=new SaveWire();original.SerializeDistribution(data);
            var restored=new BikeshareProbeSystem();restored.DeserializeDistribution(data,7);var actual=restored._tours["new"];
            check(data.AtEnd&&actual.LocalRound&&actual.CollectionArea.Index==1020&&actual.AreaPosition.x==42,"Schema 7 restores the retained area using entity remapping");
            check(actual.TripBudget==2500&&actual.Locality==750&&actual.FallbackDistance==1500&&actual.WaitMinutes==5.5,"Schema 7 preserves tour limits and elapsed wait");
            check(actual.Night&&actual.ExtraBatches==1&&actual.PlannedStops==3&&actual.PlannedDistance==1240&&actual.PickupPlanning&&actual.DeliveryPending&&actual.WiderDelivery&&actual.PickupFailures==2,"Schema 7 resumes pending planning and failure state");
            check(actual.Assets.SequenceEqual(new[]{"a","b"})&&restored._collectionWaits.Groups.Single().Minutes==4.5,"Schema 7 keeps exact manifest and pending group age");
            restored._collectionWaits.Tick(500,true,true,1,5);check(restored._collectionWaits.Groups.Single().Minutes==4.5,"First clock sample after restore does not count offline time");
            original._tours["new"].TripBudget=float.NaN;data=new SaveWire();original.SerializeDistribution(data);
            var rejected=false;try{new BikeshareProbeSystem().DeserializeDistribution(data,7);}catch(InvalidOperationException){rejected=true;}
            check(rejected,"Malformed local distance cannot silently remove the saved route limit");
        }
    }
    internal sealed class SaveWire : IWriter,IReader
    {
        private readonly List<object> _values=new();private int _index;
        public bool AtEnd=>_index==_values.Count;
        public void Write<T>(T value)=>_values.Add(value!);
        public void Read<T>(out T value)
        {
            var raw=_values[_index++];
            if(raw is Entity entity&&entity.Index!=0)raw=new Entity{Index=entity.Index+1000,Version=entity.Version};
            value=(T)raw;
        }
    }
}

// Only boundary types are substituted. Production serialization code above is linked.
namespace Colossal.Serialization.Entities
{
    public interface IWriter{void Write<T>(T value);}
    public interface IReader{void Read<T>(out T value);}
}
namespace Unity.Entities { public struct Entity { public int Index,Version; } }
namespace Unity.Mathematics
{
    public struct float3 { public float x,y,z; }
    #pragma warning disable CS8981 // Match the production Unity boundary type.
    public static class math
    {
        public static bool isfinite(float value)=>float.IsFinite(value);
        public static bool isfinite(float3 value)=>isfinite(value.x)&&isfinite(value.y)&&isfinite(value.z);
        public static bool all(bool value)=>value;
    }
}
namespace UnityEngine
{
    public static class JsonUtility
    {
        private static readonly System.Text.Json.JsonSerializerOptions Options=new(){IncludeFields=true};
        public static string ToJson(object value)=>System.Text.Json.JsonSerializer.Serialize(value,Options);
        public static void FromJsonOverwrite(string json,object target)
        {
            var value=System.Text.Json.JsonSerializer.Deserialize(json,target.GetType(),Options)!;
            foreach(var field in target.GetType().GetFields())field.SetValue(target,field.GetValue(value));
        }
    }
}
