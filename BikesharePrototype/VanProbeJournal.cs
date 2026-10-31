using System;
using System.IO;
using System.Globalization;
using Unity.Entities;
using UnityEngine;

namespace Bikeshareprototype;

[Serializable]
public sealed class VanProbeConfiguration
{
    public bool enabled;
    public bool collect;
    public bool routeOnly;
    public string destinationStation = "0:0";
    public string runId = "";
    public string sourceStation = "0:0";
    public string targetBike = "0:0";
    public uint timeoutFrames = 65536;
    public float radius = 30f;

    public bool TryValidate(out string reason)
    {
        reason = "";
        if (float.IsNaN(radius) || float.IsInfinity(radius) || radius <= 0 || radius > 30)
            reason = "radius must be finite and greater than zero, at most 30 meters.";
        else if (timeoutFrames < 1024 || timeoutFrames > 262144)
            reason = "timeoutFrames must be 1024..262144.";
        else if (enabled && (string.IsNullOrWhiteSpace(runId) || runId.Length > 64))
            reason = "An enabled run requires a nonempty runId of at most 64 characters.";
        else if (routeOnly && collect)
            reason = "A route-only diagnostic cannot collect cargo.";
        else if (enabled && (!TryEntity(sourceStation, out _) || (!routeOnly && !TryEntity(targetBike, out _))))
            reason = "An enabled run requires sourceStation and targetBike as positive index:version pairs.";
        else if (enabled && (collect || routeOnly) && (!TryEntity(destinationStation, out var destination) ||
            !TryEntity(sourceStation, out var source) || destination == source))
            reason = "Collection requires a different destinationStation as a positive index:version pair.";
        return reason.Length == 0;
    }

    public static bool TryEntity(string key, out Entity entity)
    {
        entity = Entity.Null;
        var parts = (key ?? "").Split(':');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index <= 0 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version <= 0)
            return false;
        entity = new Entity { Index = index, Version = version };
        return true;
    }
}

[Serializable]
public sealed class VanProbeObservation
{
    public int schema = 1;
    public string session = "";
    public string runId = "";
    public string eventName = "";
    public uint frame;
    public string stage = "";
    public string van = "0:0";
    public bool vanExists;
    public bool collect;
    public bool routeOnly;
    public bool hasCargo;
    public string destinationStation = "0:0";
    public string sourceStation = "0:0";
    public string targetBike = "0:0";
    public string target = "0:0";
    public string pathRequest = "0:0";
    public float x, y, z;
    public float tripDistance;
    public float arrivalDistance = -1;
    public float arrivalLimit;
    public float initialSeparation;
    public string pathState = "";
    public int pathElements;
    public bool pathEndReached;
    public int pathRequests;
    public int forcedPositionWrites;
    public bool stationValid, pathEndpointValid;
    public float stationX, stationY, stationZ, rotationX, rotationY, rotationZ, rotationW;
    public int lotWidth, lotDepth;
    public float frontX, frontY, frontZ;
    public string roadEdge = "0:0";
    public float roadCurvePosition, roadAccessX, roadAccessY, roadAccessZ;
    public string lastPathTarget = "0:0", endpointLane = "0:0", endpointOwners = "";
    public float endpointCurvePosition, endpointX, endpointY, endpointZ;
    public float endpointToFront = -1, endpointToCenter = -1, endpointToRoadAccess = -1;
    public string pathDestination = "0:0", currentLane = "0:0", currentLaneOwners = "";
    public float currentCurvePosition, actualToFront = -1, actualToEndpoint = -1;
    public string note = "";
}

public sealed class VanProbeJournal
{
    private readonly string _controlPath;
    private readonly string _tracePath;
    private readonly string _statusPath;
    private DateTime _nextRead;
    private DateTime _lastWrite;
    public string Session { get; private set; } = Guid.NewGuid().ToString("N");
    public VanProbeConfiguration Configuration { get; private set; } = new VanProbeConfiguration();
    public string DirectoryPath { get; }

    public VanProbeJournal()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        DirectoryPath = Path.GetFullPath(Path.Combine(local, "..", "LocalLow", "Colossal Order",
            "Cities Skylines II", "ModsSettings", "BikesharePrototype"));
        Directory.CreateDirectory(DirectoryPath);
        _controlPath = Path.Combine(DirectoryPath, "van-probe-control.json");
        _tracePath = Path.Combine(DirectoryPath, "van-probe-observations.jsonl");
        _statusPath = Path.Combine(DirectoryPath, "van-probe-status.txt");
        // Never accept a stale enabled control on startup or city load.
        DisarmForCityLoad();
    }

    public void Reload()
    {
        if (DateTime.UtcNow < _nextRead) return;
        _nextRead = DateTime.UtcNow.AddSeconds(1);
        var stamp = File.GetLastWriteTimeUtc(_controlPath);
        if (stamp == _lastWrite) return;
        try
        {
            var next = JsonUtility.FromJson<VanProbeConfiguration>(File.ReadAllText(_controlPath));
            if (next == null || !next.TryValidate(out _))
                throw new InvalidDataException("Invalid van probe control.");
            Configuration = next;
            _lastWrite = stamp;
        }
        catch
        {
            Configuration = new VanProbeConfiguration();
            throw;
        }
    }

    public void DisarmForCityLoad()
    {
        Session = Guid.NewGuid().ToString("N");
        Configuration = new VanProbeConfiguration();
        _nextRead = DateTime.MinValue;
        File.WriteAllText(_controlPath, JsonUtility.ToJson(Configuration, true));
        _lastWrite = File.GetLastWriteTimeUtc(_controlPath);
        Status("DISARMED: empty-van probe only. Explicitly select a run and entities in a disposable test city.");
    }

    public void Write(VanProbeObservation row)
    {
        row.session = Session;
        File.AppendAllText(_tracePath, JsonUtility.ToJson(row) + Environment.NewLine);
    }

    public void Status(string text) => File.WriteAllText(_statusPath, text + Environment.NewLine);
    public static string Key(Entity entity) => $"{entity.Index}:{entity.Version}";
}
