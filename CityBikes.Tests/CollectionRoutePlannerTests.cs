using System;
using System.Collections.Generic;
using System.Linq;
using Bikeshareprototype;
internal static class CollectionRoutePlannerTests
{
    public static void Run(Action<bool,string> check)
    {
        var depot=new CollectionStop(-1,0,0,0);
        var seeds=Enumerable.Range(1,7).Select(i=>new CollectionStop(i,i,0,8)).ToArray();
        var window=new CollectionSeedSearch();
        float AcrossRiver(int a,int b)=>(a>0&&a<7)||(b>0&&b<7)?float.PositiveInfinity:10;
        var first=CollectionRoutePlanner.Plan(seeds,depot,depot,8,1,false,AcrossRiver,seedWindow:window);
        check(first.Pending&&first.Bikes==0,"A rejected seed batch yields for the next polling pass");
        var next=CollectionRoutePlanner.Plan(seeds,depot,depot,8,1,false,AcrossRiver,seedWindow:window,frame:512);
        check(!next.Pending&&next.Bikes==8&&next.Anchor==7,"A reachable seventh rack can start a full collection round");
        var partials=Enumerable.Range(1,6).Select(i=>new CollectionStop(i,i,0,4)).Append(new CollectionStop(7,50,0,8)).ToArray();
        var search=new CollectionSeedSearch();
        CollectionPlan Poll(CollectionStop[] supply,uint frame)=>CollectionRoutePlanner.Plan(supply,depot,depot,8,1,false,
            (a,b)=>10,minimumBatch:4,seedWindow:search,frame:frame);
        var provisional=Poll(partials,0);
        check(provisional.Bikes==4 && provisional.Pending && DistributionPolicy.CanDispatch(4,8,0,0),
            "Even a zero-wait partial cannot dispatch while a later seed page remains");
        var final=Poll(partials,512);
        check(!final.Pending&&final.Bikes==8,"Dispatch the full load found on the next page");
        search=new CollectionSeedSearch();
        var smaller=partials.Select(s=>new CollectionStop(s.Id,s.X,0,s.Id==1?6:4)).ToArray();
        check(Poll(smaller,0).Pending,"A partial is provisional until the full-load search finishes");
        var bestPartial=Poll(smaller,512);
        check(!bestPartial.Pending&&bestPartial.Bikes==6,"Release the revalidated best partial once the last page is exhausted");
        check(Poll(smaller.Skip(1).ToArray(),1024).Bikes==4,"A remembered partial pickup cannot use bikes that have left the rack");
        search = new CollectionSeedSearch();
        var changing = Enumerable.Range(1, 5).Select(i => new CollectionStop(i, i, 0, 4))
            .Append(new CollectionStop(6, 22, 0, 8))
            .Append(new CollectionStop(7, 50, 0, 4)).ToArray();
        var firstChangingPage = Poll(changing, 0);
        check(firstChangingPage.Pending && firstChangingPage.Bikes == 4,
            "The full rack is outside the first page of seed estimates");
        var afterRental = Poll(changing.Where(stop => stop.Id != 5).ToArray(), 512);
        check(!afterRental.Pending && afterRental.Bikes == 8 && afterRental.Anchor == 6,
            "An early rack emptying cannot move the first untested full rack behind the seed cursor");
        var many=Enumerable.Range(1,48).Select(i=>new CollectionStop(i,i,0,8)).ToArray();
        var truckSearch=new CollectionSeedSearch();
        var vanSearch=new CollectionSeedSearch();
        CollectionPlan? vanPlan=null;
        for(uint frame=0;frame<8192;frame+=512)
        {
            var truck=CollectionRoutePlanner.Plan(many,depot,depot,90,32,false,(a,b)=>a==b?0:float.PositiveInfinity,
                fullLoad:8,seedWindow:truckSearch,frame:frame);
            if(truck.NeedsVanRoute(8))
                vanPlan=CollectionRoutePlanner.Plan(many,depot,depot,8,1,false,(a,b)=>
                    (a>0&&a!=7)||(b>0&&b!=7)?float.PositiveInfinity:10,seedWindow:vanSearch,frame:frame);
            if(vanPlan?.Bikes==8)break;
        }
        check(vanPlan?.Anchor==7&&vanPlan.Bikes==8,"Van-only seventh rack can dispatch before a 48-rack truck search draft expires");
        var truckClusters = Enumerable.Range(1, 5).Select(i => new CollectionStop(i, i, 0, i <= 3 ? 2 : 1))
            .Concat(Enumerable.Range(6, 5).Select(i => new CollectionStop(i, 1000 + i, 0, i < 10 ? 2 : 1)))
            .ToArray();
        float ClusterRoad(int a, int b) => Math.Abs(
            (a < 0 ? 0 : truckClusters[a - 1].X) - (b < 0 ? 0 : truckClusters[b - 1].X));
        truckSearch = new CollectionSeedSearch();
        CollectionPlan PollTruck(uint frame) => CollectionRoutePlanner.Plan(truckClusters, depot, depot,
            90, 32, false, ClusterRoad, minimumBatch: 4, fullLoad: 8, locality: 750,
            seedWindow: truckSearch, frame: frame, dispatchTruck: true);
        var firstTruckPage = PollTruck(0);
        var secondTruckPage = PollTruck(512);
        check(firstTruckPage.Pending && firstTruckPage.NeedsVanRoute(8),
            "A van-sized truck route leaves the truck search pending and allows independent van route checks");
        check(!secondTruckPage.Pending && secondTruckPage.Bikes == 9 && secondTruckPage.Stops.All(id => id >= 6),
            "A later seed page can dispatch a truck even when an earlier page offers exactly a van load");
        var oneStopVan = CollectionRoutePlanner.Plan(truckClusters, depot, depot, 8, 1, false, ClusterRoad, minimumBatch: 4);
        check(oneStopVan.Bikes == 0, "The van stop limit prevents dispatching the truck route as a van");
        var receiver = new CollectionStop(-2, 100, 0, 0);
        var withOptionalRack = new[] { new CollectionStop(1, 40, 0, 9), new CollectionStop(2, 55, 0, 1) };
        float RoadWithPendingRack(int a, int b) => a == 2 || b == 2 ? float.NaN : a == b ? 0 : 50;
        var verifiedTruck = CollectionRoutePlanner.Plan(withOptionalRack, depot, receiver, 90, 32, false,
            RoadWithPendingRack, fullLoad: 8, depot: depot.Id, seedWindow: new CollectionSeedSearch(), dispatchTruck: true);
        check(!verifiedTruck.Pending && verifiedTruck.Bikes == 9 && verifiedTruck.Stops.SequenceEqual(new[] { 1 }) &&
            verifiedTruck.Distance == 150, "An unresolved optional rack cannot invalidate a verified truck load and depot return");
        withOptionalRack[0] = new CollectionStop(1, 40, 0, 8);
        var pendingTruck = CollectionRoutePlanner.Plan(withOptionalRack, depot, receiver, 90, 32, false,
            RoadWithPendingRack, fullLoad: 8, depot: depot.Id, seedWindow: new CollectionSeedSearch(), dispatchTruck: true);
        check(pendingTruck.Pending && pendingTruck.Bikes == 0, "A van-sized prefix still waits for enough verified bikes to dispatch a truck");
        var splitLoad = new[] { new CollectionStop(1, 40, 0, 4), new CollectionStop(2, 41, 0, 5), new CollectionStop(3, 55, 0, 1) };
        float RoadWithUnknownThirdRack(int a, int b) => a == 3 || b == 3 ? float.NaN : a == b ? 0 : 50;
        var splitTruck = CollectionRoutePlanner.Plan(splitLoad, depot, receiver, 90, 32, false,
            RoadWithUnknownThirdRack, fullLoad: 8, depot: depot.Id, seedWindow: new CollectionSeedSearch(), dispatchTruck: true);
        check(!splitTruck.Pending && splitTruck.Bikes == 9 && splitTruck.Stops.OrderBy(id => id).SequenceEqual(new[] { 1, 2 }) &&
            splitTruck.Distance == 200, "Two verified racks can form a truck route while a third rack is pending");
        withOptionalRack[0] = new CollectionStop(1, 40, 0, 6);
        var partialVanSearch = new CollectionSeedSearch();
        CollectionPlan PollPartialVan(uint frame) => CollectionRoutePlanner.Plan(withOptionalRack, depot, receiver, 8, 4, false,
            RoadWithPendingRack, minimumBatch: 4, depot: depot.Id, seedWindow: partialVanSearch, frame: frame);
        check(PollPartialVan(0).Pending, "A partial van route waits for pending alternatives");
        var expiredVan = PollPartialVan(2048);
        check(!expiredVan.Pending && expiredVan.Bikes == 6 && expiredVan.Stops.SequenceEqual(new[] { 1 }),
            "A verified partial route is available after its optional alternatives time out");
        var partialWithDetour = new[] { new CollectionStop(1, 10, 0, 2), new CollectionStop(2, 15, 0, 2), new CollectionStop(3, 20, 0, 1) };
        var distances = new[,] { { 0, 20, 45, 27 }, { 20, 0, 25, 7 }, { 35, 55, 0, 62 }, { 15, 35, 60, 0 } };
        var detourPending = true;
        float DetourRoad(int a, int b) => detourPending && (a == 3 || b == 3) ? float.NaN : distances[Math.Max(0, a), Math.Max(0, b)];
        var detourSearch = new CollectionSeedSearch();
        CollectionPlan PollDetour(CollectionStop[] available, uint frame) => CollectionRoutePlanner.Plan(available, depot, depot, 8, 4, false,
            DetourRoad, budget: 100, minimumBatch: 4, depot: depot.Id, seedWindow: detourSearch, frame: frame);
        check(PollDetour(partialWithDetour, 0).Pending, "Wait while an unresolved alternative could improve a verified partial load");
        detourPending = false;
        var retainedPartial = PollDetour(partialWithDetour, 512);
        check(!retainedPartial.Pending && retainedPartial.Bikes == 4 && retainedPartial.Distance == 80 &&
            retainedPartial.Stops.SequenceEqual(new[] { 1, 2 }), "A new greedy detour cannot erase the verified partial route");
        check(PollDetour(partialWithDetour.Where(stop => stop.Id != 2).ToArray(), 1024).Bikes == 0,
            "A retained route cannot use a rack whose bikes are gone");
        var lastRack = CollectionSeedSearch.MaxRackGroups;
        var stalledStops = Enumerable.Range(1,lastRack).Select(i=>new CollectionStop(i,i,0,8)).ToArray();
        var stalledSearch = new CollectionSeedSearch();
        CollectionPlan? lastPlan = null;
        for (uint frame = 0; frame <= CollectionSeedSearch.SweepLifetime(lastRack); frame += 512)
        {
            lastPlan = CollectionRoutePlanner.Plan(stalledStops,depot,depot,8,1,false,
                (a,b)=>(a>0&&a!=lastRack)||(b>0&&b!=lastRack)?float.NaN:10,
                seedWindow:stalledSearch,frame:frame);
            if (!lastPlan.Pending) break;
        }
        check(lastPlan?.Anchor==lastRack&&lastPlan.Bikes==8,
            "A complete draft sweep reaches the final rack even when every earlier page times out");
        float Direct(int a,int b)=>Math.Abs((a<0?0:a==1?10:a==2?50:a==3?1000:1800)-(b<0?0:b==1?10:b==2?50:b==3?1000:1800));
        var observed=new[]{new CollectionStop(1,10,0,11),new CollectionStop(2,50,0,8),new CollectionStop(3,1000,0,1),new CollectionStop(4,1800,0,1)};
        var compact=CollectionRoutePlanner.Plan(observed,depot,depot,90,32,false,Direct);
        check(!compact.Pending&&compact.Bikes==19&&compact.Stops.SequenceEqual(new[]{1,2}),"Collect 19 nearby bikes without two distant single-bike detours");
        check(compact.Pickups[1]==11&&compact.Pickups[2]==8,"Manifest preserves the planned quantity at each stop");
        // A cheap isolated pickup must not prevent a useful nearby batch.
        var batchStops=new[]{new CollectionStop(1,0,0,1),new CollectionStop(2,500,0,8)};
        float BatchRoad(int a,int b)=>Math.Abs((a==2?500:0)-(b==2?500:0));
        var batch=CollectionRoutePlanner.Plan(batchStops,depot,depot,8,8,false,BatchRoad,4500,false,4);
        check(!batch.Pending&&batch.Bikes==8&&batch.Stops.First()==2,"Dispatch finds a useful batch instead of the cheap isolated single-bike seed");
        var single=CollectionRoutePlanner.Plan(batchStops.Take(1).ToArray(),depot,depot,8,8,false,BatchRoad,4500,false,4);
        check(!single.Pending&&single.Bikes==0&&single.Stops.Count==0,"A fresh van cannot dispatch for a single available bike");
        var pair=CollectionRoutePlanner.Plan(new[]{new CollectionStop(1,0,0,2)},depot,depot,8,8,false,BatchRoad,4500,false,4);
        check(pair.Bikes==0,"Two-bike manifests wait for a useful batch");
        var limited=CollectionRoutePlanner.Plan(batchStops,depot,depot,3,8,false,BatchRoad,4500,false,4);
        check(limited.Bikes==0,"A receiver with fewer than the minimum free docks does not trigger a tiny trip");
        var loadedSmall=CollectionRoutePlanner.Plan(batchStops.Take(1).ToArray(),depot,depot,1,8,false,BatchRoad,4500,true);
        check(loadedSmall.Bikes==1,"An already loaded van can still collect a nearby single bike without a new dispatch");
        check(DistributionPolicy.MinimumDispatchLoad(8)==4&&DistributionPolicy.MinimumDispatchLoad(3)==2,"Minimum fresh manifest is half a van rounded up, never below two");
        var waitingBatch=CollectionRoutePlanner.Plan(batchStops,depot,depot,8,8,false,(a,b)=>a==2||b==2?float.NaN:0,4500,false,4);
        check(waitingBatch.Pending,"Unknown native routes postpone a useful batch rather than dispatching the known single bike");
        var localSingles=new[]{new CollectionStop(1,0,0,1),new CollectionStop(2,1,0,1),new CollectionStop(3,2,0,1),new CollectionStop(4,3,0,1)};
        var groupedSingles=CollectionRoutePlanner.Plan(localSingles,depot,depot,8,8,false,(a,b)=>Math.Abs(a-b),4500,false,4);
        check(groupedSingles.Bikes==4,"Four nearby individual returns can form one useful dispatch");
        var inventory=new ProviderInventory(30);
        for(var n=0;n<30;n++){check(inventory.TryReserve("renter-"+n,out var token)&&inventory.MarkRented(token),"Establish actual free receiving capacity");}
        check(inventory.TryReserveInbound("round",19)&&inventory.ResizeInbound("round",21)&&inventory.Inbound==21,"Top-up expands exactly one inbound reservation");
        check(!inventory.ResizeInbound("round",31)&&inventory.Inbound==21,"Failed resize preserves the original inbound reservation");
        check(inventory.ResizeInbound("round",8)&&inventory.Inbound==8,"Partial reservations shrink receiving claims");
        var dense=CollectionRoutePlanner.Plan(new[]{new CollectionStop(1,10,0,120)},depot,depot,90,32,false,Direct);
        check(dense.Bikes==90,"Truck manifest never exceeds 90 even at a dense stop");
        check(CollectionRoutePlanner.Plan(observed,depot,depot,7,32,false,Direct).Bikes==7,"Receiving slots can constrain the manifest below vehicle size");
        check(CollectionRoutePlanner.Plan(observed,depot,depot,90,1,false,Direct).Stops.Count==1,"Stop budget bounds a route");
        var pending=CollectionRoutePlanner.Plan(observed,depot,depot,90,32,false,(a,b)=>b==2?float.NaN:Direct(a,b));
        check(pending.Pending,"Unresolved shortlisted road costs postpone dispatch");
        var disconnected=CollectionRoutePlanner.Plan(observed,depot,depot,90,32,false,(a,b)=>b==1?float.PositiveInfinity:Direct(a,b));
        check(!disconnected.Pending&&!disconnected.Stops.Contains(1),"Unreachable roads cannot become zero-cost pickups");
        var asymmetric=CollectionRoutePlanner.Plan(observed.Take(2).ToArray(),depot,depot,8,8,false,(a,b)=>a==-1&&b==1?3000:Direct(a,b));
        check(asymmetric.Stops.First()==2,"Directed road distance overrides the geographically nearest stop");
        var topup=CollectionRoutePlanner.Plan(new[]{new CollectionStop(3,1000,0,1)},depot,depot,71,32,false,Direct,4500,true);
        check(CollectionRoutePlanner.Plan(observed,depot,depot,90,32,false,Direct,0,true).Bikes==0,"Exhausted route budget cannot add any pickups");
        check(topup.Bikes==0,"A loaded truck does not start a distant one-bike top-up");
        check(DistributionPolicy.CollectorCapacity(452,true,8)==90,"New large-station trucks have 90 capacity");
        check(!DistributionPolicy.UseHeavy(8,8)&&DistributionPolicy.UseHeavy(9,8),"Eight actually reserved bikes use a van; nine use a truck");
        check(!DistributionPolicy.UseHeavy(4,8),"Partial reservations downgrade to van size");
    }
}
