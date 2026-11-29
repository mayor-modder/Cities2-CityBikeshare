using System;
using Bikeshareprototype;

internal static class IndoorReturnTests
{
    public static void Run(Action<bool,string> check)
    {
        check(DistributionPolicy.ReceivingSlots(20,60,25,4,30)==1,"Inbound claims, stored stock and parked bikes consume the same space");
        check(DistributionPolicy.ReceivingSlots(20,60,25,0,40)==0,"Legacy excess stock cannot attract more delivery");
        check(DistributionPolicy.ReceivingSlots(20,60,0,0,-1)==0,"Unknown stock fails closed");
        check(DistributionPolicy.ReceivingSlots(60,60,59,0,0)==1,"Converting an existing indoor bike can reserve the place that bike occupies");
        check(DistributionPolicy.ReceivingSlots(60,60,60,0,0)==0,"Another delivery cannot use that place while the native bike remains");
        check(DistributionPolicy.ReceivingSlots(60,60,0,59,0)==1,"A conversion's own claim can be excluded without ignoring other inbound vehicles");
        var book=new ProviderFleetBook();var source=book.Open("source",8);var destination=book.Open("destination",8);
        check(book.TryReserve(source,"rider",out var token)&&book.MarkIdle(source,token),"Journey completion makes a rental idle");
        check(!book.BeginIndoorReturn(source,token,destination),"A full destination cannot reserve an indoor conversion");
        check(book.TryReserve(destination,"away",out var away)&&destination.Inventory.MarkRented(away),"One destination bike is away");
        check(book.BeginIndoorReturn(source,token,destination)&&source.Inventory.Held==1&&destination.Inventory.Inbound==1,"Indoor return holds existing credit and reserves destination");
        check(!book.BeginIndoorReturn(source,token,destination),"Repeated begin cannot duplicate the reservation");
        check(!book.CompleteIndoorReturn(source,token,destination,true,true)&&source.Inventory.Stored==7&&destination.Inventory.Stored==7,"A visible bike cannot also become stored stock");
        check(!book.CompleteIndoorReturn(source,token,destination,false,false),"Changed native capacity retains the held credit");
        var restored=new ProviderFleetBook();var a=restored.Restore(source.Source,source.Epoch,source.Inventory.Snapshot());
        var b=restored.Restore(destination.Source,destination.Epoch,destination.Inventory.Snapshot());
        check(restored.RenewIndoorReturn(a,token,b),"Saved removal intent retains its one receiving claim");
        check(restored.CompleteIndoorReturn(a,token,b,false,true)&&a.Inventory.Stored==7&&b.Inventory.Stored==8&&a.Inventory.FleetSize+b.Inventory.FleetSize==16,"Deletion transfers exactly one existing credit across station accounts");
        check(!restored.CompleteIndoorReturn(a,token,b,false,true)&&b.Inventory.Stored==8&&b.Inventory.Inbound==0,"Duplicate completion after reload cannot mint another bike");
        var stranger=restored.Open("stranger",8);
        check(!restored.CompleteIndoorReturn(a,token,stranger,false,true)&&stranger.Inventory.Stored==8,"An unrelated destination cannot claim a completed or unreserved return");
        check(!restored.RenewIndoorReturn(b,token,a),"Wrong source cannot renew a transfer");
        var selfBook=new ProviderFleetBook();var self=selfBook.Open("self",2);
        check(selfBook.TryReserve(self,"self-rider",out var same)&&selfBook.MarkIdle(self,same)&&selfBook.BeginIndoorReturn(self,same,self),"A completed home-station return reserves its own place");
        self.Inventory.ResizeDockCapacity(3);
        check(selfBook.RenewIndoorReturn(self,same,self)&&selfBook.RenewIndoorReturn(self,same,self)&&self.Inventory.Inbound==1,"Upgrade clears claims but renewal remains idempotent");
        check(selfBook.CompleteIndoorReturn(self,same,self,false,true)&&self.Inventory.Stored==2&&self.Inventory.FleetSize==2,"Same-station completion releases credit without increasing allocation");
        check(selfBook.TryReserve(self,"active",out var active)&&!selfBook.BeginIndoorReturn(self,active,self),"An offered or active rental cannot be removed");
        check(self.Inventory.MarkRented(active)&&!selfBook.BeginIndoorReturn(self,active,self),"Intermediate parked rentals retain their bike");
        check(selfBook.TryReserveStoredCargo(self,"cargo",out var cargo)&&!selfBook.BeginIndoorReturn(self,cargo,self),"Onboard cargo is excluded");
        var heldBook=new ProviderFleetBook();var held=heldBook.Open("held",2);
        check(heldBook.TryReserve(held,"held-rider",out var h)&&heldBook.MarkIdle(held,h)&&heldBook.BeginIndoorReturn(held,h,held),"Return starts with a valid claim");
        held.Inventory.CancelInbound(IndoorReturnPolicy.Reservation(h));
        check(held.Inventory.TryReserveInbound("truck",1)&&!heldBook.RenewIndoorReturn(held,h,held)&&!heldBook.CompleteIndoorReturn(held,h,held,false,true),"A lost claim cannot displace a truck or restore unreserved stock");
        // A receiver can fill after intent is saved. Restoring the reservation
        // never licenses an extra dock; the original held asset remains finite.
        var conflictBook=new ProviderFleetBook();var conflict=conflictBook.Open("conflict",2);
        check(conflictBook.TryReserve(conflict,"returning-rider",out var c)&&conflictBook.MarkIdle(conflict,c)&&conflictBook.BeginIndoorReturn(conflict,c,conflict),"Return claim precedes a competing arrival");
        conflict.Inventory.ReceiveDeliveredBike();
        var reloadedBook=new ProviderFleetBook();var reloaded=reloadedBook.Restore(conflict.Source,conflict.Epoch,conflict.Inventory.Snapshot());
        check(reloadedBook.RenewIndoorReturn(reloaded,c,reloaded)&&!reloadedBook.CompleteIndoorReturn(reloaded,c,reloaded,false,true)&&reloaded.Inventory.Held==1,"Reloading a filled receiver preserves the claim and held credit without overfilling stock");
        check(IndoorReturnPolicy.TryDestination(IndoorReturnPolicy.Operation(b.Epoch),out var epoch)&&epoch==b.Epoch,"Destination epoch round-trips through the existing saved operation field");
        check(!IndoorReturnPolicy.TryDestination("path-only-return",out _)&&!IndoorReturnPolicy.TryDestination("indoor-return:",out _),"Unrelated and incomplete operations are excluded");
    }
}
