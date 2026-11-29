using Colossal.Logging;
using Game;
using Game.Modding;
using Game.Prefabs;
using Game.SceneFlow;


namespace Bikeshareprototype;

public class Mod : IMod
{
    public static CityBikesSettings? Settings;
    public static ILog Log = LogManager.GetLogger("CityBikes").SetShowsErrorsInUI(false);



    public void OnLoad(UpdateSystem updateSystem)
    {
        CityBikesDiagnostics.Initialize(System.IO.Path.Combine(UnityEngine.Application.persistentDataPath,
            "ModsSettings", "BikesharePrototype", "support-diagnostics.txt"), message=>Log.Warn(message));
        Log.Info("City Bikes shared mobility service loaded.");
        if(GameManager.instance.modManager.TryGetExecutableAsset(this,out var executable))
            CityBikesMenuArtwork.Configure(executable.path,executable.isLocal);
        CityBikesMenuArtwork.TryRegister();
        Settings = new CityBikesSettings(this); Settings.RegisterInOptionsUI(); Settings.AddLocale();
        updateSystem.UpdateBefore<StationGarageAccessSystem, Game.Pathfind.PathfindQueueSystem>(SystemUpdatePhase.MainLoop);
        updateSystem.UpdateBefore<RackReturnPathSystem, Game.Simulation.PathfindSetupSystem>(SystemUpdatePhase.MainLoop);
        updateSystem.UpdateBefore<SharedRentalSection, Game.UI.InGame.SelectedInfoUISystem>(SystemUpdatePhase.UIUpdate);
        updateSystem.UpdateBefore<BikeInventorySection, Game.UI.InGame.SelectedInfoUISystem>(SystemUpdatePhase.UIUpdate);
        updateSystem.UpdateBefore<BikeshareStationPrefabSystem, PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
        updateSystem.UpdateBefore<HeavyCollectorPrefabSystem, PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
        updateSystem.UpdateBefore<VanProbePrefabSystem, PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
        updateSystem.UpdateBefore<BikeshareProbeSystem, Game.Simulation.ResidentAISystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateBefore<DistributionVanSystem, Game.Simulation.CarNavigationSystem>(SystemUpdatePhase.GameSimulation);
        if(CityBikesDiagnostics.DevelopmentBuild) updateSystem.UpdateBefore<VanProbeSystem, Game.Simulation.CarNavigationSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateAfter<CityBikesPaintSystem, Game.Rendering.MeshColorSystem>(SystemUpdatePhase.PreCulling);
        updateSystem.UpdateAfter<CityBikesBrandingSystem, Game.Rendering.ObjectInterpolateSystem>(SystemUpdatePhase.Rendering);

    }

    public void OnDispose()
    {
        CityBikesMenuArtwork.Dispose();
        Settings?.UnregisterInOptionsUI(); Settings = null;
        Log.Info(nameof(OnDispose));
    }
}
