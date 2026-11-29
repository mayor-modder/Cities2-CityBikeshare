using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.IO.AssetDatabase;
using Game;
using Game.Common;
using Game.Prefabs;
using Game.Rendering;
using Game.SceneFlow;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Transform = Game.Objects.Transform;
using Object = UnityEngine.Object;

namespace Bikeshareprototype;

[Serializable]
public sealed class CityBikesBrandingControl
{
    public bool enabled = true;
    public string signPrefab = "";
    public string shaderName = "";
    public float sideX = 0, sideY = 1.98f, sideZ = -0.5f, sideWidth = 1.1f;
    public float rearX = -0.7f, rearY = 1.1f, rearZ = 0, rearWidth = 0.7f;
    public float signHeight = 2.1f, signSideOffset = 0, signFrontOffset = -0.35f;
    public float signLogoX = 0, signLogoY = 0, signLogoZ = 0;
    public float signBoardBottom = 0.18f, signBoardTop = 0.98f, signBoardWidth = 0.90f, signBoardZ = 0;
    public float truckContainerLength=12.192f,truckContainerBottom=1.2f,truckContainerZ=0,truckLogoMargin=0.25f,truckLogoWidth=1.1f;
    public bool focusVan = false;
}

// Rendering-only appearance probe. Decorative objects are rebuilt from live owned entities on city load.
// The reused native meshes are read-only; no shared prefab, geometry or material is recolored.
public partial class CityBikesBrandingSystem : GameSystemBase
{
    private EntityQuery _vans, _buildings, _objectPrefabs;
    private PrefabSystem _prefabs = null!;
    private readonly Dictionary<Entity, GameObject> _vanLogos = new Dictionary<Entity, GameObject>();
    private readonly Dictionary<Entity, GameObject> _signs = new Dictionary<Entity, GameObject>();
    private readonly Dictionary<Entity, bool> _stationKinds = new Dictionary<Entity, bool>();
    private readonly Dictionary<Entity, bool> _vanKinds = new Dictionary<Entity, bool>();
    private readonly Dictionary<RenderPrefab, Mesh[]> _borrowedMeshes = new Dictionary<RenderPrefab, Mesh[]>();
    private StaticObjectPrefab? _signSource;
    private float3 _signMin, _signMax;
    private Mesh? _quad, _letterMesh;
    private Texture2D? _logo, _signArt;
    private Material? _logoMaterial, _signMaterial, _blackMaterial;
    private CityBikesBrandingControl _control = new CityBikesBrandingControl();
    private string _controlPath = "", _statusPath = "";
    private DateTime _stamp;
    private float _nextScan;
    private bool _failed, _candidatesLogged;
    private Entity _focusedVan;

