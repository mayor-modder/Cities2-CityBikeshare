using System;
using Bikeshareprototype;

internal static class StationAvailabilityTests
{
    public static void Run(Action<bool,string> check)
    {
        var legacy=new ProviderInventory(452);
        check(legacy.TryReserve("existing-rider",out var loan)&&legacy.MarkRented(loan),"Existing rental before parking split");
        check(legacy.TryReserveStoredForCollection("loaded",out var cargo)&&legacy.MarkCargo(cargo),"Existing cargo before parking split");
        legacy.ResizeDockCapacity(400);
        check(legacy.Capacity==400&&legacy.FleetSize==452&&legacy.Rented==1&&legacy.Cargo==1&&legacy.Stored==450,"Indoor resize preserves every old credit, rental and loaded bike");
        check(legacy.FreeDeliverySlots==0,"Over-capacity legacy fleet blocks additional deliveries while lending continues");
        var restored=ProviderInventory.Restore(legacy.Snapshot());restored.ResizeDockCapacity(400);
        check(restored.FleetSize==452&&restored.Rented==1&&restored.Cargo==1,"Split survives save reload and repeated refresh without minting or losing bikes");
        check(new ProviderInventory(400).FleetSize==400,"New indoor fleet omits outdoor slots");
        var returns=new[]
        {
            new StationReturnAvailability("here",1,true,true),
            new StationReturnAvailability("here",1,true,true), // repeated lane/index entry
            new StationReturnAvailability("away",1,true,false),
            new StationReturnAvailability("reserved",0,true,true),
            new StationReturnAvailability("collecting",2,true,true),
            new StationReturnAvailability("cargo",4,true,true),
            new StationReturnAvailability("missing",1,false,true)
        };
        check(StationAvailability.Count(0,returns)==1,"Zero stored stock still shows the one intact unreserved shared return physically here");
        check(StationAvailability.Count(3,returns)==4,"Available counter combines stored stock and on-site returns exactly once");
        check(StationAvailability.Count(3,Array.Empty<StationReturnAvailability>())==3,"Native private parking and returned bikes at other stations do not inflate supply");
        check(StationAvailability.Count(0,new[]{new StationReturnAvailability("just-borrowed",0,true,true)})==0,"A cached return disappears from availability as soon as another rider reserves it");
    }
}
