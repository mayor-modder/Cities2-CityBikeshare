using System;
using System.IO;
using Unity.Entities;
using UnityEngine;

namespace Bikeshareprototype;

[Serializable]
public sealed class ProbeConfiguration
{
    public bool armed;
    public bool providerEnabled;
    public uint providerOfferTimeout = 65536;
    public bool controlledShopVisit;
    public string routingMode = "controlled";
    public float pickupRadius = 250f;
    public float minimumRideDistance = 250f;
    public uint timeoutFrames = 524288;
}

[Serializable]
public sealed class ProviderBaselineLease
{
    public string token = "";
    public int state;
    public bool stationStock;
    public string borrower = "";
    public string citizen = "0:0";
    public string bike = "0:0";
    public string pickup = "0:0";
    public string lane = "0:0";
    public string target = "0:0";
    public string purpose = "";
    public uint offerFrame;
    public uint boardFrame;
}

[Serializable]
public sealed class Observation
{
    public int schema = 1;
    public string run = "";
    public string caseId = "";
    public string eventName = "";
    public uint frame;
    public string citizen = "0:0";
    public string actor = "0:0";
    public string bike = "0:0";
    public string train = "0:0";
    public string pickup = "0:0";
    public string home = "0:0";
    public string stop = "0:0";
    public string location = "0:0";
    public string parkingLane = "0:0";
    public string retrievalSourceLane = "0:0";
    public string purpose = "";
    public string currentPurpose = "";
    public string target = "0:0";
    public string routingMode = "controlled";
    public bool itineraryControlled;
    public int explicitPathRequests;
    public int nativeReplans;
    public string pathState = "";
    public bool awayFromHome;
    public bool driver;
    public bool stillAssigned;
    public bool parked;
    public float distance;
    public float pickupLimit = 15f;
    public float stopDistance = -1f;
    public float stopLimit = 100f;
    public string poolEpoch = "";
    public bool bikeExists;
    public int laneCapacity;
    public int idle;
    public int stored;
    public string sourceStation = "0:0";
    public string reusedFrom = "";
    public string previousCitizen = "";
    public string gameTime = "";
    public int capacity;
    public int available;
    public int offered;
    public int rented;
    public int returning;
    public int fleetSize;
    public int ledgerState = -1;
    public string ledgerAction = "";
    public string destinationEpoch = "";
    public ProviderBaselineLease[]? leases;
    public string note = "";
}

public sealed class ProbeJournal
{
    public string Run { get; private set; } = Guid.NewGuid().ToString("N");
    public string DirectoryPath { get; }
    private readonly string _controlPath;
    private DateTime _nextRead;
    private DateTime _lastWrite;
    private DateTime _observationRetryAt;
    private string? _interruptedRun;
    public bool ObservationInterrupted { get; private set; }
    public bool ObservationRetryReady => DateTime.UtcNow >= _observationRetryAt;
    public ProbeConfiguration Configuration { get; private set; } = new ProbeConfiguration();

    public ProbeJournal()
    {
        var local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        DirectoryPath = Path.GetFullPath(Path.Combine(local, "..", "LocalLow", "Colossal Order", "Cities Skylines II", "ModsSettings", "BikesharePrototype"));
        Directory.CreateDirectory(DirectoryPath);
        _controlPath = Path.Combine(DirectoryPath, "control.json");
        if (!File.Exists(_controlPath))
            File.WriteAllText(_controlPath, JsonUtility.ToJson(Configuration, true));
        if(CityBikesDiagnostics.DevelopmentBuild)Status("Development controls are disarmed.");
    }

    public void PersistConfiguration() => File.WriteAllText(_controlPath, JsonUtility.ToJson(Configuration, true));

