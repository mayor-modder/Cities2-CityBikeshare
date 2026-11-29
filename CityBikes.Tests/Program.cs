using System;
using Bikeshareprototype;

internal static class Program
{
    private static int _checks;
    private static void Check(bool condition, string name)
    {
        _checks++;
        if (!condition) throw new Exception(name);
    }

    private static void Main()
    {
        Check(DistributionPolicy.ReceivingSlots(30,60,30,0)==30,"Legacy capacity baseline");
        Check(DistributionPolicy.ReceivingSlots(30,60,30,0,30)==0,"Stored stock and physical parked bikes share the indoor limit");
        StationGarageRoutingTests.Run(Check);
        IndoorReturnTests.Run(Check);
        StationSignPlacementTests.Run(Check);
        CollectorPresentationTests.Run(Check);
        PaintBufferTests.Run(Check);
        DiagnosticsModeTests.Run(Check);
        StationAvailabilityTests.Run(Check);
        MenuArtworkTests.Run(Check);
        PathOnlyReturnTests.Run(Check);
        CustodianCleanupTests.Run(Check);
        DeliveryReceiverPolicyTests.Run(Check);
        StationCatalogTests.Run(Check);
        BikeshareProbeSystem.TestPickupContinuation(Check);
        LocalCollectionTests.Run(Check);
        BikeshareProbeSystem.TestDistributionSaves(Check);
        ServiceFaultBoundaryTests.Run(Check);
        OptionalPrefabLookupTests.Run(Check);
        CollectionRoutePlannerTests.Run(Check);
        LoadingAccessTests.Run(Check);
        SpatialCandidateIndexTests.Run(Check);
        ProviderOfferPolicyTests.Run(Check);
        BoundedJournalTests.Run(Check);
        DistributionLedgerTests.Run(Check);
        DistributionSequenceTests.Run(Check);
        CollectionHoldTests.Run(Check);
        CustodyProbePolicyTests.Run(Check);
        var buildingPool = new ProviderInventory(452);
        Check(buildingPool.Available == 452, "Uses the building capacity, including capacities above 100");
        for (var i = 0; i < 452; i++)
            Check(buildingPool.TryReserve("building-citizen-" + i, out _), "Can use every building slot");
        Check(!buildingPool.TryReserve("overflow", out _), "Building capacity remains finite");
        var pool = new ProviderInventory(20);
        Check(pool.Available == 20, "Starts with finite stock");
        var tokens = new string[20];
        for (var i = 0; i < 20; i++)
            Check(pool.TryReserve("citizen-" + i, out tokens[i]), "Reserve each available bike");
        Check(!pool.TryReserve("extra", out _), "Cannot exceed capacity");
        Check(!pool.TryReserve("citizen-0", out _), "No duplicate reservation");
        Check(pool.Available == 0 && pool.Offered == 20, "Offers consume stock");
        Check(pool.MarkRented(tokens[0]), "Pickup transitions offer to rental");
        Check(!pool.MarkRented(tokens[0]), "Repeated pickup is idempotent");
        Check(pool.Rented == 1 && pool.Offered == 19 && pool.Available == 0, "Pickup creates no extra bike");
        Check(pool.MarkReturning(tokens[0]), "Completed rental awaits cleanup");
        Check(pool.Returning == 1 && pool.Available == 0, "Cleanup pending still consumes capacity");
        Check(pool.Release(tokens[0]), "Confirmed cleanup restores stock");
        Check(!pool.Release(tokens[0]), "Cannot return one bike twice");
        Check(pool.Available == 1, "Exactly one bike restored");
        Check(pool.TryReserve("replacement", out var replacement), "Returned stock can be borrowed again");
        Check(pool.MarkReturning(tokens[1]), "Unused offer may be reclaimed");
        Check(!pool.MarkRented(tokens[1]), "Returning bike cannot be rented");
        Check(pool.Release(tokens[1]), "Unused offer restores stock after cleanup");
        Check(pool.Release(replacement), "Failed allocation can roll back its reservation");
        Check(pool.Available + pool.Offered + pool.Rented + pool.Returning == 20, "Stock conservation");
        for (var i = 0; i < 1000; i++)
        {
            Check(pool.TryReserve("repeat", out var token), "Reusable provider");
            pool.MarkRented(token);
            pool.MarkReturning(token);
            pool.Release(token);
        }
        Check(pool.Available == 2, "Repeated rentals do not grow the fleet");
        Check(!pool.Release("unknown"), "Unknown return cannot mint stock");
        var circulating = new ProviderInventory(1);
        Check(circulating.TryReserve("rider-a", out var firstLoan), "First rider reserves stored stock");
        Check(circulating.MarkRented(firstLoan), "First rider picks up bike");
        Check(circulating.MarkIdle(firstLoan), "Completed rental becomes available at its parked location");
        Check(circulating.Idle == 1 && circulating.Available == 1 && circulating.Stored == 0, "Returned physical bike counts as available, never as new stored stock");
        Check(!circulating.TryReserve("rider-b", out _), "Cannot mint a source bike while the sole credit is parked elsewhere");
        Check(circulating.TryReserveIdle(firstLoan, "rider-b", out var secondLoan), "Second citizen borrows returned bike");
        Check(secondLoan != firstLoan && circulating.Idle == 0 && circulating.Offered == 1, "Reborrowing gets a distinct rental identity");
        Check(!circulating.TryReserveIdle(firstLoan, "rider-c", out _), "Two citizens cannot reserve the same returned bike");
        Check(circulating.MarkIdle(secondLoan), "Declining a reused bike leaves it available at that location");
        Check(!circulating.MarkIdle(secondLoan), "Cannot return one loan twice");
        Check(circulating.Release(secondLoan), "Native deletion of an idle bike restores stored stock");
        Check(circulating.Stored == 1 && circulating.Idle == 0 && circulating.Available == 1, "Deletion never grows fleet");
        var clock = new OvernightCollectionClock();
        var day = new DateTime(2027, 1, 9);
        Check(!clock.ShouldCollect(day.AddHours(2.9)), "Does not collect before overnight window");
        Check(clock.ShouldCollect(day.AddHours(3)), "Collects at 03:00");
        Check(!clock.ShouldCollect(day.AddHours(3.5)), "No duplicate overnight collection");
        Check(!clock.ShouldCollect(day.AddDays(1).AddHours(5)), "Does not collect during day");
        Check(clock.ShouldCollect(day.AddDays(2).AddHours(4)), "A session first observed at 04:00 can collect");
        clock.Reset();
        Check(clock.ShouldCollect(day.AddDays(2).AddHours(4)), "City load resets overnight schedule");
        var book = new ProviderFleetBook();
        var rack = book.Open("rack:1", 2); var hall = book.Open("hall:1", 452);
        Check(book.Open("rack:1", 452) == rack && rack.Inventory.Capacity == 2, "Refresh cannot reset or grow an existing source");
        Check(book.TryReserve(rack, "shared-citizen", out var rackLoan), "Borrow from a small rack");
        Check(!book.TryReserve(hall, "shared-citizen", out _), "One citizen cannot reserve two source fleets");
        Check(book.TryReserve(hall, "other-citizen", out var hallLoan), "Independent sources lend concurrently");
        Check(rack.Inventory.Available == 1 && hall.Inventory.Available == 451, "Each source consumes its own credit");
        Check(!book.Release(hall, rackLoan), "Wrong source cannot return a credit");
        Check(book.HasBorrower("shared-citizen"), "Failed return retains global borrower reservation");
        Check(book.Release(rack, rackLoan), "Return goes back to originating source");
        Check(!book.Release(rack, rackLoan), "Duplicate return cannot mint supply");
        Check(rack.Inventory.Available == 2 && hall.Inventory.Available == 451, "Return does not alter another source");
        Check(book.TryReserve(hall, "shared-citizen", out _), "After cleanup a citizen can borrow at another station");
        Check(book.Release(hall, hallLoan), "Other concurrent loan remains valid");
        book.Clear();
        Check(!book.Release(hall, hallLoan), "Old session cannot return into a new account");
        Check(book.Open("hall:1", 452).Epoch != hall.Epoch, "City reload gives a new pool identity");
        Check(DistributionPolicy.CanRestoreMissingCredit(false,false,0,1), "Missing rented credit can return without a van");
        Check(DistributionPolicy.CanRestoreMissingCredit(false,false,6,4), "Legacy recovery marker can return without a van");
        Check(!DistributionPolicy.CanRestoreMissingCredit(true,false,1,3), "Visible returned bike must be physically collected");
        Check(!DistributionPolicy.CanRestoreMissingCredit(false,true,2,4), "Unspawned station donor is not a missing bike");
        Check(!DistributionPolicy.CanRestoreMissingCredit(false,false,3,4), "Durable collector loading intent remains owned");
        Check(!DistributionPolicy.CanRestoreMissingCredit(false,false,4,5), "Loaded cargo cannot be refunded");
        var missingBook=new ProviderFleetBook();var missingFleet=missingBook.Open("missing-source",8);
        Check(missingBook.TryReserve(missingFleet,"borrower",out var missingLoan), "Reserve missing-bike fixture");
        Check(missingFleet.Inventory.MarkRented(missingLoan), "Rent missing-bike fixture");
        Check(missingBook.Release(missingFleet,missingLoan)&&missingFleet.Inventory.Stored==8, "Confirmed deletion restores exactly one finite source credit");
        Check(!missingBook.Release(missingFleet,missingLoan)&&missingFleet.Inventory.FleetSize==8, "Duplicate missing callback cannot mint credit");
        Check(missingBook.TryReserve(missingFleet,"borrower",out _), "Reconciliation frees original borrower claim");
        Check(DistributionPolicy.CollectorCapacity(99,true,8)==8,"Small station retains eight-bike van");
        Check(DistributionPolicy.CollectorCapacity(100,true,8)==90,"100-bike station permits a 90-bike articulated collector");
        Check(DistributionPolicy.CollectorCapacity(452,false,8)==8,"Missing native truck falls back to actual van capacity");
        var overflowBook=new ProviderFleetBook();var origin=overflowBook.Open("origin",1);var other=overflowBook.Open("other",1);
        Check(overflowBook.TryReserve(origin,"overflow-rider",out var lost),"Reserve finite missing-bike overflow fixture");
        Check(origin.Inventory.MarkRented(lost),"Ride overflow fixture");
        Check(overflowBook.TryReserveStoredCargo(other,"fill-origin",out var fill),"Reserve donor credit");
        Check(overflowBook.Deliver(other,fill,origin),"Fill source dock while its original bike is rented");
        Check(!overflowBook.ReconcileMissing(origin,lost,origin),"Missing bike cannot overfill its original dock");
        Check(overflowBook.ReconcileMissing(origin,lost,other),"Confirmed missing credit can use another empty dock without a van");
        Check(origin.Inventory.FleetSize+other.Inventory.FleetSize==2&&origin.Inventory.Stored==1&&other.Inventory.Stored==1,"Missing credit transfer preserves fleet and both physical dock limits");
        Check(!overflowBook.ReconcileMissing(origin,lost,other)&&!overflowBook.HasBorrower("overflow-rider"),"Duplicate missing transfer rejected and borrower released");
        Check(overflowBook.TryReserveStoredCargo(other,"cargo-proof",out var cargoProof),"Create actual cargo fixture");
        Check(!overflowBook.ReconcileMissing(other,cargoProof,origin)&&other.Inventory.State(cargoProof)==5,"Missing reconciliation cannot steal cargo");
        Check(DistributionPolicy.ReceivingSlots(30,30,30,0)==0,"Full native rack rejects relief despite empty shared ledger");
        Check(DistributionPolicy.ReceivingSlots(30,30,25,0)==5,"Private parking reduces receiving capacity");
        Check(DistributionPolicy.ReceivingSlots(26,30,25,4)==1,"Inbound vans reserve remaining physical spaces");
        Check(DistributionPolicy.ReceivingSlots(2,30,10,0)==2,"Shared stock dock limit remains binding");
        Check(DistributionPolicy.ReceivingSlots(30,30,31,0)==0,"Native overcapacity cannot attract another delivery");
        var bulkBook=new ProviderFleetBook();var bulkSource=bulkBook.Open("bulk-source",452);var bulkDestination=bulkBook.Open("bulk-destination",326);
        for(var n=0;n<326;n++)Check(bulkBook.TryReserve(bulkDestination,"existing-rental-"+n,out var existingRental)&&bulkDestination.Inventory.MarkRented(existingRental),"Create empty receiving dock without changing fleet");
        Check(bulkDestination.Inventory.TryReserveInbound("heavy-tour",200),"Reserve200 receiving docks");
        var heavyLoans=new string[200];
        for(var n=0;n<200;n++)Check(bulkBook.TryReserveStoredForCollection(bulkSource,"heavy-credit-"+n,out heavyLoans[n])&&bulkBook.MarkCargo(bulkSource,heavyLoans[n]),"Load finite200-bike manifest");
        for(var n=0;n<200;n++)Check(bulkBook.Deliver(bulkSource,heavyLoans[n],bulkDestination,"heavy-tour"),"Deliver each200-bike credit exactly once");
        Check(bulkSource.Inventory.FleetSize+bulkDestination.Inventory.FleetSize==778&&bulkDestination.Inventory.Stored==200,"200-bike delivery preserves allocation and receiving capacity");
        Check(!bulkBook.Deliver(bulkSource,heavyLoans[0],bulkDestination,"heavy-tour"),"Repeated heavy-truck receipt cannot duplicate credit");
        Console.WriteLine($"PASS: {_checks} inventory checks");
    }
}
