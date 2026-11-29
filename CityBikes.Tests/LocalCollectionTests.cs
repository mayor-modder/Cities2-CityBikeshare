using System;
using System.Linq;
using Bikeshareprototype;

internal static class LocalCollectionTests
{
    public static void Run(Action<bool,string> check)
    {
        check(DistributionPolicy.MinimumDispatchLoad(1)==1,"Configured one-bike vehicle remains usable");
        var depot=new CollectionStop(-1,0,0,0);
        var stops=new[]{new CollectionStop(1,0,0,4),new CollectionStop(2,600,0,8)};
        float Road(int a,int b)=>Math.Abs((a==2?600:0)-(b==2?600:0));
        var full=CollectionRoutePlanner.Plan(stops,depot,depot,8,8,false,Road,2500,false,4);
        check(full.Bikes==8&&full.Stops.First()==2,"A feasible full van outranks an earlier cheap four-bike plan");

        var bounded=CollectionRoutePlanner.Plan(stops,depot,depot,8,8,false,Road,1000,false,4,8,750);
        check(bounded.Bikes==4,"Full trip budget rejects the distant full load");
        var receiver=new CollectionStop(-2,0,0,0);
        var returnLeg=CollectionRoutePlanner.Plan(new[]{new CollectionStop(1,0,0,8)},depot,receiver,8,8,false,
            (a,b)=>a==-2&&b==-1?2400:100,2500,false,4,8,750,null,-1);
        check(returnLeg.Bikes==0,"Budget includes receiver-to-depot leg");
        var separated=new[]{new CollectionStop(1,0,0,4),new CollectionStop(2,1,0,4)};
        var oneWay=CollectionRoutePlanner.Plan(separated,depot,depot,8,8,true,
            (a,b)=>a==2&&b==1?900:a==b?0:10,2500,false,4,8,750);
        check(oneWay.Bikes==4,"Both directed anchor legs must be local despite close geometry");
        var unknown=CollectionRoutePlanner.Plan(separated,depot,depot,8,8,true,
            (a,b)=>a==2&&b==1?float.NaN:a==b?0:10,2500,false,4,8,750);
        check(unknown.Pending,"Pending reverse locality estimate cannot authorize collection");
        check(!DistributionPolicy.CanDispatch(7,8,4.99,5)&&DistributionPolicy.CanDispatch(7,8,5,5),"Partial van waits five eligible minutes");
        check(DistributionPolicy.CanDispatch(8,8,0,5)&&DistributionPolicy.CanDispatch(19,8,0,5),"Full vans and useful truck loads leave immediately");
        check(!DistributionPolicy.CanDispatch(3,8,100,5)&&DistributionPolicy.CanDispatch(1,1,0,5),"Minimum load respects small configured vans");
        check(!DistributionPolicy.CanReceiveLoad(8,2)&&!DistributionPolicy.CanReceiveLoad(8,4)&&DistributionPolicy.CanReceiveLoad(8,8),"Eight cargo requires eight slots, never a split stop");
        check(!DistributionPolicy.CanReceiveLoad(8,DistributionPolicy.ReceivingSlots(20,12,1,4)),"Other inbound claims consume native receiving space");
        var book=new CollectionWaitBook();
        var group=book.Observe(new[]{"a","b"});
        book.Tick(60,true,false,1,5);book.Tick(63,true,false,1,5);
        check(group.Minutes==3,"Wait follows game minutes");
        book.Tick(63,true,false,1,5);check(group.Minutes==3,"Paused simulation adds no wait");
        var changed=book.Observe(new[]{"b","c"});
        check(changed==group&&changed.Minutes==3,"Candidate and anchor churn preserves group age");
        book.Tick(65,true,false,1,5);check(changed.Minutes==5,"Two more eligible minutes release a partial load");
        book.Tick(300,true,false,1,5);var before=group.Minutes;
        book.Tick(360,true,false,1,5);check(group.Minutes==before,"Closed service window adds no wait");
        book.Tick(361,false,true,1,5);book.Tick(370,false,true,1,5);check(group.Minutes==before,"Disabled collection adds no wait");
        book.Tick(371,true,true,1,5);book.Tick(373,true,true,1,5);check(group.Minutes==before+2,"Daytime relief ages groups while active");
        var reload=new CollectionWaitBook();reload.Restore(group.Id,group.Minutes,group.Members);
        reload.Tick(900,true,true,1,5);check(reload.Groups.Single().Minutes==group.Minutes,"Reload retains elapsed time without aging offline");
        reload.Prune(new[]{"c"});check(reload.Groups.Count==1,"Surviving group members retain wait");
        reload.Prune(Array.Empty<string>());check(reload.Groups.Count==0,"An empty group loses its old wait");
        var boundary=new CollectionWaitBook();var clock=boundary.Observe(new[]{"boundary"});
        boundary.Tick(59,true,false,1,5);boundary.Tick(62,true,false,1,5);
        check(clock.Minutes==2,"Service opening counts only the eligible part of a clock interval");
        boundary.Tick(298,true,false,1,5);before=clock.Minutes;boundary.Tick(302,true,false,1,5);
        check(clock.Minutes==before+2,"Service closing counts only time before the boundary");
        var overnight=new CollectionWaitBook();var wrap=overnight.Observe(new[]{"wrap"});
        overnight.Tick(1438,true,false,23,2);overnight.Tick(3,true,false,23,2);
        check(wrap.Minutes==5,"Midnight wrap preserves five elapsed minutes");
        var fleets=new ProviderFleetBook();var source=fleets.Open("batch-source",8);
        var target=fleets.Restore("batch-target","batch-epoch",new ProviderInventorySnapshot{Capacity=8,Balance=-8});
        var cargo=new System.Collections.Generic.List<Tuple<ProviderFleetBook.Fleet,string>>();
        for(var i=0;i<8;i++){fleets.TryReserveStoredForCollection(source,"load-"+i,out var token);fleets.MarkCargo(source,token);cargo.Add(Tuple.Create(source,token));}
        target.Inventory.TryReserveInbound("batch",8);
        var busy=fleets.Open("busy",8);
        var idle=new string[8];
        for(var n=0;n<idle.Length;n++)
            check(fleets.TryReserve(busy,"trip-"+n,out idle[n])&&busy.Inventory.MarkRented(idle[n])&&fleets.MarkIdle(busy,idle[n]),
                "Establish returned bikes at remote racks");
        check(busy.Inventory.TryReserveInbound("batch",8)&&fleets.TryReserveIdle(busy,idle[0],"new-rider",out _),
            "Reoffer a remote idle bike while eight inbound bikes are travelling");
        check(busy.Inventory.DeliverySlotsFor("batch")==7&&!busy.Inventory.ResizeInbound("batch",8)&&
            !fleets.CanDeliverBatch(cargo,busy,"batch")&&source.Inventory.Cargo==8&&busy.Inventory.Stored==0,
            "Subtract other claims before clamping so the entire load stays aboard");
        check(fleets.CanDeliverBatch(cargo,target,"batch"),"Complete manifest is valid before first transfer");
        check(!fleets.CanDeliverBatch(cargo.Concat(new[]{cargo[0]}).ToArray(),target,"batch"),"Duplicate cargo cannot pass preflight");
        target.Inventory.ResizeInbound("batch",4);
        check(!fleets.CanDeliverBatch(cargo,target,"batch")&&source.Inventory.Cargo==8&&target.Inventory.Stored==0,"Short reservation blocks all transfers");
        target.Inventory.ResizeInbound("batch",8);
        foreach(var item in cargo)check(fleets.Deliver(item.Item1,item.Item2,target,"batch"),"Whole valid manifest transfers at physical arrival");
        check(source.Inventory.FleetSize+target.Inventory.FleetSize==8&&target.Inventory.Stored==8,"Complete-load transfer conserves every credit");

        check(DistributionPolicy.WithinDeliveryBudget(500,500,1500,2500,1500,false),"Normal delivery includes actual travel and depot return");
        check(!DistributionPolicy.WithinDeliveryBudget(500,500,1600,2500,1500,false),"Normal delivery cannot exceed remaining complete-trip budget");
        check(DistributionPolicy.WithinDeliveryBudget(1500,float.PositiveInfinity,4000,2500,1500,true)&&
            !DistributionPolicy.WithinDeliveryBudget(1501,0,0,2500,1500,true),"Emergency delivery has a hard directed-leg limit");
        check(!DistributionPolicy.WithinDeliveryBudget(float.NaN,0,0,2500,1500,true),"Unknown fallback route cannot authorize cargo movement");
        var ranked=Enumerable.Range(1,30).Select(i=>"receiver-"+i).ToArray();
        var window = new CandidateWindow();
        check(window.Batch(ranked).SequenceEqual(ranked.Take(16)), "Consider the 16 emptiest receivers first");
        window.AfterAttempt(ranked.Length,true,512);
        check(window.Batch(ranked).First()==ranked[0], "Return to pending route estimates on the next pass");
        window.AfterAttempt(ranked.Length,false,1024);
        check(window.Batch(ranked).SequenceEqual(ranked.Skip(16)), "An unreachable first batch cannot starve receiver 17");
        window.AfterAttempt(ranked.Length,false,1536);
        check(window.Batch(ranked).First()==ranked[0], "Wrap at the end of the eligible receivers");
        window.AfterAttempt(ranked.Length,true,2048);
        window.AfterAttempt(ranked.Length,true,10240);
        check(window.Batch(ranked).First()==ranked[16], "Stalled path estimates yield to the next batch");
        check(!window.Batch(Array.Empty<string>()).Any() && window.Batch(ranked).First()==ranked[0],
            "An empty receiver set resets the next dispatch to the highest need");
        var loaded=new DistributionTour();
        check(loaded.DeliveryReceivers.Batch(() => ranked).Count()==16 && loaded.DeliveryReceivers.AfterAttempt(false,0),
            "Keep cargo on the van while the next page of receivers remains unexamined");
        check(loaded.DeliveryReceivers.Batch(() => ranked).Contains("receiver-17") && !loaded.DeliveryReceivers.AfterAttempt(false,512),
            "Check the reachable seventeenth receiver before exhausting whole-load delivery choices");
        var merge=new CollectionWaitBook();var young=merge.Observe(new[]{"young"});
        var old=merge.Observe(new[]{"old"});old.Minutes=8;
        merge.Observe(new[]{"young","old"});merge.Dispatched(young);
        check(merge.Groups.Count==0,"Dispatch clears a group even if a later candidate merged its membership");
        var topupLocal=CollectionRoutePlanner.Plan(new[]{new CollectionStop(1,0,0,4)},depot,depot,4,8,false,
            (a,b)=>a==-3||b==-3?800:0,2500,true,1,8,750,-3,-1);
        check(topupLocal.Bikes==0,"A top-up cannot move its original collection boundary to the van");

        var busyCity=new CollectionWaitBook();
        for(var minute=0;minute<=20;minute++)
        {
            busyCity.Tick(60+minute,true,false,1,5);
            for(var groupId=0;groupId<129;groupId++)busyCity.Observe(new[]{"busy-"+groupId});
        }
        check(busyCity.Groups.Count==128&&busyCity.Groups.All(g=>g.Minutes==20),"Overflow candidate churn cannot reset admitted waiting groups");
        busyCity.Prune(new[]{"busy-0"});var admitted=busyCity.Observe(new[]{"busy-128"});
        check(busyCity.Groups.Contains(admitted)&&admitted.Minutes==0,"Freed wait slots admit new groups without inheriting unrelated age");
        check(DistributionPolicy.MissingCollector(false,1)&&DistributionPolicy.MissingCollector(false,2)&&DistributionPolicy.MissingCollector(false,3),"Lost driving, arrived and failed vans take recovery before asynchronous planning");
        check(!DistributionPolicy.MissingCollector(false,0)&&!DistributionPolicy.MissingCollector(false,4)&&!DistributionPolicy.MissingCollector(true,2),"Pre-spawn, deletion and live vehicles do not enter false recovery");
    }
}
