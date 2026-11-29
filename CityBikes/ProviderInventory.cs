using System;
using System.Collections.Generic;

namespace Bikeshareprototype;

// One fleet credit is either stored or attached to an offered, rented, returning, or idle bike.
internal sealed class ProviderInventory
{
    private sealed class Entry
    {
        public string Customer = "";
        public int State; // 0 offered, 1 rented, 2 cleanup pending, 3 idle parked, 4 held for collection
    }
    private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
    private readonly Dictionary<string, int> _inbound = new Dictionary<string, int>();
    private readonly HashSet<string> _customers = new HashSet<string>();
    private int _deliveredBalance;
    public uint LedgerRevision { get; private set; }
    public int Capacity { get; private set; }
    public int Stored => FleetSize - _entries.Count;
    public int Idle => Count(3);
    public int Available => Stored + Idle;
    public int Offered => Count(0);
    public int Rented => Count(1);
    public int Returning => Count(2) + Held + Cargo;
    public int CleanupPending => Count(2);
    public int Held => Count(4);
    public int Cargo => Count(5);
    public int FleetSize => Capacity + _deliveredBalance;
    public int Inbound { get { var n = 0; foreach (var v in _inbound.Values) n += v; return n; } }
    public int FreeDeliverySlots => DeliverySlotsFor("");
    public int DeliverySlotsFor(string operation) => Math.Max(0, Capacity - Stored - Offered - (Inbound - InboundFor(operation)));
    public bool HasDockForDelivery => Stored + Offered < Capacity;
    public bool CanAcceptDelivery => FreeDeliverySlots > 0;
    public bool TryReserveInbound(string operation, int count)
    {
        if (string.IsNullOrEmpty(operation) || count < 1 || count > FreeDeliverySlots || _inbound.ContainsKey(operation)) return false;
        _inbound.Add(operation, count); return true;
    }
    public bool ResizeInbound(string operation,int count)
    {
        if(!HasInbound(operation)||count<1||count>DeliverySlotsFor(operation))return false;
        _inbound[operation]=count;return true;
    }
    public void CancelInbound(string operation) => _inbound.Remove(operation);
    public int InboundFor(string operation) => _inbound.TryGetValue(operation,out var count)?count:0;
    public bool HasInbound(string operation) => _inbound.TryGetValue(operation, out var count) && count > 0;
    internal bool ConsumeInbound(string operation)
    {
        if (!HasInbound(operation)) return false;
        if (--_inbound[operation] == 0) _inbound.Remove(operation);
        return true;
    }
    public int State(string token) => _entries.TryGetValue(token, out var entry) ? entry.State : -1;
    public bool TryReserveStoredCargo(string operation, out string token)
    {
        token = operation;
        if (string.IsNullOrEmpty(operation) || Stored <= 0 || _entries.ContainsKey(token)) return false;
        _entries.Add(token, new Entry { State = 5 }); LedgerRevision++; return true;
    }
    public bool TryReserveStoredForCollection(string operation, out string token)
    {
        token = operation;
        if (string.IsNullOrEmpty(operation) || Stored <= 0 || _entries.ContainsKey(token)) return false;
        _entries.Add(token, new Entry { State = 4 }); LedgerRevision++; return true;
    }
    public ProviderInventorySnapshot Snapshot()
    {
        var snapshot = new ProviderInventorySnapshot { Capacity = Capacity, Balance = _deliveredBalance };
        foreach (var pair in _entries) snapshot.Entries.Add(new ProviderInventoryEntry { Token = pair.Key, Customer = pair.Value.Customer, State = pair.Value.State });
        foreach (var pair in _inbound) snapshot.Inbound.Add(new ProviderInboundEntry { Operation = pair.Key, Count = pair.Value });
        return snapshot;
    }
    public static ProviderInventory Restore(ProviderInventorySnapshot snapshot)
    {
        var result = new ProviderInventory(snapshot.Capacity) { _deliveredBalance = snapshot.Balance };
        if (result.FleetSize < 0 || snapshot.Entries.Count > result.FleetSize) throw new ArgumentException("Invalid saved fleet balance.");
        foreach (var entry in snapshot.Entries)
        {
            if (string.IsNullOrEmpty(entry.Token) || result._entries.ContainsKey(entry.Token) || entry.State < 0 || entry.State > 5 ||
                (entry.State <= 1 && string.IsNullOrEmpty(entry.Customer)) ||
                (entry.Customer.Length > 0 && !result._customers.Add(entry.Customer)))
                throw new ArgumentException("Invalid saved inventory entry.");
            result._entries.Add(entry.Token, new Entry { Customer = entry.Customer, State = entry.State });
        }
        foreach (var entry in snapshot.Inbound)
        {
            // A borrower can return while a van is en route. Preserve the claim across save;
            // arrival must recheck actual capacity and reroute rather than fail to load the save.
            if (string.IsNullOrEmpty(entry.Operation) || entry.Count < 1 || entry.Count > result.Capacity ||
                result._inbound.ContainsKey(entry.Operation) || result.Inbound + entry.Count > result.Capacity)
                throw new ArgumentException("Invalid saved inbound capacity.");
            result._inbound.Add(entry.Operation, entry.Count);
        }
        return result;
    }
    public bool MarkCargo(string token)
    {
        if (!_entries.TryGetValue(token, out var entry) || entry.State != 4) return false;
        entry.State = 5;
        LedgerRevision++;
        return true;
    }
    internal bool CompleteDeliveryOut(string token)
    {
        if (!_entries.TryGetValue(token, out var entry) || entry.State != 5) return false;
        _entries.Remove(token);
        _deliveredBalance--;
        LedgerRevision++;
        return true;
    }
    internal bool CompleteMissingOut(string token)
    {
        if(!_entries.TryGetValue(token,out var entry)||entry.State<0||entry.State>4||!Release(token))return false;
        _deliveredBalance--;return true;
    }
    internal void ReceiveDeliveredBike()
    {
        _deliveredBalance++;
        LedgerRevision++;
    }
    // Missing physical assets retain credit even when offered again or awaiting old cleanup.
    public bool MarkRecoveryHeld(string token)
    {
        if(!_entries.TryGetValue(token,out var entry)||entry.State<0||entry.State>3)return false;
        _customers.Remove(entry.Customer);entry.Customer="";entry.State=4;LedgerRevision++;return true;
    }
    public bool MarkHeld(string token)
    {
        if (!_entries.TryGetValue(token, out var entry) || (entry.State != 1 && entry.State != 3)) return false;
        _customers.Remove(entry.Customer);
        entry.Customer = "";
        entry.State = 4;
        LedgerRevision++;
        return true;
    }

