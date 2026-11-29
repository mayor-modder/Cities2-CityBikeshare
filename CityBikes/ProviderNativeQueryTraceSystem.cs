using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Game;
using Game.Pathfind;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace Bikeshareprototype;

// Read-only, temporary diagnostic of native requests after ResidentAISystem runs.
public sealed partial class ProviderNativeQueryTraceSystem : GameSystemBase
{
    public override int GetUpdateInterval(SystemUpdatePhase phase) => 1;
    protected override void OnUpdate() => World.GetOrCreateSystemManaged<BikeshareProbeSystem>().TraceNativeProviderQueries();
}

public partial class BikeshareProbeSystem
{
    private readonly Dictionary<Entity, ProviderLease> _queryTraceActors = new Dictionary<Entity, ProviderLease>();
    private readonly HashSet<string> _tracedNativeQueries = new HashSet<string>();
    private static readonly FieldInfo? TraceQueues = typeof(PathfindSetupSystem).GetField("m_ActiveQueues", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? TraceDependencies = typeof(PathfindSetupSystem).GetField("m_QueueDependencies", BindingFlags.NonPublic | BindingFlags.Instance);

    internal void TraceNativeProviderQueries()
    {
        if (_queryTraceActors.Count == 0 || _tracedNativeQueries.Count >= 16 || TraceQueues == null || TraceDependencies == null) return;
        // Native requests are copied only after every producer job has completed.
        EntityManager.CompleteAllTrackedJobs();
        ((JobHandle)TraceDependencies.GetValue(_pathfind)).Complete();
        foreach (var entry in (IEnumerable)TraceQueues.GetValue(_pathfind))
        {
            var type = entry.GetType();
            if (!(type.GetField("m_System").GetValue(entry) is ResidentAISystem)) continue;
            var producedFrame = (uint)type.GetField("m_ResultFrame").GetValue(entry) - 64u;
            var queue = (NativeQueue<SetupQueueItem>)type.GetField("m_Queue").GetValue(entry);
            using var requests = queue.ToArray(Allocator.Temp);
            foreach (var request in requests)
            {
                if (!_queryTraceActors.TryGetValue(request.m_Owner, out var lease) || !_tracedNativeQueries.Add(lease.Id + ":" + producedFrame)) continue;
                var parameters = request.m_Parameters;
                _journal.Write(new Observation { eventName = "native_provider_query", frame = _simulation.frameIndex,
                    caseId = lease.Id, poolEpoch = _poolEpoch, citizen = ProbeJournal.Key(lease.Citizen), actor = ProbeJournal.Key(request.m_Owner),
                    bike = ProbeJournal.Key(lease.Bike), pickup = ProbeJournal.Key(lease.Provider), parkingLane = ProbeJournal.Key(parameters.m_ParkingTarget),
                    target = ProbeJournal.Key(request.m_Destination.m_Entity),
                    note = "Copied native ResidentAISystem request without changing its queue or parameters. Methods: " + parameters.m_Methods +
                        "; parking target: " + ProbeJournal.Key(parameters.m_ParkingTarget) + "; parking delta: " + parameters.m_ParkingDelta +
                        "; pathfind flags: " + parameters.m_PathfindFlags + "; parking size: " + parameters.m_ParkingSize + "; produced frame: " + producedFrame + "; offered frame: " + lease.StartFrame +
                        "; lease active at capture: " + _providerLeases.ContainsKey(lease.Id) +
                        "; borrower assignment active: " + (EntityManager.Exists(lease.Citizen) && EntityManager.HasComponent<Game.Citizens.BicycleOwner>(lease.Citizen) &&
                            EntityManager.IsComponentEnabled<Game.Citizens.BicycleOwner>(lease.Citizen) && EntityManager.GetComponentData<Game.Citizens.BicycleOwner>(lease.Citizen).m_Bicycle == lease.Bike) +
                        "; normalized garage parking delta: " + (EntityManager.HasComponent<Game.Net.ConnectionLane>(parameters.m_ParkingTarget) ? "-1" : parameters.m_ParkingDelta.ToString()) });
            }
        }
    }
}
