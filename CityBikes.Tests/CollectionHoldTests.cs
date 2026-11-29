using System;
using Bikeshareprototype;

internal static class CollectionHoldTests
{
    public static void Run(Action<bool, string> check)
    {
        TestDelivery(check);
        var book = new ProviderFleetBook();
        var source = book.Open("source", 2);
        var other = book.Open("other", 3);
        check(book.TryReserve(source, "rider", out var token), "Reserve a collection candidate");
        check(!book.MarkHeld(source, token), "An uncollected offer is not a completed rental");
        check(source.Inventory.MarkRented(token), "Collection candidate has been ridden");
        check(!book.MarkHeld(other, token), "Wrong station cannot detach a borrower");
        check(book.HasBorrower("rider"), "Wrong-source transition leaves borrower reserved");
        check(book.MarkHeld(source, token), "Completed rental can remain physically held without restoring stock");
        check(!book.HasBorrower("rider"), "A finished rider is free to borrow again");
        check(source.Inventory.Available == 1 && source.Inventory.Held == 1 && source.Inventory.Rented == 0,
            "Held bike consumes exactly one source credit");
        check(!book.MarkHeld(source, token), "Repeated handoff cannot duplicate a held credit");
        check(!source.Inventory.MarkRented(token) && !source.Inventory.MarkReturning(token),
            "Held bike cannot reenter ordinary rental or automatic cleanup");
        check(book.TryReserve(source, "rider", out var next), "Same rider can borrow another source bike after handoff");
        check(!book.TryReserve(other, "rider", out _), "New active loan still prevents concurrent cross-station borrowing");
        check(!book.Release(other, token), "Another station cannot release held source stock");
        check(book.Release(source, token), "Explicit confirmed cleanup can release the held credit");
        check(book.HasBorrower("rider"), "Releasing the old held bike cannot release the rider's new loan");
        check(!book.Release(source, token), "Held credit cannot be restored twice");
        check(source.Inventory.Available == 1 && source.Inventory.Offered == 1 && source.Inventory.Held == 0,
            "Cleanup conserves the source's finite fleet");
        check(book.Release(source, next), "New independent loan remains valid");
        check(source.Inventory.Available == 2 && other.Inventory.Available == 3,
            "No transfer or collection can be inferred from custody alone");
    }

    private static void TestDelivery(Action<bool, string> check)
    {
        var book = new ProviderFleetBook();
        var a = book.Open("a", 2); var b = book.Open("b", 1);
        check(book.TryReserve(a, "first", out var bike), "Delivery starts as one source loan");
        a.Inventory.MarkRented(bike);
        check(!book.MarkCargo(a, bike), "A riding bike cannot become cargo");
        book.MarkHeld(a, bike);
        check(!book.Deliver(a, bike, b), "Retained bike is not delivered cargo");
        check(book.MarkCargo(a, bike), "Confirmed physical loading moves one held credit into cargo");
        check(!book.MarkCargo(a, bike), "Cargo loading is exactly once");
        check(a.Inventory.Stored == 1 && a.Inventory.Cargo == 1 && a.Inventory.FleetSize == 2,
            "Loading restores no source stock");
        check(!book.Release(a, bike), "Lost van or ordinary cleanup cannot turn cargo into source stock");
        check(!book.Deliver(a, bike, b), "Full destination refuses delivery without losing cargo");
        check(a.Inventory.Cargo == 1 && b.Inventory.Available == 1, "Rejected delivery conserves cargo and destination");
        check(book.TryReserve(b, "second", out var elsewhere), "Destination bike leaves storage");
        b.Inventory.MarkRented(elsewhere);
        check(book.Deliver(a, bike, b), "Delivered bike can replenish another station's empty storage");
        check(a.Inventory.Stored == 1 && a.Inventory.FleetSize == 1 && a.Inventory.Cargo == 0,
            "Source exports the delivered allocation without receiving a spare credit");
        check(b.Inventory.Stored == 1 && b.Inventory.FleetSize == 2 && b.Inventory.Rented == 1,
            "Destination receives exactly one available bike while its original rider remains out");
        check(a.Inventory.FleetSize + b.Inventory.FleetSize == 3, "Cross-station delivery conserves network fleet");
        check(!book.Deliver(a, bike, b), "Duplicate delivery cannot mint stock");
        check(book.HasBorrower("second"), "Delivery cannot release an unrelated destination rider");
        check(book.TryReserve(b, "third", out _), "New rider can borrow delivered stock");
        check(b.Inventory.Available == 0 && b.Inventory.Offered == 1 && b.Inventory.Rented == 1,
            "Borrowing delivery consumes its sole credit");
    }
}