    protected override void OnCreate()
    {
        base.OnCreate();
        _prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
        // Saved native vehicles retain their prefab, but session-only probe tags need not survive a reload.
        _vans = GetEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Transform>() },
            Any = new[] { ComponentType.ReadOnly<Game.Vehicles.Car>(), ComponentType.ReadOnly<CityBikesTrailer>() },
            None = new[] { ComponentType.ReadOnly<Game.Tools.Temp>() }
        });
        _buildings = GetEntityQuery(ComponentType.ReadOnly<Game.Buildings.Building>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>());
        _objectPrefabs = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<ObjectGeometryData>());
        var folder = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "..", "LocalLow", "Colossal Order", "Cities Skylines II", "ModsSettings", "BikesharePrototype"));
        Directory.CreateDirectory(folder);
        _controlPath = Path.Combine(folder, "branding-control.json");
        _statusPath = Path.Combine(folder, "branding-status.txt");
        if (!File.Exists(_controlPath)) File.WriteAllText(_controlPath, JsonUtility.ToJson(_control, true));
    }

    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        base.OnGamePreload(purpose, mode);
        ClearVisuals(); _stationKinds.Clear(); _vanKinds.Clear(); _nextScan = 0; _failed = false; _focusedVan = Entity.Null;
    }

    protected override void OnDestroy()
    {
        ClearVisuals();
        foreach (var entry in _borrowedMeshes) entry.Key.ReleaseMeshes();
        _borrowedMeshes.Clear();
        if (_quad != null) Object.Destroy(_quad);
        if (_letterMesh != null) Object.Destroy(_letterMesh);
        if (_logo != null) Object.Destroy(_logo);
        if (_signArt != null) Object.Destroy(_signArt);
        if (_logoMaterial != null) Object.Destroy(_logoMaterial);
        if (_signMaterial != null) Object.Destroy(_signMaterial);
        if (_blackMaterial != null) Object.Destroy(_blackMaterial);
        base.OnDestroy();
    }

    private void ClearVisuals()
    {
        foreach (var item in _vanLogos.Values.Concat(_signs.Values)) if (item != null) Object.Destroy(item);
        _vanLogos.Clear(); _signs.Clear(); _signOffsets.Clear();
    }

    private static Vector3 V(float3 p) => new Vector3(p.x, p.y, p.z);
    private static Quaternion Q(quaternion q) => new Quaternion(q.value.x, q.value.y, q.value.z, q.value.w);

    private bool PrepareMaterials()
    {
        if (_logoMaterial != null) return true;
        var shader = (!string.IsNullOrEmpty(_control.shaderName) ? Shader.Find(_control.shaderName) : null)
            ?? Shader.Find("HDRP/Unlit") ?? Shader.Find("HDRP/Lit");
        if (shader == null || !shader.isSupported)
        {
            Mod.Log.Warn("Branding needs a supported HDRP material. Loaded shaders: " + string.Join(", ",
                Resources.FindObjectsOfTypeAll<Shader>().Select(s => s.name).Where(n => n.Contains("Unlit") || n.Contains("Lit")).Take(25)));
            throw new InvalidOperationException("No supported HDRP logo shader was found.");
        }
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Bikeshareprototype.CityBikesLogo.png")
            ?? throw new InvalidOperationException("Embedded City Bikes logo is missing.");
        using var bytes = new MemoryStream(); stream.CopyTo(bytes);
        _logo = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { name = "CityBikesLogo", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
        if (!ImageConversion.LoadImage(_logo, bytes.ToArray(), false)) throw new InvalidDataException("Logo PNG could not be decoded.");
        _letterMesh = BuildLetterMesh(_logo);
        _logoMaterial = MakeMaterial(shader, Color.white, null);
        Mod.Log.Debug($"City Bikes van material: letterGeometry=True; texture={_logo.format}; src={_logoMaterial.GetFloat("_SrcBlend")}; dst={_logoMaterial.GetFloat("_DstBlend")}; zwrite={_logoMaterial.GetFloat("_ZWrite")}; keywords={string.Join(",", _logoMaterial.shaderKeywords)}");
        using var signStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Bikeshareprototype.CityBikesSign.png")
            ?? throw new InvalidOperationException("Embedded City Bikes sign artwork is missing.");
        using var signBytes = new MemoryStream(); signStream.CopyTo(signBytes);
        _signArt = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { name = "CityBikesSign", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
        if (!ImageConversion.LoadImage(_signArt, signBytes.ToArray(), true)) throw new InvalidDataException("Sign PNG could not be decoded.");
        _signMaterial = MakeMaterial(shader, Color.white, _signArt);
        _blackMaterial = MakeMaterial(shader, new Color(0.018f, 0.018f, 0.018f, 1), null);
        _quad = new Mesh { name = "CityBikesLogoPanel", hideFlags = HideFlags.HideAndDontSave };
        _quad.vertices = new[] { new Vector3(-0.5f,-0.5f,0), new Vector3(-0.5f,0.5f,0), new Vector3(0.5f,0.5f,0), new Vector3(0.5f,-0.5f,0) };
        _quad.uv = new[] { new Vector2(0,0), new Vector2(0,1), new Vector2(1,1), new Vector2(1,0) };
        _quad.triangles = new[] { 0,1,2,0,2,3 };
        _quad.RecalculateNormals(); _quad.RecalculateBounds();
        Mod.Log.Debug($"City Bikes logo loaded: {_logo.width}x{_logo.height}; shader={shader.name}");
        Mod.Log.Debug($"City Bikes sign artwork loaded: {_signArt.width}x{_signArt.height}");
        return true;
    }

    // Only the opaque pixels have geometry. Transparent areas cannot cover paint or reflections,
    // even when a shipped shader lacks its runtime alpha variants. Share this mesh across all vans.
    private static Mesh BuildLetterMesh(Texture2D logo)
    {
        var pixels = logo.GetPixels32();
        var rectangles = new List<int[]>();
        var previous = new Dictionary<long, int>();
        for (var y = 0; y < logo.height; y++)
        {
            var current = new Dictionary<long, int>();
            for (var x = 0; x < logo.width;)
            {
                if (pixels[y * logo.width + x].a < 128) { x++; continue; }
                var start = x++;
                while (x < logo.width && pixels[y * logo.width + x].a >= 128) x++;
                var key = ((long)start << 32) | (uint)x;
                if (previous.TryGetValue(key, out var index)) rectangles[index][3] = y + 1;
                else { index = rectangles.Count; rectangles.Add(new[] { start, y, x, y + 1 }); }
                current.Add(key, index);
            }
            previous = current;
        }
        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        foreach (var r in rectangles)
        {
            var left = (float)r[0] / logo.width - 0.5f;
            var bottom = (float)r[1] / logo.height - 0.5f;
            var right = (float)r[2] / logo.width - 0.5f;
            var top = (float)r[3] / logo.height - 0.5f;
            var i = vertices.Count;
            vertices.Add(new Vector3(left, bottom, 0)); vertices.Add(new Vector3(left, top, 0));
            vertices.Add(new Vector3(right, top, 0)); vertices.Add(new Vector3(right, bottom, 0));
            triangles.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
        }
        var mesh = new Mesh { name = "CityBikesLettering", hideFlags = HideFlags.HideAndDontSave,
            indexFormat = IndexFormat.UInt32 };
        mesh.SetVertices(vertices); mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals(); mesh.RecalculateBounds();
        Mod.Log.Debug($"City Bikes lettering mesh: {rectangles.Count} rectangles, {triangles.Count / 3} triangles; transparent pixels have no surface.");
        return mesh;
    }
    private static Material MakeMaterial(Shader shader, Color color, Texture? texture, bool cutout = false)
    {
        var material = new Material(shader) { name = "CityBikes_" + (texture == null ? "Black" : "Logo"), hideFlags = HideFlags.HideAndDontSave };
        foreach (var key in new[] { "_UnlitColor", "_BaseColor", "_Color" }) if (material.HasProperty(key)) material.SetColor(key, color);
        foreach (var key in new[] { "_UnlitColorMap", "_BaseColorMap", "_MainTex" }) if (texture != null && material.HasProperty(key)) material.SetTexture(key, texture);
        if (texture != null && material.HasProperty("_UnlitColorMap")) material.EnableKeyword("_UNLIT_COLOR_MAP");
        foreach (var key in new[] { "_Metallic", "_SurfaceType" }) if (material.HasProperty(key)) material.SetFloat(key, 0);
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.2f);
        if (texture != null)
        {
            // Configure HDRP's alpha blending, passes, keywords and queue together. The PNG already contains alpha.
            if (material.HasProperty("_AlphaCutoffEnable")) material.SetFloat("_AlphaCutoffEnable", cutout ? 1 : 0);
            if (cutout && material.HasProperty("_AlphaCutoff")) material.SetFloat("_AlphaCutoff", 0.5f);
            HDMaterial.SetSurfaceType(material, !cutout);
            HDMaterial.SetRenderingPass(material, HDMaterial.RenderingPass.Default);
            if (material.HasProperty("_UnlitColorMap")) material.EnableKeyword("_UNLIT_COLOR_MAP");
        }
        return material;
    }

    private GameObject Panel(GameObject parent, string name, Vector3 position, Quaternion rotation, float width, bool sign = false)
    {
        var panel = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
        panel.transform.SetParent(parent.transform, false);
        panel.transform.localPosition = position; panel.transform.localRotation = rotation;
        var texture = sign ? _signArt! : _logo!;
        panel.transform.localScale = new Vector3(width, width * texture.height / texture.width, 1);
        panel.AddComponent<MeshFilter>().sharedMesh = sign ? _quad : _letterMesh;
        var renderer = panel.AddComponent<MeshRenderer>(); renderer.sharedMaterial = sign ? _signMaterial : _logoMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        return panel;
    }

    private static bool IsBrandedVehicle(string name) => name==VanProbePrefabSystem.PrefabName||name==HeavyCollectorPrefabSystem.TrailerName;
    private GameObject VanLogos(Entity van)
    {
        var root = new GameObject("CityBikes_Van_" + VanProbeJournal.Key(van)) { hideFlags = HideFlags.HideAndDontSave };
        var prefab = EntityManager.GetComponentData<PrefabRef>(van).m_Prefab;
        var bounds = EntityManager.GetComponentData<ObjectGeometryData>(prefab).m_Bounds;
        var sideX = _control.sideX == 0 ? bounds.max.x * 0.9f : _control.sideX;
        var rearZ = _control.rearZ == 0 ? bounds.min.z - 0.006f : _control.rearZ;
        var left = new Vector3(-sideX, _control.sideY, _control.sideZ);
        var right = new Vector3(sideX, _control.sideY, _control.sideZ);
        var rear = new Vector3(_control.rearX, _control.rearY, rearZ);
        var leftRotation = Quaternion.Euler(0,90,0);
        var rightRotation = Quaternion.Euler(0,-90,0);
        var rearRotation = Quaternion.identity;
        if (_prefabs.GetPrefab<PrefabBase>(prefab) is ObjectGeometryPrefab geometry)
        {
            if (_control.sideX == 0)
            {
                FitToBody(geometry, new Vector3(bounds.min.x-1, left.y, left.z), Vector3.right, ref left, ref leftRotation);
                FitToBody(geometry, new Vector3(bounds.max.x+1, right.y, right.z), Vector3.left, ref right, ref rightRotation);
            }
            if (_control.rearZ == 0)
                FitToBody(geometry, new Vector3(rear.x, rear.y, bounds.min.z-1), Vector3.forward, ref rear, ref rearRotation);
        }
        Panel(root, "LeftLogo", left, leftRotation, _control.sideWidth);
        Panel(root, "RightLogo", right, rightRotation, _control.sideWidth);
        Panel(root, "RearLogo", rear, rearRotation, _control.rearWidth);
        Mod.Log.Debug($"City Bikes body-fitted panels: left={left}, right={right}, rear={rear}; logo surface={_logoMaterial!.GetFloat("_SurfaceType")}, queue={_logoMaterial.renderQueue}");
        Mod.Log.Debug($"City Bikes van branding {VanProbeJournal.Key(van)}; native bounds min={bounds.min} max={bounds.max}");
        return root;
    }

    private void FitToBody(ObjectGeometryPrefab prefab, Vector3 origin, Vector3 direction, ref Vector3 position, ref Quaternion rotation)
    {
        var nearest = float.PositiveInfinity;
        var normal = Vector3.zero;
        foreach (var entry in prefab.m_Meshes)
        {
            if (entry.m_Mesh is not RenderPrefab render) continue;
            if (!_borrowedMeshes.TryGetValue(render, out var meshes))
            {
                meshes = render.ObtainMeshes();
                if (meshes == null) continue;
                _borrowedMeshes.Add(render, meshes);
            }
            if (meshes.Length == 0 || meshes[0] == null || !meshes[0].isReadable) continue;
            var vertices = meshes[0].vertices;
            var indices = meshes[0].triangles;
            var localRotation = Q(entry.m_Rotation);
            var localPosition = V(entry.m_Position);
            for (var i = 0; i + 2 < indices.Length; i += 3)
            {
                var a = localRotation * vertices[indices[i]] + localPosition;
                var b = localRotation * vertices[indices[i+1]] + localPosition;
                var c = localRotation * vertices[indices[i+2]] + localPosition;
                var edge1 = b-a; var edge2 = c-a;
                var cross = Vector3.Cross(direction, edge2);
                var determinant = Vector3.Dot(edge1, cross);
                if (Mathf.Abs(determinant) < 0.000001f) continue;
                var fromA = origin-a;
                var u = Vector3.Dot(fromA, cross) / determinant;
                if (u < 0 || u > 1) continue;
                var q = Vector3.Cross(fromA, edge1);
                var v = Vector3.Dot(direction, q) / determinant;
                if (v < 0 || u+v > 1) continue;
                var distance = Vector3.Dot(edge2, q) / determinant;
                if (distance <= 0 || distance >= nearest) continue;
                nearest = distance;
                normal = Vector3.Cross(edge1, edge2).normalized;
                if (Vector3.Dot(normal, direction) > 0) normal = -normal;
            }
        }
        if (float.IsPositiveInfinity(nearest))
        { Mod.Log.Warn("City Bikes could not sample a body surface; panel retains its adjustable bounds estimate at " + position); return; }
        position = origin + direction * nearest + normal * 0.004f;
        rotation = Quaternion.LookRotation(-normal, Vector3.up);
    }

    private void FocusDemoVan(Entity van)
    {
        var service = World.GetExistingSystemManaged<BikeshareProbeSystem>();
        var transport = World.GetExistingSystemManaged<DistributionVanSystem>();
        var active = transport?.Trips.FirstOrDefault(t => t.Van != Entity.Null && t.State != 4)?.Van ?? Entity.Null;
        var serviceFollow = service != null && service.FollowDistributionVan && active == van;
        var probeFollow = _control.focusVan && World.GetOrCreateSystemManaged<VanProbeSystem>().Van == van;
        if ((!serviceFollow && !probeFollow) || _focusedVan == van) return;
        var camera = World.GetOrCreateSystemManaged<CameraUpdateSystem>();
        var orbit = camera.orbitCameraController;
        if (orbit == null) return;
        orbit.followedEntity = van;
        if (camera.activeCameraController != null) orbit.TryMatchPosition(camera.activeCameraController);
        orbit.mode = OrbitCameraController.Mode.Follow;
        orbit.zoom = 14;
        orbit.rotation = new Vector3(25,120,0);
        camera.activeCameraController = orbit;
        _focusedVan = van;
        Mod.Log.Debug("City Bikes preview camera follows " + VanProbeJournal.Key(van));
    }

    private void ChooseSignSource()
    {
        if (_signSource != null) return;
        _objectPrefabs.CompleteDependency();
        using var candidates = _objectPrefabs.ToEntityArray(Allocator.Temp);
        var choices = new List<Tuple<int, StaticObjectPrefab, float3, float3>>();
        foreach (var entity in candidates)
        {
            if (_prefabs.GetPrefab<PrefabBase>(entity) is not StaticObjectPrefab prefab || !prefab.isBuiltin || prefab.m_Meshes == null) continue;
            var name = prefab.name.ToLowerInvariant();
            // Stand01/02 are upright base-game signs. Never select an A-frame or another mod's ad replacement.
            if ((!name.StartsWith("stand01") && !name.StartsWith("stand02") && !name.StartsWith("signboard")) ||
                name.Contains("addad_")) continue;
            var bounds = EntityManager.GetComponentData<ObjectGeometryData>(entity).m_Bounds;
            var size = bounds.max - bounds.min;
            if (size.y < 0.8f || size.y > 8 || size.x < 0.3f || size.x > 10 || size.z > 2) continue;
            if (!string.IsNullOrEmpty(_control.signPrefab) && prefab.name != _control.signPrefab) continue;
            var score = (name.StartsWith("stand01") ? 0 : name.StartsWith("stand02") ? 10 : 20) + (int)(math.abs(size.x / size.y - 0.65f) * 10);
            choices.Add(Tuple.Create(score, prefab, bounds.min, bounds.max));
        }
        if (!_candidatesLogged)
        { Mod.Log.Debug("City Bikes sign candidates: " + string.Join("; ", choices.OrderBy(c => c.Item1).Take(20).Select(c => c.Item2.name + " " + (c.Item4-c.Item3)))); _candidatesLogged = true; }
        var selected = choices.OrderBy(c => c.Item1).FirstOrDefault();
        if (selected == null) return;
        _signSource = selected.Item2; _signMin = selected.Item3; _signMax = selected.Item4;
        Mod.Log.Debug("City Bikes reused sign prop: " + _signSource.name);
    }

    private GameObject StationSign()
    {
        var root = new GameObject("CityBikes_StationSign") { hideFlags = HideFlags.HideAndDontSave };
        var size = _signMax - _signMin;
        var scale = _control.signHeight / size.y;
        var meshRoot = new GameObject("Reused_" + _signSource!.name) { hideFlags = HideFlags.HideAndDontSave };
        meshRoot.transform.SetParent(root.transform, false); meshRoot.transform.localScale = Vector3.one * scale;
        meshRoot.transform.localPosition = new Vector3(0, -_signMin.y * scale, 0);
        foreach (var entry in _signSource.m_Meshes.Take(8))
        {
            if (entry.m_Mesh is not RenderPrefab render) continue;
            if (!_borrowedMeshes.TryGetValue(render, out var meshes)) { meshes = render.ObtainMeshes(); if (meshes == null) continue; _borrowedMeshes.Add(render, meshes); }
            if (meshes.Length == 0 || meshes[0] == null) continue;
            var child = new GameObject("Black_" + render.name) { hideFlags = HideFlags.HideAndDontSave };
            child.transform.SetParent(meshRoot.transform, false); child.transform.localPosition = V(entry.m_Position); child.transform.localRotation = Q(entry.m_Rotation);
            child.AddComponent<MeshFilter>().sharedMesh = meshes[0];
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = Enumerable.Repeat(_blackMaterial!, meshes[0].subMeshCount).ToArray();
        }
        // Stand01's frame and feet share one mesh, so there need not be a separate thin board mesh.
        // Fit our own flat backing inside the upright frame; these ratios can be adjusted live.
        var boardCenter = new Vector3((_signMin.x + _signMax.x) * 0.5f * scale,
            _control.signHeight * (_control.signBoardBottom + _control.signBoardTop) * 0.5f,
            (_signMin.z + _signMax.z) * 0.5f * scale + _control.signBoardZ);
        var boardSize = new Vector3(size.x * scale * _control.signBoardWidth,
            _control.signHeight * (_control.signBoardTop - _control.signBoardBottom), 0.002f);
        var boardFace = new Bounds(boardCenter, boardSize);
        var width = math.min(boardFace.size.x * 0.99f, boardFace.size.y * 0.99f * _signArt!.width / _signArt.height);
        var center = boardFace.center + new Vector3(_control.signLogoX, _control.signLogoY, 0);
        var frontZ = boardFace.min.z - 0.003f - _control.signLogoZ;
        var backZ = boardFace.max.z + 0.003f + _control.signLogoZ;
        // Solid two-sided face also replaces native ad planes that rely on the game's decal-only renderer.
        BoardFace(root, boardFace.center, boardFace.size, boardFace.min.z - 0.001f, Quaternion.identity);
        BoardFace(root, boardFace.center, boardFace.size, boardFace.max.z + 0.001f, Quaternion.Euler(0,180,0));
        Panel(root, "FrontLogo", new Vector3(center.x,center.y,frontZ), Quaternion.identity, width, true);
        Panel(root, "BackLogo", new Vector3(center.x,center.y,backZ), Quaternion.Euler(0,180,0), width, true);
        Mod.Log.Debug($"City Bikes sign board {_signSource.name}: center={boardFace.center}, size={boardFace.size}, logo width={width}");
        return root;
    }

    private void BoardFace(GameObject root, Vector3 center, Vector3 size, float z, Quaternion rotation)
    {
        var face = new GameObject("BlackBoardFace") { hideFlags = HideFlags.HideAndDontSave };
        face.transform.SetParent(root.transform, false);
        face.transform.localPosition = new Vector3(center.x, center.y, z);
        face.transform.localRotation = rotation;
        face.transform.localScale = new Vector3(size.x, size.y, 1);
        face.AddComponent<MeshFilter>().sharedMesh = _quad;
        face.AddComponent<MeshRenderer>().sharedMaterial = _blackMaterial;
    }

    protected override void OnUpdate()
    {
        if (GameManager.instance.gameMode != GameMode.Game || (_failed && UnityEngine.Time.unscaledTime < _nextScan)) return;
        try
        {
            if (UnityEngine.Time.unscaledTime >= _nextScan)
            {
                _nextScan = UnityEngine.Time.unscaledTime + 2;
                var stamp = File.GetLastWriteTimeUtc(_controlPath);
                if (stamp != _stamp)
                {
                    var control = new CityBikesBrandingControl();
                    JsonUtility.FromJsonOverwrite(File.ReadAllText(_controlPath), control);
                    if (control == null || !math.isfinite(control.sideWidth) || control.sideWidth <= 0 || control.sideWidth > 3 ||
                        !math.isfinite(control.rearX) || math.abs(control.rearX) > 1.5f ||
                        !math.isfinite(control.signHeight) || control.signHeight < 0.5f || control.signHeight > 4 ||
                        !math.isfinite(control.signBoardBottom) || !math.isfinite(control.signBoardTop) ||
                        control.signBoardBottom < 0 || control.signBoardTop > 1 || control.signBoardTop <= control.signBoardBottom ||
                        !math.isfinite(control.signBoardWidth) || control.signBoardWidth <= 0 || control.signBoardWidth > 1 ||
                        !math.isfinite(control.signBoardZ) || math.abs(control.signBoardZ) > 2)
                        throw new InvalidDataException("Invalid branding dimensions.");
                    if (control.shaderName != _control.shaderName)
                    {
                        if (_logoMaterial != null) Object.Destroy(_logoMaterial);
                        if (_signMaterial != null) Object.Destroy(_signMaterial);
                        if (_blackMaterial != null) Object.Destroy(_blackMaterial);
                        if (_logo != null) Object.Destroy(_logo);
                        if (_signArt != null) Object.Destroy(_signArt);
                        if (_quad != null) Object.Destroy(_quad);
                        if (_letterMesh != null) Object.Destroy(_letterMesh);
                        _logoMaterial = _signMaterial = _blackMaterial = null; _logo = _signArt = null; _quad = _letterMesh = null;
                    }
                    _control = control; _stamp = stamp; ClearVisuals(); _signSource = null; _failed = false;
                }
                if (_failed) return;
                if (_control.enabled)
                {
                    PrepareMaterials(); ChooseSignSource();
                    _buildings.CompleteDependency();
                    using var buildings = _buildings.ToEntityArray(Allocator.Temp);
                    foreach (var entity in buildings)
                    {
                        if (EntityManager.HasComponent<Deleted>(entity)) continue;
                        var prefab = EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab;
                        if (!_stationKinds.TryGetValue(prefab, out var ours))
                        {
                            var resolved = OptionalPrefabLookup.Resolve(
                                () => _prefabs.TryGetPrefab<PrefabBase>(prefab, out var candidate) ? candidate : null);
                            if (resolved == null) continue;
                            ours = BikeshareStationPrefabSystem.IsBikeshare(resolved.name);
                            _stationKinds[prefab] = ours;
                        }
                        if(ours&&_signSource!=null)
                        {
                            if(!_signs.ContainsKey(entity))_signs.Add(entity,StationSign());
                            RefreshSignOffset(entity,prefab,_signs[entity]);
                        }
                    }
                }
                if(CityBikesDiagnostics.Enabled)File.WriteAllText(_statusPath, $"Enabled={_control.enabled}; shader={_logoMaterial?.shader.name}; vanLogos={_vanLogos.Count}; stationSigns={_signs.Count}; source={_signSource?.name}\n");
            }
            if (!_control.enabled) return;
            foreach (var entity in _signs.Keys.ToArray())
            {
                if (!EntityManager.Exists(entity) || EntityManager.HasComponent<Deleted>(entity)) { Object.Destroy(_signs[entity]); _signs.Remove(entity); _signOffsets.Remove(entity); continue; }
                var transform = EntityManager.GetComponentData<Transform>(entity);
                var prefab = EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab;
                var lot = EntityManager.GetComponentData<BuildingData>(prefab).m_LotSize;
                var front = Game.Buildings.BuildingUtils.CalculateFrontPosition(transform, lot.y);
                var rotation = Q(transform.m_Rotation);
                _signs[entity].transform.SetPositionAndRotation(V(front) + rotation * _signOffsets[entity], rotation);
            }
            _vans.CompleteDependency();
            using var vans = _vans.ToEntityArray(Allocator.Temp);
            var live = new HashSet<Entity>();
            foreach (var van in vans)
            {
                if (EntityManager.HasComponent<Deleted>(van)) continue;
                var prefab = EntityManager.GetComponentData<PrefabRef>(van).m_Prefab;
                if (!_vanKinds.TryGetValue(prefab, out var ours))
                { ours = IsBrandedVehicle(_prefabs.GetPrefab<PrefabBase>(prefab).name); _vanKinds[prefab] = ours; }
                if (!ours) { if(_prefabs.GetPrefab<PrefabBase>(prefab).name==HeavyCollectorPrefabSystem.TractorName)FocusDemoVan(van);continue; }
                live.Add(van);
                if (!_vanLogos.TryGetValue(van, out var root)) { if (!PrepareMaterials()) continue; root = _prefabs.GetPrefab<PrefabBase>(prefab).name==HeavyCollectorPrefabSystem.TrailerName?TruckContainer(van):VanLogos(van); _vanLogos.Add(van, root); }
                if (EntityManager.HasComponent<InterpolatedTransform>(van))
                {
                    var transform = EntityManager.GetComponentData<InterpolatedTransform>(van);
                    root.transform.SetPositionAndRotation(V(transform.m_Position), Q(transform.m_Rotation));
                }
                else
                {
                    var transform = EntityManager.GetComponentData<Transform>(van);
                    root.transform.SetPositionAndRotation(V(transform.m_Position), Q(transform.m_Rotation));
                }
                FocusDemoVan(van);
            }
            foreach (var van in _vanLogos.Keys.Where(v => !live.Contains(v)).ToArray()) { Object.Destroy(_vanLogos[van]); _vanLogos.Remove(van); }
        }
        catch (Exception error)
        {
            _failed = true; ClearVisuals();
            Mod.Log.Error(error, "City Bikes appearance probe stopped.");
            if(CityBikesDiagnostics.Enabled)File.WriteAllText(_statusPath, "FAILED: " + error.Message);
        }
    }
}
