using System;
using System.Collections.Generic;
using System.Linq;
using Game.Prefabs;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Object=UnityEngine.Object;
namespace Bikeshareprototype;
public partial class CityBikesBrandingSystem
{
    private readonly Dictionary<RenderPrefab,Material[]> _containerMaterials=new Dictionary<RenderPrefab,Material[]>();
    private Material? _containerFallback;
    private void ClearContainerMaterials()
    {
        foreach(var pair in _containerMaterials)
        {
            foreach(var material in pair.Value)if(material!=null&&material!=_containerFallback)Object.Destroy(material);
            pair.Key.ReleaseMaterials();
        }
        _containerMaterials.Clear();
        if(_containerFallback!=null)Object.Destroy(_containerFallback);
        _containerFallback=null;
    }
    private Material ContainerFallback()
    {
        if(_containerFallback!=null)return _containerFallback;
        var shader=Shader.Find("HDRP/Lit");
        if(shader==null||!shader.isSupported)throw new InvalidOperationException("A lit HDRP material is required for the truck container");
        var paint=_control.truckPaint>0?_control.truckPaint:0.035f;
        _containerFallback=new Material(shader){name="Bikeshare black painted metal",hideFlags=HideFlags.HideAndDontSave};
        _containerFallback.SetColor("_BaseColor",new Color(paint,paint,paint,1));
        _containerFallback.SetFloat("_Metallic",0.25f);
        _containerFallback.SetFloat("_Smoothness",_control.truckSmoothness>0?_control.truckSmoothness:0.4f);
        _containerFallback.SetFloat("_SurfaceType",0);_containerFallback.SetFloat("_ZWrite",1);_containerFallback.renderQueue=2000;
        ConfigureContainerDecals(_containerFallback);
        return _containerFallback;
    }
    private Material[] ContainerMaterials(RenderPrefab render,int count)
    {
        if(_containerMaterials.TryGetValue(render,out var cached))return cached;
        var native=render.ObtainMaterials(false)??Array.Empty<Material>();
        foreach(var source in native)
            Mod.Log.Info("Container source shader="+source.shader.name+"; VT="+source.IsKeywordEnabled("ENABLE_VT")+
                "; copied maps="+string.Join(",",new[]{"_BaseColorMap","_NormalMap","_MaskMap"}.Where(source.HasProperty).Select(k=>k+"="+(source.GetTexture(k)?.name??"none"))));
        var materials=new Material[count];
        for(var i=0;i<count;i++)
        {
            var source=native.Length>0?native[Math.Min(i,native.Length-1)]:null;
            Material material;
            if(source!=null&&_control.truckMaterialMode!="lit")
            {
                material=new Material(source){name="Bikeshare black "+source.name,hideFlags=HideFlags.HideAndDontSave,enableInstancing=false};
                var paint=_control.truckPaint>0?_control.truckPaint:0.035f;
                var tinted=false;var colors=new List<string>();
                for(var p=0;p<material.shader.GetPropertyCount();p++)
                {
                    if(material.shader.GetPropertyType(p)!=ShaderPropertyType.Color)continue;
                    var key=material.shader.GetPropertyName(p);colors.Add(key);
                    var lower=key.ToLowerInvariant();
                    if(!lower.Contains("color")&&!lower.Contains("tint"))continue;
                    if(new[]{"emiss","specular","selection","transmission","subsurface","iridescence"}.Any(lower.Contains))continue;
                    material.SetColor(key,new Color(paint,paint,paint,1));tinted=true;
                }
                Mod.Log.Info($"Bikeshare container native material: {source.name}; shader={source.shader.name}; colors={string.Join(",",colors)}; textures={string.Join(",",source.GetTexturePropertyNames())}; tinted={tinted}");
                if(!tinted){Object.Destroy(material);material=LitContainerCopy(source);}
            }
            else material=LitContainerCopy(source);
            ConfigureContainerDecals(material);
            materials[i]=material;
        }
        Mod.Log.Info("Container decal reception="+_control.truckReceiveDecals+"; shader="+materials[0].shader.name);
        _containerMaterials.Add(render,materials);return materials;
    }
    private void ConfigureContainerDecals(Material material)
    {
        if(!material.HasProperty("_SupportDecals"))return;
        material.SetFloat("_SupportDecals",_control.truckReceiveDecals?1:0);
        // Match HDRP BaseLitAPI.SetupBaseLitKeywords without changing unrelated render state.
        if(_control.truckReceiveDecals)material.DisableKeyword("_DISABLE_DECALS");
        else material.EnableKeyword("_DISABLE_DECALS");
    }
    private Material LitContainerCopy(Material? source)
    {
        var material=new Material(ContainerFallback()){hideFlags=HideFlags.HideAndDontSave};
        if(source==null)return material;
        foreach(var key in new[]{"_BaseColorMap","_NormalMap","_MaskMap","_DetailMap","_DetailNormalMap"})
        {
            if(!source.HasProperty(key)||source.GetTexture(key)==null||!material.HasProperty(key))continue;
            material.SetTexture(key,source.GetTexture(key));
            material.SetTextureScale(key,source.GetTextureScale(key));material.SetTextureOffset(key,source.GetTextureOffset(key));
            if(key=="_NormalMap")material.EnableKeyword("_NORMALMAP_TANGENT_SPACE");
            if(key=="_MaskMap")material.EnableKeyword("_MASKMAP");
            if(key=="_DetailMap")material.EnableKeyword("_DETAIL_MAP");
        }
        Mod.Log.Info("Bikeshare container uses lit black metal with native surface maps from "+source.name);
        return material;
    }
}
