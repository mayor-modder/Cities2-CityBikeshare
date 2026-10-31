import importlib.util
import unittest
from pathlib import Path

MODULE = Path(__file__).resolve().parents[1] / "BikesharePrototype/verify_distribution.py"
spec = importlib.util.spec_from_file_location("distribution_verifier", MODULE)
verifier = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verifier)

def row(name, **values):
    result = dict(session="session", eventName=name, tour="tour", asset="asset", loan="loan",
                  van="1:1", source="source", destination="destination", frame=10,
                  fleet=4,stored=3,offered=0,rented=0,idle=0,held=0,cargo=1,cleanup=0,
                  distance=100.0,endpointDistance=1.0,pathEnd=True,bikeExists=False,
                  sourceFleet=3,sourceStored=2,destinationFleet=1,destinationStored=1,
                  stationStock=False,vanX=0,vanY=0,vanZ=0,recoveryX=0,recoveryY=0,recoveryZ=0,pickupDistance=0)
    result.update(values)
    return result

def delivered_trace():
    return [
        row("loading_started",bikeExists=True,held=1,cargo=0),
        row("bike_loaded"),
        row("delivery_ready"),
        row("bike_delivered",sourceFleet=2,destinationFleet=2,destinationStored=2,stored=4,cargo=0),
        row("tour_completed",asset="",stored=4,cargo=0),
    ]

