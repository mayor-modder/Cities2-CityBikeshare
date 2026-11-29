using System;
using Bikeshareprototype;

internal static class PathOnlyReturnTests
{
    public static void Run(Action<bool,string> check)
    {
        check(PathOnlyReturnPolicy.CanBegin(1,false,true,LoadingAccess.Unreachable,true,1,1),"Finished idle path-only rental returns immediately when its home has room");
        check(PathOnlyReturnPolicy.CanCheck(100,1000,0,true),"Fresh journey completion bypasses an earlier rack-check cooldown");
        check(!PathOnlyReturnPolicy.CanCheck(100,1000,0,false)&&PathOnlyReturnPolicy.CanCheck(1000,1000,0,false),"Existing idle racks respect scan cooldowns until the next check");
        check(!PathOnlyReturnPolicy.CanCheck(100,0,16,true),"Completion bursts remain bounded to sixteen loading-access scans per update");
        foreach(var state in new[]{0,2,3,4,5,6})
            check(!PathOnlyReturnPolicy.CanBegin(state,false,true,LoadingAccess.Unreachable,true,1,1),"Active, collection-reserved, cargo and recovery assets cannot auto-return");
        check(!PathOnlyReturnPolicy.CanBegin(1,true,true,LoadingAccess.Unreachable,true,1,1),"Donor station stock cannot auto-return");
        check(!PathOnlyReturnPolicy.CanBegin(1,false,false,LoadingAccess.Unreachable,true,1,1),"Ownership, legal parking and emptiness must be intact");
        check(!PathOnlyReturnPolicy.CanBegin(1,false,true,LoadingAccess.Unknown,true,1,1),"Unknown parking access is not proof of path-only parking");
        check(!PathOnlyReturnPolicy.CanBegin(1,false,true,LoadingAccess.Reachable,true,1,1),"Connected loading access retains normal physical collection");
        check(!PathOnlyReturnPolicy.CanBegin(1,false,true,LoadingAccess.Unreachable,false,1,1),"Removed or unavailable home keeps its parked rental");
        check(!PathOnlyReturnPolicy.CanBegin(1,false,true,LoadingAccess.Unreachable,true,0,1)&&!PathOnlyReturnPolicy.CanBegin(1,false,true,LoadingAccess.Unreachable,true,1,0),"Shared and native home capacity both gate removal");

        check(PathOnlyReturnPolicy.Classify(false,false)==LoadingAccess.Unknown,"Incomplete road data or a capped search defers return");
        check(PathOnlyReturnPolicy.Classify(false,true)==LoadingAccess.Unreachable,"A complete failed access check permits immediate return");
        check(PathOnlyReturnPolicy.Classify(true,false)==LoadingAccess.Reachable,"A verified loading stop always retains collection");

        var book=new ProviderFleetBook();var home=book.Open("home",8);
        check(book.TryReserve(home,"rider",out var token)&&home.Inventory.Stored==7,"One bike leaves home");
        check(book.MarkIdle(home,token),"Completed journey releases rider for reuse");
        check(book.BeginPathReturn(home,token)&&home.Inventory.Held==1&&home.Inventory.Idle==0&&home.Inventory.Stored==7&&home.Inventory.Inbound==1,"Removal intent holds one credit and reserves exactly one home slot");
        check(!book.BeginPathReturn(home,token)&&home.Inventory.Inbound==1,"Repeated begin cannot reserve another home slot");
        check(!book.CompletePathReturn(home,token,true,true)&&home.Inventory.Stored==7,"Visible bike cannot become available station stock");
        check(!book.CompletePathReturn(home,token,false,false)&&home.Inventory.Held==1,"Native home capacity change keeps the deleted bike credit held");

        var restored=new ProviderFleetBook();var restoredHome=restored.Restore("home",home.Epoch,home.Inventory.Snapshot());
        check(!restored.CompletePathReturn(restoredHome,token,true,true)&&restoredHome.Inventory.Inbound==1,"Save/load retains removal reservation while native entity still exists");
        check(restored.CompletePathReturn(restoredHome,token,false,true)&&restoredHome.Inventory.Stored==8&&restoredHome.Inventory.Held==0&&restoredHome.Inventory.Inbound==0&&restoredHome.Inventory.FleetSize==8,"Observed deletion restores exactly one home credit and releases its inbound claim after reload");
        check(!restored.CompletePathReturn(restoredHome,token,false,true)&&restoredHome.Inventory.Stored==8,"Duplicate completion cannot mint another bike");

        var other=book.Open("other",8);
        check(!book.CompletePathReturn(other,token,false,true)&&other.Inventory.Stored==8,"Wrong home cannot claim the returning credit");
        check(book.TryReserve(home,"active-rider",out var active)&&!book.BeginPathReturn(home,active),"An unfinished rental is not eligible for intentional deletion");
        check(book.TryReserveStoredCargo(home,"cargo",out var cargo)&&!book.BeginPathReturn(home,cargo)&&!book.CompletePathReturn(home,cargo,false,true),"Automatic returns never consume cargo");

        var fullBook=new ProviderFleetBook();var full=fullBook.Open("full",1);
        var claimed=book.Open("contested",8);
        var remote=new string[3];
        for(var i=0;i<3;i++)check(book.TryReserve(claimed,"idle-"+i,out remote[i])&&book.MarkIdle(claimed,remote[i]),"Prepare an idle bike");
        check(claimed.Inventory.TryReserveInbound("delivery",2)&&book.BeginPathReturn(claimed,remote[0])&&
            book.TryReserveIdle(claimed,remote[1],"new-rider",out _),"A remote offer uses the remaining shared slot");
        check(!book.CompletePathReturn(claimed,remote[0],false,true)&&claimed.Inventory.Stored==5&&claimed.Inventory.InboundFor("delivery")==2,
            "A path return preserves the whole-load claim and its own held credit when shared space disappears");
        check(fullBook.TryReserve(full,"last-rider",out var last)&&fullBook.MarkIdle(full,last)&&full.Inventory.TryReserveInbound("van",1),"Van can claim the last free home dock");
        check(!fullBook.BeginPathReturn(full,last)&&full.Inventory.Idle==1&&full.Inventory.Inbound==1,"An inbound van's capacity claim keeps the bike idle at its path rack");

        var resizedBook=new ProviderFleetBook();var resized=resizedBook.Open("upgraded",8);
        check(resizedBook.TryReserve(resized,"upgrade-rider",out var upgraded)&&resizedBook.MarkIdle(resized,upgraded)&&resizedBook.BeginPathReturn(resized,upgraded),"Removal starts before a station upgrade");
        resized.Inventory.ResizeDockCapacity(9);
        check(resized.Inventory.Held==1&&resized.Inventory.Inbound==0,"Native capacity refresh retains held credit while invalidating old inbound claims");
        check(resized.Inventory.TryReserveInbound("van",2)&&!resizedBook.RenewPathReturn(resized,upgraded),"Renewal cannot displace another vehicle's receiving claim");
        resized.Inventory.CancelInbound("van");
        check(resizedBook.RenewPathReturn(resized,upgraded)&&resizedBook.RenewPathReturn(resized,upgraded)&&resized.Inventory.Inbound==1,"Pending intent renews one home slot idempotently after native capacity change");
        check(resizedBook.CompletePathReturn(resized,upgraded,false,true)&&resized.Inventory.Stored==8&&resized.Inventory.Inbound==0&&resized.Inventory.FleetSize==8,"Upgrade cannot strand the removed finite credit or mint allocation");
    }
}
