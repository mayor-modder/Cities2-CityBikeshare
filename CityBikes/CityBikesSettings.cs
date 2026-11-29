using System.Collections.Generic;
using Colossal.IO.AssetDatabase;
using Colossal.Localization;
using Game.Modding;
using Game.Settings;
using Game.SceneFlow;

namespace Bikeshareprototype;

[FileLocation("CityBikes")]
public sealed class CityBikesSettings : ModSetting
{
    public static DistributionSettings? Pending;
    public static bool? PendingLending;
    public static bool FundRequested;
    public static string StatusText = "Load a city to see fleet status.";
    public CityBikesSettings(IMod mod) : base(mod) { SetDefaults(); }
    [SettingsUISection("Status")] public bool DiagnosticLogging
    { get => CityBikesDiagnostics.Enabled; set => CityBikesDiagnostics.Enabled=value; }
    [SettingsUISection("Service")] public bool Lending { get; set; } = true;
    [SettingsUISection("Service")] public bool Collection { get; set; } = true;
    [SettingsUISection("Service"), SettingsUISlider(min=0,max=23,step=1)] public int NightStart { get; set; } = 1;
    [SettingsUISection("Service"), SettingsUISlider(min=0,max=23,step=1)] public int NightEnd { get; set; } = 5;
    [SettingsUISection("Service"), SettingsUISlider(min=0,max=90,step=5)] public int Shortage { get; set; } = 20;
    [SettingsUISection("Service"), SettingsUISlider(min=10,max=100,step=5)] public int DayTarget { get; set; } = 60;
    [SettingsUISection("Service"), SettingsUISlider(min=10,max=100,step=5)] public int NightTarget { get; set; } = 80;
    [SettingsUISection("Vans"), SettingsUISlider(min=1,max=50,step=1)] public int Capacity { get; set; } = 8;
    [SettingsUISection("Vans"), SettingsUISlider(min=1,max=64,step=1)] public int MaxVans { get; set; } = 8;
    [SettingsUISection("Vans"), SettingsUISlider(min=1,max=8,step=1)] public int PerStation { get; set; } = 1;
    [SettingsUISection("Vans"), SettingsUISlider(min=1,max=32,step=1)] public int Stops { get; set; } = 8;
    [SettingsUISection("Vans"), SettingsUISlider(min=0,max=60,step=1)] public int PartialWait { get; set; } = 5;
    [SettingsUISection("Vans"), SettingsUISlider(min=100,max=5000,step=50)] public int Locality { get; set; } = 750;
    [SettingsUISection("Vans"), SettingsUISlider(min=500,max=20000,step=100)] public int TripBudget { get; set; } = 2500;
    [SettingsUISection("Vans"), SettingsUISlider(min=100,max=5000,step=50)] public int DeliveryFallback { get; set; } = 1500;
    [SettingsUISection("Vans")] public bool FollowVan { get; set; } = false;
    [SettingsUISection("Service"), SettingsUIButton] public bool ApplyToCity
    {
        set
        {
            var next=new DistributionSettings {enabled=Collection,nightStart=NightStart,nightEnd=NightEnd,shortagePercent=Shortage,
                dayTargetPercent=DayTarget,nightTargetPercent=NightTarget,vanCapacity=Capacity,maxVans=MaxVans,
                vansPerStation=PerStation,maxStops=Stops,focusVan=FollowVan,partialWaitMinutes=PartialWait,localityMetres=Locality,tripBudgetMetres=TripBudget,fallbackMetres=DeliveryFallback};
            if(!next.Valid()){StatusText="Settings not applied: the day target must exceed the shortage threshold, the night target must be at least the day target, and the start/end hours must differ.";return;}
            Pending=next;PendingLending=Lending;
        }
    }
    [SettingsUISection("Status"), SettingsUIMultilineText] public string FleetStatus => StatusText;
    [SettingsUISection("Status"), SettingsUIButton, SettingsUIConfirmation] public bool InitializeLegacyStations
    { set { FundRequested=true; } }
    public override void SetDefaults()
    {Lending=Collection=true;NightStart=1;NightEnd=5;Shortage=20;DayTarget=60;NightTarget=80;Capacity=8;MaxVans=8;PerStation=1;Stops=8;FollowVan=false;PartialWait=5;Locality=750;TripBudget=2500;DeliveryFallback=1500;}
    internal void ShowSaved(DistributionSettings s,bool lending)
    {Collection=s.enabled;Lending=lending;NightStart=s.nightStart;NightEnd=s.nightEnd;Shortage=s.shortagePercent;DayTarget=s.dayTargetPercent;
        NightTarget=s.nightTargetPercent;Capacity=s.vanCapacity;MaxVans=s.maxVans;PerStation=s.vansPerStation;Stops=s.maxStops;FollowVan=s.focusVan;PartialWait=s.partialWaitMinutes;Locality=s.localityMetres;TripBudget=s.tripBudgetMetres;DeliveryFallback=s.fallbackMetres;}
    internal void AddLocale()
    {
        var d=new Dictionary<string,string>{{GetSettingsLocaleID(),"City Bikes"}};
        foreach(var g in new[]{"Service","Vans","Status"})d[GetOptionGroupLocaleID(g)]=g;
        void Label(string key,string label,string description){d[GetOptionLabelLocaleID(key)]=label;d[GetOptionDescLocaleID(key)]=description;}
        Label(nameof(DiagnosticLogging),"Record support diagnostics","Write local service snapshots and rental/distribution events for troubleshooting. Off by default; remembers your choice between restarts. No data is uploaded. Test controls remain disabled in public builds.");
        Label(nameof(Lending),"Lend shared bikes","Allow new station and returned-bike offers. Existing rentals remain protected when disabled.");
        Label(nameof(Collection),"Collect and redistribute","Run overnight collections and daytime shortage relief. Disabling drains existing cargo.");
        Label(nameof(NightStart),"Night service begins","Hour of simulation time, from 0 to 23.");
        Label(nameof(NightEnd),"Night service ends","Hour of simulation time. Vans already carrying bikes finish their deliveries.");
        Label(nameof(Shortage),"Daytime shortage threshold (%)","Dispatch relief when available station stock falls below this percentage.");
        Label(nameof(DayTarget),"Daytime stock target (%)","Deliver toward this percentage of station capacity.");
        Label(nameof(NightTarget),"Overnight stock target (%)","Deliver toward this percentage during the night window.");
        Label(nameof(Capacity),"Bikes per van","Maximum finite cargo capacity. Changing this does not discard bikes already loaded.");
        Label(nameof(MaxVans),"Maximum active vans","Citywide limit on new tours.");
        Label(nameof(PerStation),"Vans per station","Maximum simultaneous tours dispatched by one road-connected station.");
        Label(nameof(Stops),"Pickup stops per tour","Maximum pickup locations planned before a delivery.");
        Label(nameof(PartialWait),"Partial-load wait (game minutes)","Full vans leave immediately. After this much eligible service time, half-full vans may leave. Pauses and closed service periods do not count.");
        Label(nameof(Locality),"Local collection reach (metres)","Every pickup must be within this driving distance of the round's starting area in both directions.");
        Label(nameof(TripBudget),"Complete trip budget (metres)","Planned driving from depot through pickups and delivery, including the return to depot.");
        Label(nameof(DeliveryFallback),"Fallback delivery reach (metres)","If the planned receiver cannot take the whole cargo, search this far from the van for one that can.");
        Label(nameof(FollowVan),"Follow a service van","Keep the camera on an active collection van for inspection.");
        Label(nameof(ApplyToCity),"Apply to this city","Apply the settings above to the loaded city. They are saved with that city.");
        Label(nameof(FleetStatus),"Fleet status","Shared stock is separate from the building's native parked-vehicle count.");
        Label(nameof(InitializeLegacyStations),"Initialize empty legacy stations","Explicitly add a finite fleet to legacy stations that have no saved fleet account. Existing unmarked old bikes are left untouched.");
        d[GetOptionWarningLocaleID(nameof(InitializeLegacyStations))]="Add a new building-capacity fleet to each quarantined legacy station? Unmarked legacy bikes cannot be reconstructed and will not be deleted.";
        foreach(var label in CollectorPresentation.Labels)d["SelectedInfoPanel.VEHICLE_STATES["+label.Key+"]"]=label.Value;
        var manager=GameManager.instance.localizationManager;
        foreach(var locale in manager.GetSupportedLocales())manager.AddSource(locale,new MemorySource(d));
    }
}
