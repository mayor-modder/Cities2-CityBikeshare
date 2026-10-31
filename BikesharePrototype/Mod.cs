using Colossal.Logging;
using Game;
using Game.Modding;
using Game.Prefabs;
using Game.SceneFlow;


namespace Bikeshareprototype;

public class Mod : IMod
{
    public static CityBikesSettings? Settings;
    public static ILog Log = LogManager.GetLogger(nameof(Bikeshareprototype)).SetShowsErrorsInUI(false);



    public void OnLoad(UpdateSystem updateSystem)
    {
        Log.Info("City Bikes local distribution service loaded.");
        Settings = new CityBikesSettings(this); Settings.RegisterInOptionsUI(); Settings.AddLocale();
        updateSystem.UpdateBefore<RackReturnPathSystem, Game.Simulation.PathfindSetupSystem>(SystemUpdatePhase.MainLoop);
        updateSystem.UpdateBefore<SharedRentalSection, Game.UI.InGame.SelectedInfoUISystem>(SystemUpdatePhase.UIUpdate);
        updateSystem.UpdateBefore<BikeInventorySection, Game.UI.InGame.SelectedInfoUISystem>(SystemUpdatePhase.UIUpdate);
        updateSystem.UpdateBefore<BikeshareStationPrefabSystem, PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
        updateSystem.UpdateBefore<HeavyCollectorPrefabSystem, PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
        updateSystem.UpdateBefore<VanProbePrefabSystem, PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
        updateSystem.UpdateBefore<BikeshareProbeSystem, Game.Simulation.ResidentAISystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateBefore<DistributionVanSystem, Game.Simulation.CarNavigationSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateBefore<VanProbeSystem, Game.Simulation.CarNavigationSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateBefore<CityBikesPaintSystem, Game.Rendering.MeshColorSystem>(SystemUpdatePhase.PreCulling);
        updateSystem.UpdateAfter<CityBikesBrandingSystem, Game.Rendering.ObjectInterpolateSystem>(SystemUpdatePhase.Rendering);

    }

    public void OnDispose()
    {
        Settings?.UnregisterInOptionsUI(); Settings = null;
        Log.Info(nameof(OnDispose));
    }
}
