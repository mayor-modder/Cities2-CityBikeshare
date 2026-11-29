using System;
using System.Collections.Generic;
using Colossal.Localization;
using Game;
using Game.Common;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.SceneFlow;
using Unity.Collections;
using Unity.Entities;

namespace Bikeshareprototype;

public struct VanProbeVehicle : IComponentData { public int SessionToken; }
public struct VanProbePathRequest : IComponentData { public int SessionToken; }

// Only supplies the probe identity and generic path-result data. No native service AI identity.
public sealed class VanProbeVehicleComponent : ComponentBase
{
    public override void GetPrefabComponents(HashSet<ComponentType> components) { }
    public override void GetArchetypeComponents(HashSet<ComponentType> components)
    {
        if (!components.Contains(ComponentType.ReadWrite<Moving>())) return;
        components.Add(ComponentType.ReadWrite<VanProbeVehicle>());
        components.Add(ComponentType.ReadWrite<PathInformation>());
    }
}

public partial class VanProbePrefabSystem : GameSystemBase
{
    public const string PrefabName = "BikesharePrototype_EmptyVanProbe";
    private PrefabSystem _prefabs = null!;
    private EntityQuery _cars;
    private bool _registered;
    private int _loggedCount = -1;
    private static readonly HashSet<string> ServiceComponents = new HashSet<string>(StringComparer.Ordinal)
    {
        "PostVan", "DeliveryTruck", "GarbageTruck", "MaintenanceVehicle", "PersonalCar",
        "Taxi", "PublicTransport", "PoliceCar", "Ambulance", "Hearse", "FireEngine",
        "WorkVehicle", "WorkCar", "TransportVehicle", "RoadMaintenanceVehicle", "CarTractor", "CarTrailer",
        "ObsoleteIdentifiers"
    };

    protected override void OnCreate()
    {
        base.OnCreate();
        _prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
        _cars = GetEntityQuery(ComponentType.ReadOnly<CarData>(), ComponentType.ReadOnly<ObjectData>(),
            ComponentType.ReadOnly<PrefabData>());
    }

    protected override void OnUpdate()
    {
        if (_registered) return;
        using var entities = _cars.ToEntityArray(Allocator.Temp);
        var candidates = new List<string>();
        foreach (var entity in entities)
        {
            var source = _prefabs.GetPrefab<CarPrefab>(entity);
            if (source == null || !source.isBuiltin) continue;
            var localization = GameManager.instance.localizationManager;
            if (!localization.activeDictionary.TryGetValue($"Assets.NAME[{source.name}]", out var label)) label = source.name;
            if (source.name.IndexOf("Van", StringComparison.OrdinalIgnoreCase) >= 0) candidates.Add(source.name + " = " + label);
            // Both native delivery vans localize to "Delivery Van" in 1.6.2f1, without a number.
            // The North American native asset is the next unbranded candidate, pending visual confirmation.
            if (!IsRequestedVan(source.name) && !IsRequestedVan(label) && source.name != "NA_DeliveryVan01") continue;
            var clone = (CarPrefab)source.Clone(PrefabName);
            foreach (var component in new List<ComponentBase>(clone.components))
                if (ServiceComponents.Contains(component.GetType().Name))
                    clone.Remove(component.GetType());
            clone.AddOrGetComponent<VanProbeVehicleComponent>();
            if (!_prefabs.AddPrefab(clone))
                throw new InvalidOperationException("Could not register isolated van probe prefab.");
            _registered = true;
            var labels = new MemorySource(new Dictionary<string, string>
            {
                [$"Assets.NAME[{PrefabName}]"] = "City Bikes Distribution Van",
                [$"Assets.DESCRIPTION[{PrefabName}]"] = "City Bikes fleet vehicle for collecting and delivering shared bicycles and scooters."
            });
            foreach (var locale in localization.GetSupportedLocales()) localization.AddSource(locale, labels);
            Mod.Log.Info("Registered City Bikes distribution van from " + source.name + " (" + label + "); no postal/delivery/maintenance AI.");
            break;
        }
        if (!_registered && _loggedCount != entities.Length)
        {
            _loggedCount = entities.Length;
            Mod.Log.Info("Waiting for Generic Delivery Van 2. Loaded van candidates: " + string.Join("; ", candidates));
        }
    }

    private static bool IsRequestedVan(string value)
    {
        var key = value.Replace(" ", "").Replace("_", "").ToLowerInvariant().Replace("van02", "van2");
        return key == "genericdeliveryvan2" || key == "deliveryvan2";
    }

    public bool TryGetReadyPrefab(out Entity entity)
    {
        entity = Entity.Null;
        using var prefabs = _cars.ToEntityArray(Allocator.Temp);
        foreach (var candidate in prefabs)
            if (_prefabs.GetPrefab<PrefabBase>(candidate).name == PrefabName)
            {
                if (!EntityManager.HasComponent<ObjectGeometryData>(candidate)) return false;
                entity = candidate;
                return true;
            }
        return false;
    }
}
