using System;
using System.IO;
using UnityEngine;

namespace Bikeshareprototype;

[Serializable]
internal sealed class CustodyProbeConfiguration
{
    public bool enabled = false;
    public string runId = "";
    public string targetBike = "";
    public bool retain = false;
}

[Serializable]
internal sealed class CustodyProbeObservation
{
    public int schema = 1;
    public string session = "";
    public string runId = "";
    public string eventName = "";
    public uint frame;
    public string leaseId = "";
    public string bike = "0:0";
    public string citizen = "0:0";
    public string actor = "0:0";
    public string currentVehicle = "0:0";
    public string custodian = "0:0";
    public string keeper = "0:0";
    public string borrowerBike = "0:0";
    public string parkingLane = "0:0";
    public string currentBuilding = "0:0";
    public string home = "0:0";
    public string purpose = "";
    public string pathState = "";
    public string personalCarState = "";
    public string carLane = "0:0";
    public string carLaneFlags = "";
    public bool enabled;
    public bool retain;
    public bool rented;
    public bool returning;
    public bool bikeExists;
    public bool deleted;
    public bool parked;
    public bool parkingCorrection;
    public bool placementPending;
    public bool ownerPaired;
    public bool borrowerOwnerEnabled;
    public bool nativeHomeTarget;
    public bool actorInVehicle;
    public int passengers = -1;
    public bool homewardObserved;
    public bool atHome;
    public bool held;
    public bool custodyIntact;
    public bool continuityBroken;
    public bool ownerSweepProven;
    public float x;
    public float y;
    public float z;
    public string blockReason = "";
    public string note = "";
}

internal sealed class CustodyProbeJournal
{
    private readonly string _controlPath;
    private readonly string _observationsPath;
    private DateTime _nextRead;
    private DateTime _lastWrite;
    private bool _resetWriteFailed;
    public string Session { get; private set; } = "";
    public CustodyProbeConfiguration Configuration { get; private set; } = new CustodyProbeConfiguration();

    public CustodyProbeJournal(string directory)
    {
        _controlPath = Path.Combine(directory, "custody-probe-control.json");
        _observationsPath = Path.Combine(directory, "custody-probe-observations.jsonl");
        Directory.CreateDirectory(directory);
        // Loading a new mod instance never inherits permission to mutate a saved city.
        DisarmForCityLoad();
    }

    public void Reload()
    {
        if (_resetWriteFailed || DateTime.UtcNow < _nextRead) return;
        _nextRead = DateTime.UtcNow.AddSeconds(1);
        try
        {
            var changed = File.GetLastWriteTimeUtc(_controlPath);
            if (changed == _lastWrite) return;
            _lastWrite = changed;
            var next = JsonUtility.FromJson<CustodyProbeConfiguration>(File.ReadAllText(_controlPath));
            if (next == null || (next.enabled && (string.IsNullOrWhiteSpace(next.runId) || !ValidBikeKey(next.targetBike))))
                throw new InvalidDataException("An enabled custody probe requires a runId and a positive index:version targetBike.");
            Configuration = next;
        }
        catch (Exception error)
        {
            // A malformed or missing control file revokes new mutation permission.
            Configuration = new CustodyProbeConfiguration();
            Mod.Log.Warn("Custody probe disabled: " + error.Message);
        }
    }

    private static bool ValidBikeKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        var parts = key.Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out var index) && index > 0 &&
            int.TryParse(parts[1], out var version) && version > 0 &&
            key == index + ":" + version;
    }

    public void DisarmForCityLoad()
    {
        Configuration = new CustodyProbeConfiguration();
        Session = Guid.NewGuid().ToString("N");
        _nextRead = DateTime.MinValue;
        try
        {
            File.WriteAllText(_controlPath, JsonUtility.ToJson(Configuration, true));
            _lastWrite = File.GetLastWriteTimeUtc(_controlPath);
            _resetWriteFailed = false;
        }
        catch (Exception error)
        {
            // Never reread an old enabled control after a failed city-load disarm.
            _resetWriteFailed = true;
            Mod.Log.Warn("Custody probe remains disabled until its control can be reset: " + error.Message);
        }
    }

    public void Write(CustodyProbeObservation row)
    {
        row.session = Session;
        File.AppendAllText(_observationsPath, JsonUtility.ToJson(row) + Environment.NewLine);
    }
}