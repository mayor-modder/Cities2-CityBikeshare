using System.Collections.Generic;
using System.Linq;
using Game;
using Game.Common;
using Game.Rendering;
using Game.SceneFlow;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace Bikeshareprototype;

// Per-entity overrides affect only our research vehicles, never the shared van material.
public partial class CityBikesPaintSystem : GameSystemBase
{
    private EntityQuery _vans;
    private readonly HashSet<Entity> _painted = new HashSet<Entity>();
    protected override void OnCreate()
    {
        base.OnCreate();
        _vans = GetEntityQuery(ComponentType.ReadOnly<VanProbeVehicle>(), ComponentType.ReadOnly<MeshColor>());
    }
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    { base.OnGamePreload(purpose, mode); _painted.Clear(); }
    protected override void OnUpdate()
    {
        if (GameManager.instance.gameMode != GameMode.Game) return;
        using var vans = _vans.ToEntityArray(Allocator.Temp);
        foreach (var van in vans.Concat(World.GetOrCreateSystemManaged<BikeshareProbeSystem>().SharedBikeEntities))
        {
            if (_painted.Contains(van) || EntityManager.HasComponent<Deleted>(van) || !EntityManager.HasBuffer<MeshColor>(van)) continue;
            _vans.CompleteDependency();
            var colors = new ColorSet(new Color(0.018f, 0.018f, 0.018f, 1));
            var custom = EntityManager.HasBuffer<CustomMeshColor>(van) ? EntityManager.GetBuffer<CustomMeshColor>(van) :
                EntityManager.AddBuffer<CustomMeshColor>(van);
            custom.Clear(); custom.Add(new CustomMeshColor { m_ColorSet = colors });
            EntityManager.SetComponentEnabled<CustomMeshColor>(van, true);
            var mesh = EntityManager.GetBuffer<MeshColor>(van);
            mesh.Clear(); mesh.Add(new MeshColor { m_ColorSet = colors });
            if (!EntityManager.HasComponent<BatchesUpdated>(van)) EntityManager.AddComponent<BatchesUpdated>(van);
            _painted.Add(van);
            Mod.Log.Info("City Bikes black paint applied to " + VanProbeJournal.Key(van));
        }
    }
}
