using System;
using System.Linq;
using Bikeshareprototype;

internal static class DistributionSequenceTests
{
    public static void Run(Action<bool,string> check)
    {
        check(DistributionPolicy.FailureAction(true, 0, false, false) == DistributionFailureAction.AwaitLoading, "Deleted but existing native bike retains its loading tour");
        check(DistributionPolicy.FailureAction(false, 1, true, true) == DistributionFailureAction.RetryRecovery, "Live replacement van failure must retry cargo rendezvous");
        check(DistributionPolicy.FailureAction(false, 1, false, true) == DistributionFailureAction.RecoverCargo, "Lost replacement preserves stranded cargo location");
        check(DistributionPolicy.FailureAction(false, 1, true, false) == DistributionFailureAction.RerouteDelivery, "Loaded van may reroute delivery");
        check(DistributionPolicy.FailureAction(false, 0, false, false) == DistributionFailureAction.RetireEmpty, "Empty failed tour may retire");
        check(DistributionPolicy.EmptyFailureReceiverCooldown(0)==0,"An unreachable collection point must not cool down its empty receiving station");
        check(DistributionPolicy.EmptyFailureReceiverCooldown(1)>0,"A delivery endpoint failure still backs off that receiver");
        check(!DistributionPolicy.CanServeOtherStation(false,true,0,0,18),"Empty depot reserves its vehicles for its own shortage");
        check(DistributionPolicy.CanServeOtherStation(true,true,0,0,18),"Empty depot can collect for itself");
        check(DistributionPolicy.CanServeOtherStation(false,false,20,0,18),"Healthy depot can help another station");
        check(DistributionPolicy.CanServeOtherStation(false,true,0,18,18),"Committed incoming supply covers local target");
        check(!DistributionPolicy.CanServeOtherStation(false,true,0,8,18),"Partial incoming supply does not waive local shortage priority");
        check(!DistributionPolicy.CanServeOtherStation(false,true,0,0,18),"Temporary rack congestion must not waive own-station shortage priority");
        check(!DistributionPolicy.FailureInvalidatesReceiver(0),"Failed pickup must not invalidate an unrelated receiving station");
        check(DistributionPolicy.FailureInvalidatesReceiver(1),"Failed delivery must invalidate the actual receiver");
        var work=new[]{(Name:"pickup",State:0,Cargo:false),(Name:"delivery",State:1,Cargo:true),(Name:"recovery",State:3,Cargo:true)};
        var ordered=work.OrderBy(t=>DistributionPolicy.TourWorkPriority(t.State,t.Cargo)).ToArray();
        check(ordered[0].Name=="delivery"&&ordered[1].Name=="recovery","Loaded delivery/recovery gets route-estimate budget before pickup planning");
        check(DistributionPolicy.TourWorkPriority(0,true)<DistributionPolicy.TourWorkPriority(0,false),"A partly loaded collection outranks an empty pickup round");
        var random = new Random(45931);
        var book = new ProviderFleetBook();
        for (var n=0;n<5;n++) book.Open("sequence-"+n,7);
        for (var n=0;n<5000;n++)
        {
            var fleets=book.Fleets.ToArray();
            var fleet=fleets[random.Next(fleets.Length)];
            var entries=fleet.Inventory.Snapshot().Entries;
            var entry=entries.Count==0?null:entries[random.Next(entries.Count)];
            switch(random.Next(9))
            {
                case 0: book.TryReserve(fleet,"customer-"+random.Next(20),out _);break;
                case 1: if(entry!=null)fleet.Inventory.MarkRented(entry.Token);break;
                case 2: if(entry!=null)book.MarkHeld(fleet,entry.Token);break;
                case 3: if(entry!=null)book.MarkIdle(fleet,entry.Token);break;
                case 4: if(entry!=null)book.MarkCargo(fleet,entry.Token);break;
                case 5: if(entry!=null)book.Deliver(fleet,entry.Token,fleets[random.Next(fleets.Length)]);break;
                case 6: if(entry!=null)book.Release(fleet,entry.Token);break;
                case 7: if(entry!=null)book.TryReserveIdle(fleet,entry.Token,"customer-"+random.Next(20),out _);break;
                case 8: book.TryReserveStoredForCollection(fleet,"operation-"+n,out _);break;
            }
            check(book.Fleets.Sum(f=>f.Inventory.FleetSize)==35,"random legal/repeated transitions conserve network allocation");
            foreach(var f in book.Fleets)
            {
                var state=f.Inventory.Snapshot();
                check(f.Inventory.Stored>=0 && f.Inventory.Stored+state.Entries.Count==f.Inventory.FleetSize,
                    "no asset state makes available stock negative or duplicates a credit");
            }
            if(n%37==0)
            {
                var restored=new ProviderFleetBook();
                foreach(var f in book.Fleets)restored.Restore(f.Source,f.Epoch,f.Inventory.Snapshot());
                foreach(var f in restored.Fleets)
                {
                    var before=book.Fleets.Single(x=>x.Source==f.Source).Inventory.Snapshot();
                    check(f.Inventory.FleetSize==before.Capacity+before.Balance &&
                        f.Inventory.Snapshot().Entries.Count==before.Entries.Count,"frequent save restoration preserves all outstanding states");
                }
                for(var c=0;c<20;c++)check(restored.HasBorrower("customer-"+c)==book.HasBorrower("customer-"+c),"restoration preserves exclusive borrower claims");
                book=restored;
            }
        }
    }
}
