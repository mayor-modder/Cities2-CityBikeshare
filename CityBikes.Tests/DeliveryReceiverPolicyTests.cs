using System;
using System.Linq;
using Bikeshareprototype;

internal static class DeliveryReceiverPolicyTests
{
    public static void Run(Action<bool,string> check)
    {
        var original=new DeliveryReceiverCandidate("empty-station",16,600,500,0);
        var donor=new DeliveryReceiverCandidate("donor",8,0,0,.9f,true);
        var nearerFull=new DeliveryReceiverCandidate("nearby-full",8,10,0,.9f);
        var choice=DeliveryReceiverPolicy.Choose(new[]{donor,nearerFull,original},"empty-station",8,400,2500,1500,true);
        check(choice.Receiver=="empty-station"&&!choice.Pending&&!choice.Wider,"Keep the feasible reserved shortage receiver instead of undoing donor collection at zero distance");
        var pending=new DeliveryReceiverCandidate("empty-station",16,float.NaN,500,0);
        choice=DeliveryReceiverPolicy.Choose(new[]{donor,nearerFull,pending},"empty-station",8,400,2500,1500,true);
        check(choice.Pending&&choice.Receiver==null,"Pending route costs cannot redirect an assigned refill back to a convenient station");
        var filling=new DeliveryReceiverCandidate("empty-station",4,600,500,0);
        choice=DeliveryReceiverPolicy.Choose(new[]{donor,filling,nearerFull},"empty-station",8,400,2500,1500,true);
        check(choice.Receiver=="nearby-full","A receiver filling during travel permits another whole-load receiver");
        choice=DeliveryReceiverPolicy.Choose(new[]{donor},"missing",8,400,2500,1500,true);
        check(choice.Receiver==null&&!choice.Pending,"Donor-only capacity retains cargo rather than recording a pointless redistribution");
        var unreachable=new DeliveryReceiverCandidate("empty-station",16,float.PositiveInfinity,500,0);
        var alternative=new DeliveryReceiverCandidate("alternative",8,300,300,.1f);
        choice=DeliveryReceiverPolicy.Choose(new[]{unreachable,alternative,donor},"empty-station",8,400,2500,1500,true);
        check(choice.Receiver=="alternative"&&!choice.Wider,"An unreachable assigned station permits a reachable local whole-load fallback");
        choice=DeliveryReceiverPolicy.Choose(new[]{original},"empty-station",8,2000,2500,1500,true,true);
        check(choice.Receiver=="empty-station"&&choice.Wider,"Wider delivery remains bounded when the normal complete-trip budget is exhausted");
        var tooFar=new DeliveryReceiverCandidate("far",8,1501,0,0);
        choice=DeliveryReceiverPolicy.Choose(new[]{tooFar},"missing",8,2000,2500,1500,true,true);
        check(choice.Receiver==null&&!choice.Pending,"Fallback never exceeds its directed delivery reach");
        var genuineReturn=new DeliveryReceiverCandidate("home-station",8,0,0,.8f);
        choice=DeliveryReceiverPolicy.Choose(new[]{genuineReturn},"home-station",8,200,2500,1500,true);
        check(choice.Receiver=="home-station","A physically returned rental may legitimately return to its home account; only donor stock is excluded");
        var tour=new DistributionTour{LocalRound=true,TripBudget=2500,FallbackDistance=1500};
        DeliveryReceiverChoice ChoosePage(DeliveryReceiverCandidate[] candidates, int count, uint frame)
        {
            tour.DeliveryReceivers.Batch(() => Enumerable.Range(0, count).Select(i => i.ToString()));
            return DeliveryReceiverPolicy.ChoosePage(tour, candidates, 8, 2000, frame);
        }
        var firstPage=new[]{original}; // 600 m to unload plus 500 m back exceeds the 500 m remaining budget.
        tour.DestinationEpoch=pending.Id;
        choice=ChoosePage(new[]{pending,nearerFull},2,10);
        check(choice.Pending&&choice.Receiver==null,"Allow time for the assigned route estimate");
        choice=ChoosePage(new[]{pending,nearerFull},2,8202);
        check(choice.Receiver==nearerFull.Id&&!choice.Wider,"At timeout a confirmed alternative on the same page can take the load");
        choice=ChoosePage(firstPage,17,100);
        check(choice.Pending && !tour.SearchingWiderDelivery,"Check later normal pages before choosing a wider route");
        choice=ChoosePage(new[]{nearerFull},17,228);
        check(choice.Receiver=="nearby-full" && !choice.Wider,"A normal route on page two outranks page one's wider route");
        ChoosePage(firstPage,17,356);
        choice=ChoosePage(new[]{unreachable},17,484);
        check(choice.Pending && tour.SearchingWiderDelivery,"Exhaust all normal pages before starting the fallback pass");
        choice=ChoosePage(firstPage,17,612);
        check(choice.Receiver=="empty-station" && choice.Wider && !tour.SearchingWiderDelivery,"Recheck the wider receiver and reset the search on success");

        var eligible = Enumerable.Range(1, 18).Select(i => $"station-{i}").ToList();
        var pinned = new CandidateSweep<string>();
        check(pinned.Batch(() => eligible).Count() == 16 && pinned.AfterAttempt(false, 0),
            "The first receiver page leaves two stations to examine");
        eligible.RemoveAt(0);
        check(pinned.Batch(() => eligible).SequenceEqual(new[] { "station-17", "station-18" }),
            "A filled station cannot move an untested receiver behind the cursor");
        check(!pinned.AfterAttempt(false, 128) && pinned.Batch(() => eligible).First() == "station-2",
            "The next receiver sweep ranks the current eligible stations afresh");

        check(!DistributionPolicy.UsesCollectorSlot(-1,false)&&!DistributionPolicy.UsesCollectorSlot(3,false),"Stranded manifests and failed pre-spawn recoveries consume no vehicle slots");
        check(DistributionPolicy.UsesCollectorSlot(0,false),"A queued pre-spawn collector reserves a slot before its native vehicle exists");
        check(DistributionPolicy.UsesCollectorSlot(1,true)&&DistributionPolicy.UsesCollectorSlot(2,true)&&DistributionPolicy.UsesCollectorSlot(3,true),"Live driving, arrived and failed vehicles all occupy a slot");
        check(!DistributionPolicy.UsesCollectorSlot(4,true),"A deleting collector releases its slot");
    }
}
