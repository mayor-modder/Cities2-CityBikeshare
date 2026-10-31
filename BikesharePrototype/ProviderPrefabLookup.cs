using Game.Prefabs;
using Unity.Entities;
namespace Bikeshareprototype;
public partial class BikeshareProbeSystem
{
    private bool TryResolveProviderPrefab(Entity entity,out PrefabBase prefab)
    {
        prefab=null!;
        if(!Live(entity)||!EntityManager.HasComponent<PrefabRef>(entity))return false;
        var reference=EntityManager.GetComponentData<PrefabRef>(entity);
        if(!Live(reference.m_Prefab)||!EntityManager.HasComponent<PrefabData>(reference.m_Prefab))return false;
        var system=World.GetOrCreateSystemManaged<PrefabSystem>();
        var resolved=OptionalPrefabLookup.Resolve(()=>system.TryGetPrefab<PrefabBase>(reference,out var candidate)?candidate:null);
        if(resolved==null)return false;
        prefab=resolved;return true;
    }
}
