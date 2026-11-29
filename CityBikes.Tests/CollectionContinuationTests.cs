using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;

namespace Bikeshareprototype;

// Link the production continuation and dispatch methods. Native movement, path
// estimates and physical transfers are boundary doubles, never run in the harness.
public partial class BikeshareProbeSystem
{
    private readonly Dictionary<string,ProviderLease> _providerLeases=new();
    private Func<DistributionTour,uint,bool> _testTopUp=(_,_)=>false;
    private int _testFailureCalls,_testDeliveries,_testRecoveryCalls,_testPlanningCalls;
    private static bool Live(Entity entity)=>entity.Index!=0;
    private static Entity PickupTarget(ProviderLease lease)=>lease.Target;
    private static bool RemainingCollectionFits(DistributionTour tour,DistributionVanSystem transport,uint frame,out bool pending)
    {pending=false;return true;}
    private bool TryRoundTopUp(DistributionTour tour,DistributionVanSystem transport,uint frame)
    {
        _testPlanningCalls++;
        return _distribution.enabled&&_testTopUp(tour,frame);
    }
    private void CancelUnloaded(DistributionTour tour)
    {foreach(var lease in _providerLeases.Values.Where(l=>l.Operation==tour.Id&&l.ServiceState==2))lease.ServiceState=1;}
    private void RouteDelivery(DistributionTour tour,DistributionVanSystem transport,uint frame)=>_testDeliveries++;
    private static void ServiceEvent(string name,DistributionTour tour,ProviderLease? lease,string reason){}
    private void HandleRouteFailure(DistributionTour tour,DistributionTrip trip,DistributionVanSystem transport,uint frame)
    {
        _testFailureCalls++;
        if(!Live(trip.Van)){_testRecoveryCalls++;tour.State=3;return;}
        // Model the observed last-stop failure: release the uncollected claim,
        // retain seven loaded bikes, then execute the real continuation.
        CancelUnloaded(tour);tour.PickupFailures++;tour.Index=tour.Assets.Count;
        NextPickup(tour,transport,frame);
    }
    private static (BikeshareProbeSystem Service,DistributionTour Tour,DistributionVanSystem Transport) FailedLastPickup()
    {
        var service=new BikeshareProbeSystem();
        var tour=new DistributionTour{Id="tour",State=0,Index=7,Capacity=8,LocalRound=true,Locality=750,TripBudget=2500,FallbackDistance=1500,BatchTarget=8,WaitThreshold=5};
        for(var i=0;i<8;i++)
        {
            var id="bike-"+i;tour.Assets.Add(id);
            service._providerLeases[id]=new ProviderLease{Operation=tour.Id,ServiceState=i<7?4:2,Target=new Entity{Index=100+i}};
        }
        return (service,tour,new DistributionVanSystem{Trip=new DistributionTrip{State=3,Van=new Entity{Index=1}}});
    }
    public static void TestPickupContinuation(Action<bool,string> check)
    {
        var ranked = new List<string>{"original","nearby","pending","reachable"};
        var attempts = new List<string>();
        var recoveryTour = new DistributionTour();
        RecoveryDepotResult CanPrepare(string depot)
        {
            attempts.Add(depot);
            return depot == "reachable" ? RecoveryDepotResult.Ready : RecoveryDepotResult.Unavailable;
        }
        check(CargoDepotPolicy.FindRecoveryDepot(ranked,recoveryTour,0,id=>id,CanPrepare)==null && attempts.SequenceEqual(ranked.Take(3)),
            "Limit each stranded cargo retry to three depots");
        attempts.Clear();
        check(CargoDepotPolicy.FindRecoveryDepot(ranked,recoveryTour,512,id=>id,CanPrepare)=="reachable" && attempts.SequenceEqual(ranked.Skip(3)),
            "A viable fourth depot can recover the stranded load on the next retry");
        attempts.Clear();
        check(CargoDepotPolicy.FindRecoveryDepot(new List<string>(),recoveryTour,1024,id=>id,CanPrepare)==null && attempts.Count==0,
            "No free depots leave cargo waiting");
        var cityDepots=Enumerable.Range(0,102).Select(i=>"station-"+i).ToList();
        recoveryTour=new DistributionTour();
        var outbound=cityDepots[0];
        check(CargoDepotPolicy.FindRecoveryDepot(cityDepots,recoveryTour,0,id=>id,_=>RecoveryDepotResult.Pending)==null,
            "Queue the outbound recovery estimate in a city with 102 eligible stations");
        cityDepots.Reverse();
        attempts.Clear();
        var next=CargoDepotPolicy.FindRecoveryDepot(cityDepots,recoveryTour,512,id=>id,id=>{
            attempts.Add(id);return RecoveryDepotResult.Pending;
        });
        check(next==null && attempts.SequenceEqual(new[]{outbound}),"Poll the same depot even if its rank changes and the receiver leg is still pending");
        next=CargoDepotPolicy.FindRecoveryDepot(cityDepots,recoveryTour,1024,id=>id,_=>RecoveryDepotResult.Ready);
        check(next==outbound,"Consume the completed receiver estimate within the cache lifetime");

        var shortList=new List<string>{"stalled","reachable"};
        recoveryTour=new DistributionTour();
        RecoveryDepotResult Stalled(string id)=>id=="stalled"?RecoveryDepotResult.Pending:RecoveryDepotResult.Ready;
        CargoDepotPolicy.FindRecoveryDepot(shortList,recoveryTour,0,id=>id,Stalled);
        check(CargoDepotPolicy.FindRecoveryDepot(shortList,recoveryTour,CargoDepotPolicy.RouteEstimateLifetime,id=>id,Stalled)=="reachable",
            "A permanently pending depot eventually yields to the next feasible depot");
        recoveryTour=new DistributionTour();
        CargoDepotPolicy.FindRecoveryDepot(shortList,recoveryTour,0,id=>id,Stalled);
        shortList.Remove("stalled");
        check(CargoDepotPolicy.FindRecoveryDepot(shortList,recoveryTour,512,id=>id,Stalled)=="reachable",
            "A depot removed while its estimate is pending does not block a replacement");
        var duplicateService=new BikeshareProbeSystem();
        var duplicateTour=new DistributionTour{Id="saved",State=1,Capacity=8};
        duplicateTour.Assets.AddRange(new[]{"one","two","one","two","not-cargo","foreign"});
        duplicateService._providerLeases["one"]=new ProviderLease{Operation="saved",ServiceState=4};
        duplicateService._providerLeases["two"]=new ProviderLease{Operation="saved",ServiceState=4};
        duplicateService._providerLeases["not-cargo"]=new ProviderLease{Operation="saved",ServiceState=2};
        duplicateService._providerLeases["foreign"]=new ProviderLease{Operation="other",ServiceState=4};
        check(duplicateService.Cargo(duplicateTour).Count==2,"A saved manifest with repeated IDs counts each owned physical cargo credit once");
        duplicateTour.State=2;
        var depotPosition=new Unity.Mathematics.float3{x=-2200,y=414,z=-3400};
        check(!CargoDepotPolicy.TryStage(duplicateTour,100,2,false,true,depotPosition)&&duplicateTour.State==2,
            "A loaded depot return cannot be staged before physical arrival");
        check(!CargoDepotPolicy.TryStage(duplicateTour,100,2,true,false,depotPosition)&&!duplicateTour.RecoveryPositionKnown,
            "Unknown physical location cannot become staged cargo");
        check(CargoDepotPolicy.TryStage(duplicateTour,100,2,true,true,depotPosition),
            "A loaded vehicle arriving at its depot can stage its existing cargo");
        check(duplicateTour.State==3&&duplicateTour.RecoveryPositionKnown&&duplicateTour.RecoveryPosition.x==depotPosition.x&&duplicateService.Cargo(duplicateTour).Count==2,
            "Depot staging preserves the same two cargo credits at the verified location");
        check(!CargoDepotPolicy.TryStage(duplicateTour,200,2,true,true,depotPosition)&&duplicateTour.RetryAt==4196,
            "An already staged manifest cannot stage twice or reset its custody timestamp");
        check(!CargoDepotPolicy.CanForgetReturn(2,2)&&CargoDepotPolicy.CanForgetReturn(2,0),
            "A missing depot-return trip can complete only when no cargo remains");
        duplicateService._tours.Add(duplicateTour.Id,duplicateTour);
        var depotWire=new SaveWire();duplicateService.SerializeDistribution(depotWire);
        var depotReload=new BikeshareProbeSystem();depotReload.DeserializeDistribution(depotWire,7);
        var savedDepot=depotReload._tours[duplicateTour.Id];
        check(savedDepot.State==3&&savedDepot.RecoveryPositionKnown&&savedDepot.RecoveryPosition.z==depotPosition.z&&savedDepot.Assets.Count==6,
            "Existing save schema preserves staged cargo custody and its exact manifest");
        var (service,tour,transport)=FailedLastPickup();
        service._testTopUp=(t,frame)=>{t.RetryAt=frame+128;return true;};
        // Reproduce the recorded 128-frame polling cadence while the old trip's
        // failure remains latched and replacement road estimates are pending.
        for(uint frame=48279200;frame<48279200+2048;frame+=128)
            service.ResumeTourWork(tour,transport.Trip,transport,frame);
        check(service._testFailureCalls==1&&tour.PickupFailures==1,"One failed pickup is handled once while replacement planning waits across 16 polls");
        check(tour.PickupPlanning&&service._testPlanningCalls==16&&tour.Index==8,"Pending replacement planning resumes without replaying or advancing the failed stop");
        check(service._providerLeases.Values.Count(l=>l.ServiceState==4)==7&&service._testDeliveries==0,"Pending replacement planning retains exactly seven loaded bikes");
        service._testTopUp=(_,_)=>false;
        service.ResumeTourWork(tour,transport.Trip,transport,48279200+2048);
        check(tour.State==1&&!tour.PickupPlanning&&service._testDeliveries==1&&service._testFailureCalls==1,"No replacement or planning timeout proceeds to delivery once and clears planning state");

        (service,tour,transport)=FailedLastPickup();
        service._testTopUp=(t,frame)=>{t.RetryAt=frame+128;return true;};
        service.ResumeTourWork(tour,transport.Trip,transport,1000);
        service._testTopUp=(t,_)=>
        {
            t.Assets.Add("replacement");
            service._providerLeases["replacement"]=new ProviderLease{Operation=t.Id,ServiceState=2,Target=new Entity{Index=200}};
            return true;
        };
        service.ResumeTourWork(tour,transport.Trip,transport,1128);
        check(transport.Routes==1&&transport.Target.Index==200&&!tour.PickupPlanning&&service._testFailureCalls==1,"A ready local replacement routes once without replaying the old failure");
        check(service._providerLeases.Values.Count(l=>l.ServiceState==4)==7&&tour.Index==8,"Routing a replacement preserves loaded cargo and the correct manifest cursor");

        (service,tour,transport)=FailedLastPickup();
        service._testTopUp=(t,frame)=>{t.RetryAt=frame+128;return true;};
        service.ResumeTourWork(tour,transport.Trip,transport,1000);
        service._distribution.enabled=false;
        service.ResumeTourWork(tour,transport.Trip,transport,1128);
        check(tour.State==1&&!tour.PickupPlanning&&service._testDeliveries==1&&service._providerLeases.Values.Count(l=>l.ServiceState==4)==7,"Disabling collection during planning delivers existing cargo without another pickup failure");

        (service,tour,transport)=FailedLastPickup();
        service._testTopUp=(t,frame)=>{t.RetryAt=frame+128;return true;};
        service.ResumeTourWork(tour,transport.Trip,transport,1000);
        transport.Trip.Van=default;transport.Trip.State=2;
        service.ResumeTourWork(tour,transport.Trip,transport,1128);
        check(service._testRecoveryCalls==1&&service._testPlanningCalls==1&&tour.State==3,"A van lost during replacement planning still enters cargo recovery first");

        (service,tour,transport)=FailedLastPickup();
        service._testTopUp=(t,frame)=>{t.RetryAt=frame+128;return true;};
        service.ResumeTourWork(tour,transport.Trip,transport,1000);
        service._tours.Add(tour.Id,tour);
        var wire=new SaveWire();service.SerializeDistribution(wire);
        var restored=new BikeshareProbeSystem();restored.DeserializeDistribution(wire,7);
        foreach(var pair in service._providerLeases)restored._providerLeases.Add(pair.Key,pair.Value);
        var resumed=restored._tours[tour.Id];
        restored.ResumeTourWork(resumed,transport.Trip,transport,1128);
        check(resumed.State==1&&!resumed.PickupPlanning&&restored._testFailureCalls==0&&restored._testDeliveries==1,
            "Save and reload during replacement planning resumes delivery without replaying the saved route failure");
        check(restored._providerLeases.Values.Count(l=>l.ServiceState==4)==7,"Planning reload keeps the same seven loaded claims");

        (service,tour,transport)=FailedLastPickup();
        tour.LocalRound=false;tour.ExtraBatches=2;
        service.ResumeTourWork(tour,transport.Trip,transport,1000);
        check(tour.State==1&&!tour.PickupPlanning,"A draining legacy manifest does not remain in pickup planning");
    }
}

internal sealed class ProviderLease
{
    public int ServiceState;
    public string Operation="";
    public Entity Target;
}
internal sealed class DistributionTrip
{
    public Entity Van;
    public int State;
}
public sealed class DistributionVanSystem
{
    internal DistributionTrip Trip=new();
    internal int Routes;
    internal Entity Target;
    internal DistributionTrip? Get(string id)=>Trip;
    internal bool AtPickup(DistributionTrip trip,Entity target)=>false;
    internal bool Route(string id,Entity target){Routes++;Target=target;Trip.State=1;return true;}
}