    public ProviderInventory(int capacity)
    {
        if (capacity < 1 || capacity > 65535) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        LedgerRevision++;
    }
    public void ResizeDockCapacity(int capacity)
    {
        if (capacity < 1 || capacity > 65535) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (capacity == Capacity) return;
        _deliveredBalance += Capacity - capacity;
        Capacity = capacity;
        // Tours re-reserve against the new physical limit. The cargo itself is untouched.
        _inbound.Clear();
    }
    private int Count(int state)
    {
        var count = 0;
        foreach (var entry in _entries.Values) if (entry.State == state) count++;
        return count;
    }
    public bool TryReserve(string customer, out string token)
    {
        token = "";
        if (string.IsNullOrEmpty(customer) || Stored == 0 || _customers.Contains(customer)) return false;
        token = Guid.NewGuid().ToString("N");
        _entries.Add(token, new Entry { Customer = customer });
        _customers.Add(customer);
        LedgerRevision++;
        return true;
    }
    public bool MarkIdle(string token)
    {
        if (!_entries.TryGetValue(token, out var entry) || (entry.State != 0 && entry.State != 1 && entry.State != 4)) return false;
        _customers.Remove(entry.Customer);
        entry.Customer = "";
        entry.State = 3;
        LedgerRevision++;
        return true;
    }
    public bool TryReserveIdle(string idleToken, string customer, out string token)
    {
        token = "";
        if (string.IsNullOrEmpty(customer) || _customers.Contains(customer) ||
            !_entries.TryGetValue(idleToken, out var entry) || entry.State != 3) return false;
        _entries.Remove(idleToken);
        token = Guid.NewGuid().ToString("N");
        entry.Customer = customer;
        entry.State = 0;
        _entries.Add(token, entry);
        _customers.Add(customer);
        LedgerRevision++;
        return true;
    }
    public bool MarkRented(string token)
    {
        if (!_entries.TryGetValue(token, out var entry) || entry.State != 0) return false;
        entry.State = 1;
        LedgerRevision++;
        return true;
    }
    public bool MarkReturning(string token)
    {
        if (!_entries.TryGetValue(token, out var entry) || entry.State == 2 || entry.State >= 4) return false;
        entry.State = 2;
        LedgerRevision++;
        return true;
    }
    public bool Release(string token)
    {
        if (!_entries.TryGetValue(token, out var entry) || entry.State == 5) return false;
        _customers.Remove(entry.Customer);
        _entries.Remove(token);
        LedgerRevision++;
        return true;
    }
}

[Serializable]
internal sealed class ProviderInventorySnapshot
{
    public int Capacity, Balance;
    public List<ProviderInventoryEntry> Entries = new List<ProviderInventoryEntry>();
    public List<ProviderInboundEntry> Inbound = new List<ProviderInboundEntry>();
}
[Serializable]
internal sealed class ProviderInventoryEntry { public string Token = "", Customer = ""; public int State; }
[Serializable]
internal sealed class ProviderInboundEntry { public string Operation = ""; public int Count; }
