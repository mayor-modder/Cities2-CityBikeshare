using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

namespace Bikeshareprototype;

internal sealed class ProviderStation
{
    public Entity Building;
    public string Prefab = "";
    public ProviderFleetBook.Fleet Fleet = null!;
    public readonly List<ProviderPickup> Pickups = new List<ProviderPickup>();
    public bool Ready;
    public bool LegacyQuarantined;
    public ProviderInventory Inventory => Fleet.Inventory;
}

internal sealed class ProviderPickup
{
    public Entity Lane;
    public int Capacity;
    public bool Garage;
    public float3 Position;
}
