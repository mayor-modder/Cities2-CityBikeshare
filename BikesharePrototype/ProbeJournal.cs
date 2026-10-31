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
    public string note = "";
}

public sealed class ProbeJournal
{
    public string Run { get; } = Guid.NewGuid().ToString("N");
    public string DirectoryPath { get; }
    private readonly string _controlPath;
    private DateTime _nextRead;
    private DateTime _lastWrite;
    public ProbeConfiguration Configuration { get; private set; } = new ProbeConfiguration();

    public ProbeJournal()
    {
        var local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        DirectoryPath = Path.GetFullPath(Path.Combine(local, "..", "LocalLow", "Colossal Order", "Cities Skylines II", "ModsSettings", "BikesharePrototype"));
        Directory.CreateDirectory(DirectoryPath);
        _controlPath = Path.Combine(DirectoryPath, "control.json");
        if (!File.Exists(_controlPath))
            File.WriteAllText(_controlPath, JsonUtility.ToJson(Configuration, true));
        Status("DISARMED: set armed=true in control.json while a test city is loaded.");
        Mod.Log.Info($"Probe control and observations: {DirectoryPath}");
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
            Mod.Log.Warn("Invalid probe control; keeping previous settings.");
            return;
        }
        Configuration = next;
        _lastWrite = changed;
    }

    public void Write(Observation row)
    {
        row.run = Run;
        BoundedJournal.Append(Path.Combine(DirectoryPath, "observations.jsonl"), JsonUtility.ToJson(row));
        Mod.Log.Info($"{row.eventName}: citizen={row.citizen} bicycle={row.bike} frame={row.frame} {row.note}");
    }

    public void DisarmForCityLoad()
    {
        _nextRead = DateTime.MinValue;
        try { Reload(); }
        catch (Exception error) { Mod.Log.Warn($"Resetting unreadable control during city load: {error.Message}"); }
        Configuration.armed = false;
        Configuration.providerEnabled = false;
        File.WriteAllText(_controlPath, JsonUtility.ToJson(Configuration, true));
        _lastWrite = File.GetLastWriteTimeUtc(_controlPath);
        Status("DISARMED after city load: arm explicitly in the disposable test city.");
    }

    public void Status(string text) => File.WriteAllText(Path.Combine(DirectoryPath, "status.txt"), text + System.Environment.NewLine);
    public static string Key(Entity entity) => $"{entity.Index}:{entity.Version}";
}
