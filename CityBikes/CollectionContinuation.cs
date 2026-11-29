namespace Bikeshareprototype;

public partial class BikeshareProbeSystem
{
    // Keep planning continuations ahead of a previously handled transport failure.
    // Missing vehicles still take recovery priority over planning.
    private bool ResumeTourWork(DistributionTour tour,DistributionTrip trip,DistributionVanSystem transport,uint frame)
    {
        if(DistributionPolicy.MissingCollector(Live(trip.Van),trip.State)){HandleRouteFailure(tour,trip,transport,frame);return true;}
        if(tour.State==0&&tour.PickupPlanning){NextPickup(tour,transport,frame);return true;}
        if(tour.State==1&&tour.DeliveryPending){RouteDelivery(tour,transport,frame);return true;}
        if(trip.State==3){HandleRouteFailure(tour,trip,transport,frame);return true;}
        return false;
    }
    private void NextPickup(DistributionTour t,DistributionVanSystem transport,uint frame)
    {
        if(!_distribution.enabled)CancelUnloaded(t);
        while(t.Index<t.Assets.Count&&(!_providerLeases.TryGetValue(t.Assets[t.Index],out var l)||l.ServiceState!=2||!DistributionPolicy.OwnsClaim(l.Operation,t.Id)))t.Index++;
        if(t.Index<t.Assets.Count&&_distribution.enabled)
        {
            if(t.LocalRound&&!RemainingCollectionFits(t,transport,frame,out var pending))
            {
                if(pending){t.PickupPlanning=true;t.RetryAt=frame+128;return;}
                t.PickupPlanning=false;t.PickupFailures++;CancelUnloaded(t);t.State=1;
                ServiceEvent("collection_budget_exhausted",t,null,"Remaining pickups no longer fit the saved area or trip budget; delivering surviving cargo");
                RouteDelivery(t,transport,frame);return;
            }
            t.PickupPlanning=false;
            var target = PickupTarget(_providerLeases[t.Assets[t.Index]]);
            var trip = transport.Get(t.Id);
            if (trip != null && transport.AtPickup(trip, target)) return;
            if(!transport.Route(t.Id,target))t.RetryAt=frame+512;
        }
        else
        {
            // Top-up estimates may outlive the failed route that led here. Keep
            // ownership of the next update until planning chooses pickup or delivery.
            t.PickupPlanning=true;
            if(TryRoundTopUp(t,transport,frame))
            {
                if(t.Index<t.Assets.Count)NextPickup(t,transport,frame);
                return;
            }
            t.PickupPlanning=false;t.State=1;RouteDelivery(t,transport,frame);
        }
    }
}
