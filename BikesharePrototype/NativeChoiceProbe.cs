using Game.Citizens;
using Game.Common;
using Game.Pathfind;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private void BeginRouting(Entity actor, uint frame)
    {
        var probe = _case!;
        if (probe.RoutingMode == "controlled")
        {
            RequestBikePath(actor, frame);
            return;
        }
        if (probe.RoutingMode == "nativeReplan")
        {
            // CreatureUtils.RequireNewPath recognizes this flag. ResidentAISystem
            // constructs the query, preserving native modes, costs and destination.
            var owner = EntityManager.GetComponentData<PathOwner>(actor);
            owner.m_State |= PathFlags.Obsolete;
            EntityManager.SetComponentData(actor, owner);
            probe.NativeReplans++;
            Emit("native_replan_requested", frame,
                note: "Marked the pre-existing route obsolete once. Vanilla constructs the replacement query; no path methods, weights, destination or purpose were changed.");
        }
        else
            Emit("bike_offer_available", frame,
                note: "Availability/keeper assignment only; existing route and pathfinding parameters untouched.");
    }

    private void ObserveNativePickup(uint frame)
    {
        var probe = _case!;
        if (frame - probe.StartFrame > _journal.Configuration.timeoutFrames)
        { Fail("Native choice observation timed out without an observed pickup and ride.", frame); return; }
        if (probe.Stage == 0 && AtStop(probe))
        { Fail("The citizen arrived at the unchanged destination without collecting the offered bicycle.", frame); return; }
        if (!Assigned(probe))
        { Fail("The provisional bicycle assignment ended before an observed native-choice pickup and ride.", frame); return; }

        var actor = Actor(probe);
        if (actor == Entity.Null) return;
        probe.Actor = actor;
        if (!EntityManager.HasComponent<Target>(actor) ||
            Property(EntityManager.GetComponentData<Target>(actor).m_Target) != probe.Stop ||
            !EntityManager.HasComponent<TravelPurpose>(probe.Citizen) ||
            EntityManager.GetComponentData<TravelPurpose>(probe.Citizen).m_Purpose != probe.StopPurpose)
        { Fail("The native trip destination or purpose changed before the pickup proof completed.", frame); return; }

        if (frame - probe.LastRouteDiagnosticFrame >= 2048)
        {
            probe.LastRouteDiagnosticFrame = frame;
            Emit("native_route_state", frame, note: "Observing native routing; no custom query or additional invalidation.");
        }
        var driving = Driving(actor, probe.Bike);
        var position = EntityManager.GetComponentData<Transform>(probe.Bike).m_Position;
        if (probe.Stage == 0 && driving)
        {
            var distance = math.distance(position, probe.PickupPosition);
            Emit("pickup_observed", frame, distance);
            if (distance > 15)
            { Fail("First native-choice boarding was not observed within 15 meters of the provider.", frame); return; }
            probe.FirstRidePosition = position;
            probe.BoardFrame = frame;
            probe.Stage = 1;
        }
        else if (probe.Stage == 1 && driving && frame > probe.BoardFrame &&
                 math.distance(position, probe.FirstRidePosition) >= 10)
        {
            Emit("bike_moving", frame, math.distance(position, probe.FirstRidePosition));
            Emit("autonomous_pickup_complete", frame,
                note: "Observed pickup and riding on the original trip. Run the checker with --autonomous-pickup.");
            _journal.Status($"NATIVE PICKUP OBSERVED: case={probe.Id}, citizen={ProbeJournal.Key(probe.Citizen)}, bike={ProbeJournal.Key(probe.Bike)}, mode={probe.RoutingMode}. Run verify_evidence.py --autonomous-pickup.");
            _case = null;
            return;
        }
        if (EntityManager.HasComponent<PathOwner>(actor) &&
            (EntityManager.GetComponentData<PathOwner>(actor).m_State & PathFlags.Failed) != 0)
            Fail("Vanilla's replacement path failed; no custom bicycle path was submitted.", frame);
    }
}