class DistributionEvidenceTests(unittest.TestCase):
    def test_loading_rejects_highway_or_unproved_walk_access(self):
        for override in ({"loadingAccessValid":False},{"loadingHighway":True},{"loadingWalk":201},{"loadingRoad":"0:0"}):
            trace=delivered_trace()
            trace[0].update(loadingAccessChecked=True,loadingAccessValid=True,loadingHighway=False,loadingWalk=50,loadingRoad="9:1",loadingLane="10:1")
            trace[0].update(override)
            self.assertFalse(verifier.verify(trace)["passed"])

    def test_connected_local_walk_loading_passes(self):
        trace=delivered_trace()
        trace[0].update(loadingAccessChecked=True,loadingAccessValid=True,loadingHighway=False,loadingWalk=120,loadingRoad="9:1",loadingLane="10:1")
        self.assertTrue(verifier.verify(trace)["passed"])

    def test_observed_native_loading_and_atomic_delivery_pass(self):
        result=verifier.verify(delivered_trace())
        self.assertTrue(result["passed"],result["errors"])
        self.assertEqual(result["delivered"],1)

    def test_native_loss_requires_earlier_marker_and_actual_arrival(self):
        rows=delivered_trace()[1:]
        rows[0].update(nativeRecovery=True,target="marker",recoveryMarker="marker")
        self.assertFalse(verifier.verify(rows)["passed"])
        rows.insert(0,row("bike_stranded",tour="",van="0:0",nativeRecovery=True,recoveryMarker="marker",assetState=6,held=1,cargo=0))
        self.assertTrue(verifier.verify(rows)["passed"])
        rows[1]["target"]="different marker"
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_matching_recovery_identity_cannot_bypass_proximity(self):
        rows=delivered_trace()[1:]
        rows[0].update(nativeRecovery=True,target="marker",pickupTarget="marker",vanX=100,pickupDistance=100)
        rows.insert(0,row("bike_stranded",tour="",van="0:0",nativeRecovery=True,recoveryMarker="marker",assetState=6,held=1,cargo=0))
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_matching_recovery_identity_requires_recorded_geometry(self):
        rows=delivered_trace()[1:]
        rows[0].update(nativeRecovery=True,target="marker")
        del rows[0]['vanX']
        rows.insert(0,row("bike_stranded",tour="",van="0:0",nativeRecovery=True,recoveryMarker="marker",assetState=6,held=1,cargo=0))
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_direct_recovery_distance_must_match_recorded_position(self):
        rows=delivered_trace()[1:]
        rows[0].update(nativeRecovery=True,target="marker",vanX=12,pickupDistance=1)
        rows.insert(0,row("bike_stranded",tour="",van="0:0",nativeRecovery=True,recoveryMarker="marker",assetState=6,held=1,cargo=0))
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_native_loss_does_not_authorize_teleport_loading(self):
        rows=delivered_trace()[1:]
        rows[0].update(nativeRecovery=True,target="marker",recoveryMarker="marker",pathEnd=False)
        rows.insert(0,row("bike_stranded",tour="",van="0:0",nativeRecovery=True,recoveryMarker="marker",assetState=6,held=1,cargo=0))
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_clustered_native_recovery_requires_recorded_geometry(self):
        rows=delivered_trace()[1:]
        rows[0].update(nativeRecovery=True,target="previous nearby marker",recoveryMarker="marker",pickupTarget="marker",vanX=12,vanY=0,vanZ=0,pickupDistance=12)
        rows.insert(0,row("bike_stranded",tour="",van="0:0",nativeRecovery=True,recoveryMarker="marker",assetState=6,held=1,cargo=0,recoveryX=0,recoveryY=0,recoveryZ=0))
        self.assertTrue(verifier.verify(rows)["passed"])
        rows[1]["vanX"]=100
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_all_deliveries_need_some_nontrivial_native_travel(self):
        rows=delivered_trace()
        for r in rows:r["distance"]=0
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_restored_recovery_requires_saved_marker_custody(self):
        rows=delivered_trace()[1:]
        rows[0].update(nativeRecovery=True,target="remapped marker",recoveryMarker="remapped marker")
        snapshot=dict(session="session",assets=[dict(asset="asset",loan="loan",nativeRecovery=True,state=6,inventoryState=4,recoveryKnown=True,recoveryMarker=True,custodian="remapped marker",exists=False,recoveryX=0,recoveryY=0,recoveryZ=0)])
        self.assertTrue(verifier.verify(rows,restored=snapshot)["passed"])
        snapshot['assets'][0]['inventoryState']=5
        self.assertFalse(verifier.verify(rows,restored=snapshot)["passed"])

    def test_unfinished_tour_cannot_supply_completed_travel_evidence(self):
        rows=delivered_trace()
        for r in rows:r['distance']=0
        rows += [row('loading_started',asset='pending',tour='unfinished',bikeExists=True,held=1,cargo=0),row('bike_loaded',asset='pending',tour='unfinished'),row('delivery_ready',asset='pending',tour='unfinished',distance=100)]
        self.assertFalse(verifier.verify(rows)['passed'])

    def test_completed_tour_cannot_leave_loaded_cargo_undelivered(self):
        rows=delivered_trace()[:3]+[row('tour_completed',asset='')]
        self.assertFalse(verifier.verify(rows)['passed'])

    def test_unfinished_manifest_cannot_prove_bulk_delivery(self):
        rows=delivered_trace()+[row('bike_loaded',asset='pending1',tour='unfinished',stationStock=True),row('bike_loaded',asset='pending2',tour='unfinished',stationStock=True,stored=2,cargo=2)]
        self.assertFalse(verifier.verify(rows,minimum_bulk=2)['passed'])

    def test_other_tour_cannot_confirm_a_loading_intent(self):
        rows=delivered_trace()
        rows[0]['tour']='actual collector'
        self.assertFalse(verifier.verify(rows)['passed'])

    def test_deferred_removal_can_confirm_an_earlier_physical_load(self):
        rows=delivered_trace()
        rows[1].update(pathEnd=False,endpointDistance=-1)
        self.assertTrue(verifier.verify(rows)['passed'])
        rows[0]['pathEnd']=False
        self.assertFalse(verifier.verify(rows)['passed'])

    def test_deferred_removal_cannot_switch_collecting_van(self):
        rows=delivered_trace()
        rows[1].update(pathEnd=False,endpointDistance=-1,van='different van')
        self.assertFalse(verifier.verify(rows)['passed'])

    def test_duplicate_delivery_is_rejected(self):
        rows=delivered_trace()
        rows.append(rows[3].copy())
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_native_bike_must_disappear_before_cargo(self):
        rows=delivered_trace()
        rows[1]["bikeExists"]=True
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_delivery_requires_physical_arrival(self):
        rows=delivered_trace()
        rows[2]["pathEnd"]=False
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_destination_credit_delta_is_checked(self):
        rows=delivered_trace()
        rows[3]["destinationStored"]=3
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_network_credit_cannot_be_minted(self):
        rows=delivered_trace()
        rows[3]["fleet"]=5
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_wrong_van_cannot_deliver_manifest(self):
        rows=delivered_trace()
        rows[3]["van"]="2:1"
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_failed_route_keeps_cargo_unavailable(self):
        rows=delivered_trace()[:2]+[row("route_failed")]
        result=verifier.verify(rows,required_completed=0)
        self.assertTrue(result["passed"],result["errors"])
        self.assertEqual(result["pendingCargo"],1)
        self.assertEqual(result["delivered"],0)

    def test_station_stock_needs_no_native_bike_deletion(self):
        rows=delivered_trace()[1:]
        rows[0]["stationStock"]=True
        result=verifier.verify(rows)
        self.assertTrue(result["passed"],result["errors"])

    def test_funding_must_be_explicit(self):
        rows=delivered_trace()
        rows.append(row("unexpected",fleet=5,stored=5,cargo=0))
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_replacement_cannot_deliver_before_cargo_rendezvous(self):
        rows=delivered_trace()
        rows.insert(2,row("recovery_dispatched",van="2:1"))
        for event in rows[3:]: event["van"]="2:1"
        self.assertFalse(verifier.verify(rows)["passed"])

    def test_verified_recovery_authorizes_replacement_delivery(self):
        rows=delivered_trace()
        rows[2:2]=[row("recovery_dispatched",van="2:1"),row("cargo_recovered",van="2:1")]
        for event in rows[4:]: event["van"]="2:1"
        result=verifier.verify(rows)
        self.assertTrue(result["passed"],result["errors"])

    def test_pre_spawn_recovery_dispatch_can_bind_at_native_arrival(self):
        rows=delivered_trace()
        rows[2:2]=[row("recovery_dispatched",van="0:0",target="recovery"),row("cargo_recovered",van="2:1",target="recovery")]
        for event in rows[4:]: event["van"]="2:1"
        result=verifier.verify(rows)
        self.assertTrue(result["passed"],result["errors"])

    def test_replacement_must_reach_the_dispatched_recovery_target(self):
        rows=delivered_trace()
        rows[2:2]=[row("recovery_dispatched",van="0:0",target="recovery"),row("cargo_recovered",van="2:1",target="somewhere-else")]
        for event in rows[4:]: event["van"]="2:1"
        self.assertFalse(verifier.verify(rows)["passed"])

