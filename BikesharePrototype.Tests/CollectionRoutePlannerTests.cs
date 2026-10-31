using System;
using System.Collections.Generic;
using System.Linq;
using Bikeshareprototype;
internal static class CollectionRoutePlannerTests
{
    public static void Run(Action<bool,string> check)
    {
        var depot=new CollectionStop(-1,0,0,0);
        float Direct(int a,int b)=>Math.Abs((a<0?0:a==1?10:a==2?50:a==3?1000:1800)-(b<0?0:b==1?10:b==2?50:b==3?1000:1800));
        var observed=new[]{new CollectionStop(1,10,0,11),new CollectionStop(2,50,0,8),new CollectionStop(3,1000,0,1),new CollectionStop(4,1800,0,1)};
        var compact=CollectionRoutePlanner.Plan(observed,depot,depot,90,32,false,Direct);
        check(!compact.Pending&&compact.Bikes==19&&compact.Stops.SequenceEqual(new[]{1,2}),"Collect 19 nearby bikes without two distant single-bike detours");
        check(compact.Pickups[1]==11&&compact.Pickups[2]==8,"Manifest preserves the planned quantity at each stop");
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
