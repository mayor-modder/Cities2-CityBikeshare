using System;
using System.Collections.Generic;

namespace Bikeshareprototype;

// Session accounts retain their source identity even if a building is removed.
internal sealed class ProviderFleetBook
{
    internal sealed class Fleet
    {
        public string Source { get; }
        public string Epoch { get; }
        public ProviderInventory Inventory { get; }
        public Fleet(string source, int capacity) { Source = source; Epoch = Guid.NewGuid().ToString("N"); Inventory = new ProviderInventory(capacity); }
        public Fleet(string source, string epoch, ProviderInventory inventory) { Source = source; Epoch = epoch; Inventory = inventory; }
    }
    private readonly Dictionary<string, Fleet> _fleets = new Dictionary<string, Fleet>();
    private readonly Dictionary<string, Tuple<Fleet, string>> _loans = new Dictionary<string, Tuple<Fleet, string>>();
    private readonly HashSet<string> _borrowers = new HashSet<string>();
    public Fleet Open(string source, int capacity)
    {
        if (_fleets.TryGetValue(source, out var fleet)) return fleet;
        fleet = new Fleet(source, capacity); _fleets.Add(source, fleet); return fleet;
    }
    public bool HasBorrower(string customer) => _borrowers.Contains(customer);
    public bool MarkCargo(Fleet fleet, string token) => _loans.TryGetValue(token, out var loan) &&
        loan.Item1 == fleet && fleet.Inventory.MarkCargo(token);
    public bool CanDeliverBatch(IReadOnlyList<Tuple<Fleet,string>> cargo,Fleet destination,string reservation)
    {
        if(cargo.Count==0||!_fleets.TryGetValue(destination.Source,out var registered)||registered!=destination||
            destination.Inventory.InboundFor(reservation)<cargo.Count||
            destination.Inventory.DeliverySlotsFor(reservation)<cargo.Count)return false;
        var seen=new HashSet<string>();
        foreach(var item in cargo)
            if(!seen.Add(item.Item2)||!_loans.TryGetValue(item.Item2,out var loan)||loan.Item1!=item.Item1||item.Item1.Inventory.State(item.Item2)!=5)return false;
        return true;
    }
    public bool Deliver(Fleet source, string token, Fleet destination, string reservation = "")
    {
        if (!_loans.TryGetValue(token, out var loan) || loan.Item1 != source ||
            !_fleets.TryGetValue(destination.Source, out var registered) || registered != destination ||
            (reservation.Length == 0 ? !destination.Inventory.CanAcceptDelivery : (!destination.Inventory.HasInbound(reservation) || destination.Inventory.DeliverySlotsFor(reservation)<1)) || !source.Inventory.CompleteDeliveryOut(token)) return false;
        if (reservation.Length > 0) destination.Inventory.ConsumeInbound(reservation);
        destination.Inventory.ReceiveDeliveredBike();
        _loans.Remove(token);
        return true;
    }
    public bool MarkRecoveryHeld(Fleet fleet,string token)
    {
        if(!_loans.TryGetValue(token,out var loan)||loan.Item1!=fleet||!fleet.Inventory.MarkRecoveryHeld(token))return false;
        _borrowers.Remove(loan.Item2);_loans[token]=Tuple.Create(fleet,"");return true;
    }
    public bool MarkHeld(Fleet fleet, string token)
    {
        if (!_loans.TryGetValue(token, out var loan) || loan.Item1 != fleet || !fleet.Inventory.MarkHeld(token)) return false;
        _borrowers.Remove(loan.Item2);
        _loans[token] = Tuple.Create(fleet, "");
        return true;
    }
    public IEnumerable<Fleet> Fleets => _fleets.Values;
    public Fleet Restore(string source, string epoch, ProviderInventorySnapshot state)
    {
        if (_fleets.ContainsKey(source)) throw new ArgumentException("Duplicate saved fleet.");
        var inventory = ProviderInventory.Restore(state);
        foreach (var entry in state.Entries)
            if (_loans.ContainsKey(entry.Token) || (entry.Customer.Length > 0 && _borrowers.Contains(entry.Customer)))
                throw new ArgumentException("Duplicate saved loan or borrower.");
        var fleet = new Fleet(source, epoch, inventory);
        _fleets.Add(source, fleet);
        foreach (var entry in state.Entries)
        {
            _loans.Add(entry.Token, Tuple.Create(fleet, entry.Customer));
            if (entry.Customer.Length > 0) _borrowers.Add(entry.Customer);
        }
        return fleet;
    }
    public bool MarkIdle(Fleet fleet, string token)
    {
        if (!_loans.TryGetValue(token, out var loan) || loan.Item1 != fleet || !fleet.Inventory.MarkIdle(token)) return false;
        _borrowers.Remove(loan.Item2); _loans[token] = Tuple.Create(fleet, ""); return true;
    }
    public bool TryReserveIdle(Fleet fleet, string idle, string customer, out string token)
    {
        token = "";
        if (_borrowers.Contains(customer) || !_loans.TryGetValue(idle, out var loan) || loan.Item1 != fleet ||
            !fleet.Inventory.TryReserveIdle(idle, customer, out token)) return false;
        _loans.Remove(idle); _loans.Add(token, Tuple.Create(fleet, customer)); _borrowers.Add(customer); return true;
    }
    public bool TryReserveStoredForCollection(Fleet fleet, string operation, out string token)
    {
        token = "";
        if (!_fleets.TryGetValue(fleet.Source, out var owned) || owned != fleet || _loans.ContainsKey(operation) ||
            !fleet.Inventory.TryReserveStoredForCollection(operation, out token)) return false;
        _loans.Add(token, Tuple.Create(fleet, "")); return true;
    }
    public bool TryReserveStoredCargo(Fleet fleet, string operation, out string token)
    {
        token = "";
        if (!_fleets.TryGetValue(fleet.Source, out var owned) || owned != fleet || _loans.ContainsKey(operation) ||
            !fleet.Inventory.TryReserveStoredCargo(operation, out token)) return false;
        _loans.Add(token, Tuple.Create(fleet, "")); return true;
    }
    public bool TryReserve(Fleet fleet, string customer, out string token)
    {
        token = "";
        if (!_fleets.TryGetValue(fleet.Source, out var owned) || owned != fleet || _borrowers.Contains(customer) ||
            !fleet.Inventory.TryReserve(customer, out token)) return false;
        _loans.Add(token, Tuple.Create(fleet, customer)); _borrowers.Add(customer); return true;
    }
    public bool Release(Fleet fleet, string token)
    {
        if (!_loans.TryGetValue(token, out var loan) || loan.Item1 != fleet || !fleet.Inventory.Release(token)) return false;
        _loans.Remove(token); _borrowers.Remove(loan.Item2); return true;
    }
    public bool ReconcileMissing(Fleet source,string token,Fleet destination)
    {
        if(!_loans.TryGetValue(token,out var loan)||loan.Item1!=source||
            !_fleets.TryGetValue(destination.Source,out var owned)||owned!=destination||
            source.Inventory.State(token)<0||source.Inventory.State(token)>4)return false;
        if(source==destination)
        {
            if(source.Inventory.State(token)!=0&&source.Inventory.FreeDeliverySlots<=0)return false;
            return Release(source,token);
        }
        if(destination.Inventory.FreeDeliverySlots<=0||!source.Inventory.CompleteMissingOut(token))return false;
        destination.Inventory.ReceiveDeliveredBike();_loans.Remove(token);_borrowers.Remove(loan.Item2);return true;
    }
    // Only completed, custodian-held returns enter this transaction. The destination
    // is persisted in the lease operation; native deletion must precede the credit.
    public bool BeginIndoorReturn(Fleet source,string token,Fleet destination)
    {
        if(!_fleets.TryGetValue(destination.Source,out var registered)||registered!=destination||
            !_loans.TryGetValue(token,out var loan)||loan.Item1!=source||source.Inventory.State(token)!=3)return false;
        var reservation=IndoorReturnPolicy.Reservation(token);
        if(!destination.Inventory.TryReserveInbound(reservation,1))return false;
        if(MarkHeld(source,token))return true;
        destination.Inventory.CancelInbound(reservation);return false;
    }
    public bool RenewIndoorReturn(Fleet source,string token,Fleet destination)
    {
        if(!_fleets.TryGetValue(destination.Source,out var registered)||registered!=destination||
            !_loans.TryGetValue(token,out var loan)||loan.Item1!=source||source.Inventory.State(token)!=4)return false;
        var reservation=IndoorReturnPolicy.Reservation(token);
        return destination.Inventory.InboundFor(reservation)==1||destination.Inventory.TryReserveInbound(reservation,1);
    }
    public bool CompleteIndoorReturn(Fleet source,string token,Fleet destination,bool bikeExists,bool nativeSpace)
    {
        var reservation=IndoorReturnPolicy.Reservation(token);
        if(bikeExists||!nativeSpace||!_fleets.TryGetValue(destination.Source,out var registered)||registered!=destination||
            !_loans.TryGetValue(token,out var loan)||loan.Item1!=source||source.Inventory.State(token)!=4||
            destination.Inventory.InboundFor(reservation)!=1||destination.Inventory.DeliverySlotsFor(reservation)<1)return false;
        if(source==destination)
        {if(!Release(source,token))return false;}
        else
        {
            if(!source.Inventory.CompleteMissingOut(token))return false;
            destination.Inventory.ReceiveDeliveredBike();_loans.Remove(token);_borrowers.Remove(loan.Item2);
        }
        destination.Inventory.CancelInbound(reservation);return true;
    }
    public bool BeginPathReturn(Fleet fleet,string token)
    {
        if(!_fleets.TryGetValue(fleet.Source,out var registered)||registered!=fleet||
            !_loans.TryGetValue(token,out var loan)||loan.Item1!=fleet||fleet.Inventory.State(token)!=3)return false;
        var reservation=PathOnlyReturnPolicy.Reservation(token);
        if(!fleet.Inventory.TryReserveInbound(reservation,1))return false;
        if(MarkHeld(fleet,token))return true;
        fleet.Inventory.CancelInbound(reservation);return false;
    }
    public bool CompletePathReturn(Fleet fleet,string token,bool bikeExists,bool nativeSpace)
    {
        var reservation=PathOnlyReturnPolicy.Reservation(token);
        if(bikeExists||!nativeSpace||fleet.Inventory.State(token)!=4||fleet.Inventory.InboundFor(reservation)!=1||
            fleet.Inventory.DeliverySlotsFor(reservation)<1||!Release(fleet,token))return false;
        fleet.Inventory.CancelInbound(reservation);return true;
    }
    public bool RenewPathReturn(Fleet fleet,string token)
    {
        if(!_fleets.TryGetValue(fleet.Source,out var registered)||registered!=fleet||
            !_loans.TryGetValue(token,out var loan)||loan.Item1!=fleet||fleet.Inventory.State(token)!=4)return false;
        var reservation=PathOnlyReturnPolicy.Reservation(token);
        return fleet.Inventory.InboundFor(reservation)==1||fleet.Inventory.TryReserveInbound(reservation,1);
    }
    public void Clear() { _fleets.Clear(); _loans.Clear(); _borrowers.Clear(); }
}