class RefundEvidenceTests(unittest.TestCase):
    def test_remote_reoffer_cannot_refund_even_without_new_pickup(self):
        result=verifier.verify_refunds([dict(eventName="returned_offer",loan="remote")],
            [dict(eventName="provider_released",caseId="remote")])
        self.assertFalse(result["passed"])
    def test_restored_remote_reoffer_cannot_refund(self):
        result=verifier.verify_refunds([], [dict(eventName="provider_released",caseId="remote")],
            dict(assets=[dict(loan="remote",reusedFrom="old",state=0,inventoryState=0)]))
        self.assertFalse(result["passed"])
    def test_ridden_refund_rejected_and_unused_source_offer_allowed(self):
        self.assertFalse(verifier.verify_refunds([], [dict(eventName="provider_pickup",caseId="ridden"),
            dict(eventName="provider_released",caseId="ridden")])["passed"])
        self.assertTrue(verifier.verify_refunds([], [dict(eventName="provider_released",caseId="unused")])["passed"])

class MissingReconciliationEvidenceTests(unittest.TestCase):
    def trace(self):
        return [row("bike_missing_ready",van="0:0",assetState=6,source="same",destination="same",sourceFleet=4,destinationFleet=4,sourceStored=3,destinationStored=3,stored=3,held=1,cargo=0),
                row("bike_missing_reconciled",van="0:0",assetState=6,source="same",destination="same",sourceFleet=4,destinationFleet=4,sourceStored=4,destinationStored=4,stored=4,held=0,cargo=0)]
    def test_confirmed_missing_credit_can_reconcile_without_van(self):
        self.assertTrue(verifier.verify(self.trace(),0)["passed"])
    def test_live_bike_cannot_receive_automatic_credit(self):
        rows=self.trace();rows[0]["bikeExists"]=True
        self.assertFalse(verifier.verify(rows,0)["passed"])
    def test_duplicate_missing_credit_rejected(self):
        rows=self.trace();rows.append(rows[-1].copy())
        self.assertFalse(verifier.verify(rows,0)["passed"])
    def test_durable_loading_intent_cannot_reconcile(self):
        rows=self.trace();rows[0]["assetState"]=3
        self.assertFalse(verifier.verify(rows,0)["passed"])
