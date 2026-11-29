using System;
using Game.Citizens;
using Game.Common;
using Game.Creatures;
using Game.Pathfind;
using Game.Vehicles;
using Unity.Entities;
using Transform = Game.Objects.Transform;
using PersonalCar = Game.Vehicles.PersonalCar;

namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    private CustodyProbeJournal? _custodyProbeJournal;
    private ProviderLease? _custodySelectedLease;
    private ProviderLease? _custodyHeldLease;
    private Entity _custodyCustodian;
    private string _custodySelection = "";
    private string _custodyRunId = "";
    private string _custodyLastSignature = "";
    private uint _custodySelectionFrame;
    private uint _custodyNextCheckpoint;
    private uint _custodyRetentionFrame;
    private uint _custodyLastRetentionFrame;
    private bool _custodyHomewardObserved;
    private bool _custodyRetainAttempted;
    private bool _custodyRetained;
    private bool _custodyContinuityBroken;
    private bool _custodySweepProven;
    private bool _custodyLoaded;
    private bool _custodyMissingReported;

    internal ProviderLease? HeldCustodyProbeLease => _custodyHeldLease;
    internal bool CustodyOwnerSweepProven => _custodySweepProven && !_custodyContinuityBroken;

    private void InitializeCustodyProbe()
    {if(CityBikesDiagnostics.DevelopmentBuild)_custodyProbeJournal = new CustodyProbeJournal(_journal.DirectoryPath);}

    private void ResetCustodyProbe(uint frame)
    {
        if (_custodySelectedLease != null)
            WriteCustodyEvent(new CustodyProbeObservation
            {
                runId = _custodyRunId, frame = frame, leaseId = _custodySelectedLease.Id,
                bike = ProbeJournal.Key(_custodySelectedLease.Bike), citizen = ProbeJournal.Key(_custodySelectedLease.Citizen)
            }, "custody_city_unloaded", "City load ended this probe; no observations carry into the new world.");
        _custodySelectedLease = _custodyHeldLease = null;
        _custodyCustodian = Entity.Null;
        _custodySelection = _custodyRunId = _custodyLastSignature = "";
        _custodyHomewardObserved = _custodyRetainAttempted = _custodyRetained = false;
        _custodyContinuityBroken = _custodySweepProven = _custodyLoaded = _custodyMissingReported = false;
        _custodyProbeJournal?.DisarmForCityLoad();
    }

    // Must run each simulation frame before ResidentAISystem and before normal provider cleanup.
    // No native state is written in observation-only mode.
    private void TickCustodyProbe(uint frame)
    {
        if (_custodyProbeJournal == null) return;
        _custodyProbeJournal.Reload();
        var control = _custodyProbeJournal.Configuration;
        if (_custodyHeldLease == null && !control.enabled) return;
        if (_custodyHeldLease == null)
        {
            var selection = control.runId + "|" + control.targetBike;
            if (selection != _custodySelection)
            {
                _custodySelection = selection;
                _custodyRunId = control.runId;
                _custodySelectedLease = null;
                _custodyLastSignature = "";
                _custodySelectionFrame = frame;
                _custodyNextCheckpoint = 1;
                _custodyHomewardObserved = _custodyRetainAttempted = _custodyMissingReported = false;
            }
            if (_custodySelectedLease == null)
                foreach (var lease in _providerLeases.Values)
                    if (ProbeJournal.Key(lease.Bike) == control.targetBike)
                    { _custodySelectedLease = lease; break; }
            if (_custodySelectedLease == null)
            {
                if (!_custodyMissingReported)
                {
                    WriteCustodyEvent(new CustodyProbeObservation { runId = _custodyRunId, frame = frame, bike = control.targetBike },
                        "custody_target_missing", "Target must match a recorded provider rental in this loaded city.");
                    _custodyMissingReported = true;
                }
                return;
            }
        }

        Dependency.Complete();
        EntityManager.CompleteAllTrackedJobs();
        var selected = _custodyHeldLease ?? _custodySelectedLease!;
        var row = CaptureCustody(selected, frame);
        if (row.rented && row.purpose == Purpose.GoingHome.ToString()) _custodyHomewardObserved = true;
        row.homewardObserved = _custodyHomewardObserved;
        var evidence = Evidence(row, selected);
        row.blockReason = _custodyHeldLease == null ? CustodyProbePolicy.BlockReason(evidence) : "";
        if (_custodyHeldLease != null) ObserveCustodyRetention(row, frame);
        WriteCustodySnapshot(row);
        if (_custodyHeldLease == null && control.retain && !_custodyRetainAttempted && row.blockReason.Length == 0)
            TryRetainCustody(selected, row, frame);
    }

    private CustodyProbeEvidence Evidence(CustodyProbeObservation row, ProviderLease lease)
    {
        var control = _custodyProbeJournal!.Configuration;
        var lane = row.parked ? EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane : Entity.Null;
        return new CustodyProbeEvidence
        {
            Enabled = control.enabled, Retain = control.retain,
            Selected = control.runId == _custodyRunId && control.targetBike == ProbeJournal.Key(lease.Bike),
            Rented = row.rented, Returning = row.returning, BikeLive = row.bikeExists && !row.deleted,
            Parked = row.parked, ParkingLaneLive = Live(lane), RackParking = ValidReturnParking(lane),
            ParkingCorrection = row.parkingCorrection, PlacementPending = row.placementPending,
            OwnerPaired = row.ownerPaired, AtHome = row.atHome,
            HomewardObserved = _custodyHomewardObserved, NativeHomeTarget = row.nativeHomeTarget,
            ActorInVehicle = row.actorInVehicle, PassengerCountKnown = row.passengers >= 0,
            PassengerCount = row.passengers
        };
    }

    private CustodyProbeObservation CaptureCustody(ProviderLease lease, uint frame)
    {
        var row = new CustodyProbeObservation
        {
            runId = _custodyRunId, frame = frame, leaseId = lease.Id,
            bike = ProbeJournal.Key(lease.Bike), citizen = ProbeJournal.Key(lease.Citizen),
            home = ProbeJournal.Key(lease.Home), custodian = ProbeJournal.Key(_custodyCustodian),
            rented = lease.Rented, returning = lease.Returning, placementPending = lease.PlacementPending,
            enabled = _custodyProbeJournal?.Configuration.enabled ?? false,
            retain = _custodyProbeJournal?.Configuration.retain ?? false,
            held = IsCustodyProbeHeld(lease), homewardObserved = _custodyHomewardObserved,
            continuityBroken = _custodyContinuityBroken, ownerSweepProven = CustodyOwnerSweepProven,
            bikeExists = EntityManager.Exists(lease.Bike)
        };
        var actor = LeaseActor(lease);
        row.actor = ProbeJournal.Key(actor);
        if (Live(actor))
        {
            row.actorInVehicle = EntityManager.HasComponent<CurrentVehicle>(actor);
            if (row.actorInVehicle) row.currentVehicle = ProbeJournal.Key(EntityManager.GetComponentData<CurrentVehicle>(actor).m_Vehicle);
            if (EntityManager.HasComponent<PathOwner>(actor)) row.pathState = EntityManager.GetComponentData<PathOwner>(actor).m_State.ToString();
        }
        if (Live(lease.Citizen))
        {
            if (EntityManager.HasComponent<TravelPurpose>(lease.Citizen))
                row.purpose = EntityManager.GetComponentData<TravelPurpose>(lease.Citizen).m_Purpose.ToString();
            if (EntityManager.HasComponent<CurrentBuilding>(lease.Citizen))
            {
                var building = EntityManager.GetComponentData<CurrentBuilding>(lease.Citizen).m_CurrentBuilding;
                row.currentBuilding = ProbeJournal.Key(building);
                row.atHome = Live(lease.Home) && building == lease.Home;
            }
            if (EntityManager.HasComponent<BicycleOwner>(lease.Citizen))
            {
                row.borrowerBike = ProbeJournal.Key(EntityManager.GetComponentData<BicycleOwner>(lease.Citizen).m_Bicycle);
                row.borrowerOwnerEnabled = EntityManager.IsComponentEnabled<BicycleOwner>(lease.Citizen);
            }
        }
        if (!row.bikeExists) return row;
        row.deleted = EntityManager.HasComponent<Deleted>(lease.Bike);
        row.parked = EntityManager.HasComponent<ParkedCar>(lease.Bike);
        row.parkingCorrection = EntityManager.HasComponent<FixParkingLocation>(lease.Bike);
        if (row.parked) row.parkingLane = ProbeJournal.Key(EntityManager.GetComponentData<ParkedCar>(lease.Bike).m_Lane);
        if (EntityManager.HasBuffer<Passenger>(lease.Bike)) row.passengers = EntityManager.GetBuffer<Passenger>(lease.Bike).Length;
        if (EntityManager.HasComponent<PersonalCar>(lease.Bike))
        {
            var car = EntityManager.GetComponentData<PersonalCar>(lease.Bike);
            row.keeper = ProbeJournal.Key(car.m_Keeper);
            row.personalCarState = car.m_State.ToString();
            row.nativeHomeTarget = (car.m_State & PersonalCarFlags.HomeTarget) != 0;
            row.ownerPaired = car.m_Keeper == lease.Citizen && row.borrowerBike == row.bike;
        }
        if (EntityManager.HasComponent<CarCurrentLane>(lease.Bike))
        {
            var lane = EntityManager.GetComponentData<CarCurrentLane>(lease.Bike);
            row.carLane = ProbeJournal.Key(lane.m_Lane);
            row.carLaneFlags = lane.m_LaneFlags.ToString();
        }
        if (EntityManager.HasComponent<Transform>(lease.Bike))
        {
            var position = EntityManager.GetComponentData<Transform>(lease.Bike).m_Position;
            row.x = position.x; row.y = position.y; row.z = position.z;
        }
        row.custodyIntact = CustodyPairIntact();
        return row;
    }

    private bool CustodyPairIntact() => _custodyRetained && !_custodyLoaded && _custodyHeldLease != null &&
        Live(_custodyHeldLease.Bike) && Live(_custodyCustodian) &&
        EntityManager.HasComponent<PersonalCar>(_custodyHeldLease.Bike) &&
        EntityManager.HasComponent<ParkedCar>(_custodyHeldLease.Bike) &&
        EntityManager.HasComponent<BicycleOwner>(_custodyCustodian) &&
        EntityManager.GetComponentData<PersonalCar>(_custodyHeldLease.Bike).m_Keeper == _custodyCustodian &&
        EntityManager.GetComponentData<BicycleOwner>(_custodyCustodian).m_Bicycle == _custodyHeldLease.Bike;

    private void TryRetainCustody(ProviderLease lease, CustodyProbeObservation row, uint frame)
    {
        _custodyRetainAttempted = true;
        if (!WriteCustodyEvent(row, "custody_handoff_requested", "Selected native home completion passed every custody gate; no route or HomeTarget change requested.")) return;
        var custodian = Entity.Null;
        var held = false;
        try
        {
            custodian = EntityManager.CreateEntity();
            EntityManager.AddComponentData(custodian, new BicycleOwner { m_Bicycle = lease.Bike });
            // Native owner validation reads this pair even when disabled. No Citizen/Household is created.
            EntityManager.SetComponentEnabled<BicycleOwner>(custodian, false);
            if (!TryHoldProviderRental(lease))
            {
                WriteCustodyEvent(row, "custody_hold_rejected", "Fleet accounting refused the hold; borrower and bike ownership remain unchanged.");
                return;
            }
            held = true;
            _custodyHeldLease = lease;
            _custodyCustodian = custodian;
            var car = EntityManager.GetComponentData<PersonalCar>(lease.Bike);
            car.m_Keeper = custodian;
            EntityManager.SetComponentData(lease.Bike, car);
            RestoreProviderBorrower(lease);
            _custodyRetained = true;
            _custodyRetentionFrame = _custodyLastRetentionFrame = frame;
            _custodyContinuityBroken = _custodySweepProven = false;
        }
        catch (Exception error)
        {
            // After accounting accepts, keep its credit held even after a partial mutation.
            // Uncertain ownership is unavailable to collection and never silently restored as source stock.
            WriteCustodyEvent(CaptureCustody(lease, frame), "custody_handoff_failed",
                "No collection may proceed. Hold remains consumed if accepted. " + error.GetType().Name + ": " + error.Message);
        }
        finally
        {
            if (!held && custodian != Entity.Null && EntityManager.Exists(custodian)) EntityManager.DestroyEntity(custodian);
        }
        if (_custodyRetained)
        {
            try { RecordCustodyProviderHold(lease); }
            catch (Exception error) { Mod.Log.Warn("Provider hold evidence write failed after custody was secured: " + error.Message); }
            WriteCustodyEvent(CaptureCustody(lease, frame), "custody_retained",
                "Same native bicycle retained after completed home arrival under a non-citizen custodian; no source or destination credit restored.");
        }
    }

    private void ObserveCustodyRetention(CustodyProbeObservation row, uint frame)
    {
        if (!_custodyRetained || _custodyLoaded) return;
        if (frame != _custodyLastRetentionFrame)
        {
            if (frame < _custodyLastRetentionFrame || frame - _custodyLastRetentionFrame != 1)
                _custodyContinuityBroken = true;
            _custodyLastRetentionFrame = frame;
        }
        if (!row.custodyIntact) _custodyContinuityBroken = true;
        row.continuityBroken = _custodyContinuityBroken;
        row.ownerSweepProven = CustodyOwnerSweepProven;
        if (!_custodySweepProven && !_custodyContinuityBroken && frame > _custodyRetentionFrame &&
            frame - _custodyRetentionFrame > 16384 && row.custodyIntact)
        {
            _custodySweepProven = true;
            row.ownerSweepProven = true;
            WriteCustodyEvent(row, "custody_owner_sweep_survived",
                "Paired native bicycle persisted under continuous per-frame observation beyond one complete 16 x 1024-frame owner-validation cycle.");
        }
    }

    private void WriteCustodySnapshot(CustodyProbeObservation row)
    {
        var signature = string.Join("|", new[]
        {
            row.bikeExists.ToString(), row.deleted.ToString(), row.parked.ToString(), row.parkingLane,
            row.parkingCorrection.ToString(), row.placementPending.ToString(), row.keeper, row.borrowerBike,
            row.borrowerOwnerEnabled.ToString(), row.actor, row.currentVehicle, row.passengers.ToString(),
            row.currentBuilding, row.purpose, row.pathState, row.personalCarState, row.carLane, row.carLaneFlags,
            row.held.ToString(), row.custodyIntact.ToString(), row.continuityBroken.ToString(), row.ownerSweepProven.ToString(), row.blockReason
        });
        var elapsed = row.frame >= _custodySelectionFrame ? row.frame - _custodySelectionFrame : 0;
        var checkpoint = elapsed >= _custodyNextCheckpoint;
        if (signature == _custodyLastSignature && !checkpoint) return;
        if (checkpoint) _custodyNextCheckpoint = elapsed < 1024 ? Math.Max(1u, _custodyNextCheckpoint * 2) : elapsed + 1024;
        _custodyLastSignature = signature;
        WriteCustodyEvent(row, checkpoint ? "custody_checkpoint" : "custody_state",
            row.retain && row.blockReason.Length != 0 ? "Retention is blocked; no custody mutation. Earlier dismount/arrival timing needs evidence when the native gate is absent." : "");
    }

    private bool WriteCustodyEvent(CustodyProbeObservation row, string eventName, string note)
    {
        if (_custodyProbeJournal == null) return false;
        row.eventName = eventName;
        row.note = note;
        try { _custodyProbeJournal.Write(row); return true; }
        catch (Exception error) { Mod.Log.Warn("Custody probe journal write failed: " + error.Message); return false; }
    }

    private bool IsCustodyProbeHeld(ProviderLease lease) => _custodyHeldLease != null &&
        lease.Id == _custodyHeldLease.Id && lease.Bike == _custodyHeldLease.Bike;

    internal bool TryGetCustodyProbePickup(out Entity bike, out Entity custodian)
    {
        bike = custodian = Entity.Null;
        if (!CustodyPairIntact() || _custodyContinuityBroken ||
            EntityManager.HasComponent<FixParkingLocation>(_custodyHeldLease!.Bike)) return false;
        var lane = EntityManager.GetComponentData<ParkedCar>(_custodyHeldLease!.Bike).m_Lane;
        if (!Live(lane) || !EntityManager.HasBuffer<Passenger>(_custodyHeldLease.Bike) ||
            EntityManager.GetBuffer<Passenger>(_custodyHeldLease.Bike).Length != 0) return false;
        bike = _custodyHeldLease.Bike;
        custodian = _custodyCustodian;
        return true;
    }

    // Future collector calls this only after its verified loading transition deleted the parked entity.
    // This method changes no fleet credit; the caller owns cargo and delivery accounting.
    internal bool CompleteCustodyProbeLoading(Entity bike, uint frame)
    {
        if (!_custodyRetained || _custodyLoaded || _custodyHeldLease == null ||
            bike != _custodyHeldLease.Bike || EntityManager.Exists(bike)) return false;
        if (EntityManager.Exists(_custodyCustodian)) EntityManager.DestroyEntity(_custodyCustodian);
        _custodyCustodian = Entity.Null;
        _custodyLoaded = true;
        WriteCustodyEvent(CaptureCustody(_custodyHeldLease, frame), "custody_loading_completed",
            "Collector confirmed loading and native parked-entity removal; finite credit remains held for cargo/delivery accounting.");
        return true;
    }
}