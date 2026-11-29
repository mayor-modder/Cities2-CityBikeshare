using System;
using Bikeshareprototype;
internal static class ProviderOfferPolicyTests
{
    public static void Run(Action<bool,string> check)
    {
        long now=0;
        var budget=new ProviderOfferBudget<int>(()=>now,1000);
        bool Offer(int location)=>budget.TryActor()&&budget.TryBegin(location);
        budget.Reset();
        for(var station=0;station<8;station++)
        {
            check(Offer(station),"observed one-millisecond offers allow eight distinct pickup locations per scan");
            now++;
        }
        check(!budget.TryActor(),"realistic-cost burst remains time bounded");
        now=0;
        budget.Reset();
        for(var station=0;station<8;station++)for(var n=0;n<4;n++)
            check(Offer(station),"several stations can offer beyond the old four citywide ceiling");
        check(!Offer(0),"one pickup lane cannot consume another lane's turn");
        now=8;check(!budget.CanContinue&&!budget.TryBegin(9),"elapsed allocation budget stops further work");
        budget.Reset();check(Offer(0),"per-location allowance resets next scan");
        budget.Reset();for(var n=0;n<64;n++)check(Offer(n),"bounded allocation burst admitted");
        check(!Offer(65)&&!budget.CanContinue,"allocation safety ceiling remains finite");
        budget.Reset();check(budget.TryActor(),"actor admitted before work deadline");
        now+=8;check(budget.TryBegin(99),"admitted actor can finish when its candidate search crosses the deadline");
        check(!budget.TryActor()&&!budget.TryBegin(100),"deadline prevents admitting another actor after the overrun");
        var history=new ProviderOfferHistory<int>();
        check(history.CanOffer(1,10,20,0,0,0,0,100),"first offer allowed");
        history.Record(1,10,20,0,0,0,0,100);
        check(!history.CanOffer(1,11,20,100,0,0,0,1123),"changed lane and progress cannot bypass cooldown");
        check(!history.CanOffer(1,10,20,0,0,0,0,1124),"unchanged declined route is not repeatedly requested");
        check(history.CanOffer(1,10,20,75,0,0,0,1124),"pedestrian progress permits another chance");
        check(history.CanOffer(1,11,20,0,0,0,0,1124),"rebuilt pickup permits another chance");
        check(history.CanOffer(1,10,20,0,0,8,0,1124),"moved pickup permits another chance");
        history.Record(1,11,20,75,0,0,0,1124);
        history.Record(1,12,20,150,0,0,0,2148);
        check(!history.CanOffer(1,13,20,225,0,0,0,3172),"same destination cannot cause unlimited retries");
        check(history.CanOffer(1,13,21,225,0,0,0,3172),"new destination can start a new capped series");
        history.Record(1,13,21,225,0,0,0,3172);
        check(history.CanOffer(1,14,21,300,0,0,0,4196),"new destination resets attempt count");
        history.RemoveWhere(x=>x==1);check(history.CanOffer(1,10,20,0,0,0,0,0),"dead actor history removed");
        history.Record(2,10,20,0,0,0,0,uint.MaxValue-500);
        check(history.CanOffer(2,11,20,0,0,0,0,523),"cooldown handles simulation frame wrap");
        history.Clear();check(history.CanOffer(2,10,20,0,0,0,0,0),"city load clears retry history");
    }
}
