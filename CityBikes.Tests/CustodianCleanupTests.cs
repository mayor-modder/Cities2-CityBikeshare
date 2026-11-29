using System;
using Bikeshareprototype;

internal static class CustodianCleanupTests
{
    internal static void Run(Action<bool,string> check)
    {
        var cursor = new CustodianSweepCursor();
        check(cursor.HasChunk(2) && cursor.Take(600,256,out var start)==256 && start==0 && cursor.Chunk==0, "Large backlog stays inside one batch");
        check(cursor.Take(600,256,out start)==256 && start==256, "Next batch resumes at the first unexamined slot");
        check(cursor.Take(400,256,out start)==0 && start==400 && cursor.Chunk==1, "Shrinking ECS chunk never reads an invalid offset");
        check(cursor.Take(3,256,out start)==3 && start==0 && !cursor.HasChunk(2), "A completed pass resets after the final chunk");
        check(cursor.HasChunk(1) && cursor.Take(5,2,out start)==2 && start==0, "Later passes revisit deferred and moved entities");
        check(CustodianCleanupPolicy.Detached(false,false,false,false), "Gone marked bike permits checking a retired keeper");
        check(CustodianCleanupPolicy.Detached(true,true,true,false), "Bike transferred to a live different keeper");
        check(!CustodianCleanupPolicy.Detached(true,true,true,true), "A bike still attached to its marker protects it");
        check(!CustodianCleanupPolicy.Detached(true,true,false,false), "An ownerless or stale-keeper bike stays ambiguous");
        check(!CustodianCleanupPolicy.Detached(true,false,false,false), "An unexpected surviving entity cannot prove transfer");
        check(CustodianCleanupPolicy.Unused(true,false,true,true,false), "Verified unused marker can be reclaimed");
        check(!CustodianCleanupPolicy.Unused(false,false,true,true,false), "Foreign or already removed entity is never reclaimed");
        check(!CustodianCleanupPolicy.Unused(true,true,true,true,false), "Lease, trip or recovery reference protects custody");
        check(!CustodianCleanupPolicy.Unused(true,false,false,true,false), "Conflicting owner link remains untouched");
        check(!CustodianCleanupPolicy.Unused(true,false,true,false,false), "Marked bike with unresolved ownership protects custody");
        check(!CustodianCleanupPolicy.Unused(true,false,true,true,true), "A second native vehicle referencing the keeper vetoes disposal");
    }
}