    public void Reload()
    {
        if (DateTime.UtcNow < _nextRead) return;
        _nextRead = DateTime.UtcNow.AddSeconds(2);
        var changed = File.GetLastWriteTimeUtc(_controlPath);
        if (changed == _lastWrite) return;
        // An incomplete edit must not arm the probe or interrupt an active case.
        var next = JsonUtility.FromJson<ProbeConfiguration>(File.ReadAllText(_controlPath));
        if (next == null || next.pickupRadius < 10 || next.pickupRadius > 1000 ||
            next.minimumRideDistance < 100 || next.timeoutFrames < 4096 ||
            (next.routingMode != "controlled" && next.routingMode != "offerOnly" && next.routingMode != "nativeReplan") ||
            (next.routingMode != "controlled" && next.controlledShopVisit) ||
            next.providerOfferTimeout < 4096 ||
            (next.providerEnabled && next.armed))
        {
            Mod.Log.Warn("Invalid City Bikes control; keeping previous settings.");
            return;
        }
        if(!CityBikesDiagnostics.DevelopmentBuild){next.armed=false;next.controlledShopVisit=false;next.routingMode="offerOnly";}
        Configuration = next;
        _lastWrite = changed;
    }

    public bool Write(Observation row)
    {
        if (!CityBikesDiagnostics.Enabled) return false;
        // After a dropped row, resume only at a fresh capture boundary.
        if (ObservationInterrupted && row.eventName != "capture_started" &&
            row.eventName != "provider_baseline" && row.eventName != "city_loaded")
            return false;
        row.run = Run;
        if (!AppendObservation(row, row.eventName == "capture_started" || row.eventName == "city_loaded"))
        {
            ObservationInterrupted = true;
            _interruptedRun = Run;
            return false;
        }
        Mod.Log.Info($"{row.eventName}: citizen={row.citizen} bicycle={row.bike} frame={row.frame} {row.note}");
        return true;
    }

    public bool RestartCapture()
    {
        if (!SealInterruptedRun()) return false;
        Run = Guid.NewGuid().ToString("N");
        return Write(new Observation { eventName = "capture_started" });
    }

    public void CompleteCaptureBaseline() => ObservationInterrupted = false;

    private bool AppendObservation(Observation row, bool startOnNewLine) =>
        BoundedJournal.TryAppend(Path.Combine(DirectoryPath, "observations.jsonl"), JsonUtility.ToJson(row),
            ref _observationRetryAt, reason => Mod.Log.Warn("City Bikes observations unavailable: " + reason),
            startOnNewLine: startOnNewLine);

    private bool SealInterruptedRun()
    {
        if (_interruptedRun == null) return true;
        if (!CityBikesDiagnostics.Enabled || !AppendObservation(new Observation
        {
            run = _interruptedRun, eventName = "journal_interrupted",
        }, startOnNewLine: true)) return false;
        _interruptedRun = null;
        return true;
    }

    public void DisarmForCityLoad()
    {
        // OnGamePreload has already closed the outgoing city's provider accounts.
        _observationRetryAt = DateTime.MinValue;
        var sealedRun = SealInterruptedRun();
        Run = Guid.NewGuid().ToString("N");
        ObservationInterrupted = !sealedRun;
        if (sealedRun) Write(new Observation { eventName = "city_loaded" });
        _nextRead = DateTime.MinValue;
        try { Reload(); }
        catch (Exception error) { Mod.Log.Warn($"Resetting unreadable control during city load: {error.Message}"); }
        Configuration.armed = false;
        Configuration.providerEnabled = false;
        File.WriteAllText(_controlPath, JsonUtility.ToJson(Configuration, true));
        _lastWrite = File.GetLastWriteTimeUtc(_controlPath);
        Status("DISARMED after city load: arm explicitly in the disposable test city.");
    }

    public void Status(string text) {if(CityBikesDiagnostics.Enabled)File.WriteAllText(Path.Combine(DirectoryPath, "status.txt"), text + System.Environment.NewLine);}
    public static string Key(Entity entity) => $"{entity.Index}:{entity.Version}";
}
