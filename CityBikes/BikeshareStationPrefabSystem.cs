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

// Register the enclosed City Bikes catalog before native prefab initialization.
public partial class BikeshareStationPrefabSystem : GameSystemBase
{
    public const string PrefabName = "BikesharePrototype_UndergroundStation";
    public const string SourceName = "BicycleParkingHall03";
    private const string Prefix = "BikesharePrototype_";
    private PrefabSystem _prefabs = null!;
    private EntityQuery _buildings;
    private int _lastPrefabCount = -1;
    private readonly HashSet<string> _registered = new HashSet<string>();
    private readonly List<BuildingPrefab> _variants = new List<BuildingPrefab>();
    internal FixedList128Bytes<Entity> RegisteredEntities()
    {
        var entities = new FixedList128Bytes<Entity>();
        foreach (var variant in _variants)
            if (_prefabs.TryGetEntity(variant,out var entity)) entities.Add(entity);
        return entities;
    }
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
        CityBikesMenuArtwork.TryRegister();
        var count = _buildings.CalculateEntityCount();
        if (count == _lastPrefabCount) return;
        _lastPrefabCount = count;
        using var entities = _buildings.ToEntityArray(Allocator.Temp);
        foreach (var entity in entities)
        {
            var source = _prefabs.GetPrefab<BuildingPrefab>(entity);
            if (!CityBikesStationCatalog.TryGet(source.name,out var station) || _registered.Contains(source.name) || source.Has<ServiceUpgrade>()) continue;
            var facility = source.GetComponent<ParkingFacility>();
            var space = source.GetComponent<ParkingSpace>();
            var bicycleOnly = facility != null && facility.m_RoadTypes == RoadTypes.Bicycle;
            bicycleOnly |= space != null && space.m_RoadType == RoadTypes.Bicycle;
            if (!bicycleOnly) continue;
            var name = station.PrefabName;
            var clone = (BuildingPrefab)source.Clone(name);
            clone.Remove<ObsoleteIdentifiers>();
            var ui=clone.GetComponent<UIObject>();
            if(ui==null)ui=clone.AddComponent<UIObject>();
            ui.m_Icon=station.IconUri;ui.m_Priority=station.MenuOrder;
            if (!_prefabs.AddPrefab(clone)) throw new InvalidOperationException("Could not register " + name);
            _registered.Add(source.name);
            _variants.Add(clone);
            var localization = GameManager.instance.localizationManager;
            var labels = new MemorySource(new Dictionary<string, string>
            {
                [$"Assets.NAME[{name}]"] = station.DisplayName,
                [$"Assets.DESCRIPTION[{name}]"] = station.Description
            });
            foreach (var locale in localization.GetSupportedLocales()) localization.AddSource(locale, labels);
            Mod.Log.Info($"Registered {name} from {source.name} ({clone.m_LotWidth}x{clone.m_LotDepth} cells).");
        }
    }
}
