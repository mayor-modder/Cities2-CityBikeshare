using System;
using System.Collections.Generic;
using Colossal.Localization;
using Game;
using Game.Net;
using Game.Prefabs;
using Game.SceneFlow;
using Unity.Collections;
using Unity.Entities;

namespace Bikeshareprototype;

// Copy each standalone bicycle facility before native prefab initialization.
public partial class BikeshareStationPrefabSystem : GameSystemBase
{
    public const string PrefabName = "BikesharePrototype_UndergroundStation";
    public const string SourceName = "BicycleParkingHall03";
    private const string Prefix = "BikesharePrototype_";
    private PrefabSystem _prefabs = null!;
    private EntityQuery _buildings;
    private int _lastPrefabCount = -1;
    private readonly HashSet<string> _registered = new HashSet<string>();
    public static bool IsBikeshare(string name) => name.StartsWith(Prefix, StringComparison.Ordinal);
    public static string VariantName(string source) => source == SourceName ? PrefabName : Prefix + source;

    protected override void OnCreate()
    {
        base.OnCreate();
        _prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
        _buildings = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<BuildingData>());
    }
    protected override void OnUpdate()
    {
        var count = _buildings.CalculateEntityCount();
        if (count == _lastPrefabCount) return;
        _lastPrefabCount = count;
        using var entities = _buildings.ToEntityArray(Allocator.Temp);
        foreach (var entity in entities)
        {
            var source = _prefabs.GetPrefab<BuildingPrefab>(entity);
            if (IsBikeshare(source.name) || _registered.Contains(source.name) || source.Has<ServiceUpgrade>()) continue;
            var facility = source.GetComponent<ParkingFacility>();
            var space = source.GetComponent<ParkingSpace>();
            var bicycleOnly = facility != null && facility.m_RoadTypes == RoadTypes.Bicycle;
            bicycleOnly |= space != null && space.m_RoadType == RoadTypes.Bicycle;
            if (!bicycleOnly) continue;
            var name = VariantName(source.name);
            var clone = (BuildingPrefab)source.Clone(name);
            clone.Remove<ObsoleteIdentifiers>();
            if (!_prefabs.AddPrefab(clone)) throw new InvalidOperationException("Could not register " + name);
            _registered.Add(source.name);
            var localization = GameManager.instance.localizationManager;
            if (!localization.activeDictionary.TryGetValue($"Assets.NAME[{source.name}]", out var label)) label = source.name;
            var labels = new MemorySource(new Dictionary<string, string>
            {
                [$"Assets.NAME[{name}]"] = "Bikeshare - " + label,
                [$"Assets.DESCRIPTION[{name}]"] = "A shared bicycle supply for nearby travelers. Borrow a bike, keep it through intermediate stops, and finish the rental at home."
            });
            foreach (var locale in localization.GetSupportedLocales()) localization.AddSource(locale, labels);
            Mod.Log.Info($"Registered {name} from {source.name} ({clone.m_LotWidth}x{clone.m_LotDepth} cells).");
        }
    }
}
