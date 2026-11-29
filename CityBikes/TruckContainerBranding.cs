using System;
using Unity.Entities;
using UnityEngine;
namespace Bikeshareprototype;
public partial class CityBikesBrandingSystem
{
    // Logos only. The container body is part of the native vehicle prefab, never a MeshRenderer here.
    private GameObject TruckContainer(Entity trailer)
    {
        var native=World.GetOrCreateSystemManaged<HeavyCollectorPrefabSystem>();
        var container=native.ContainerPrefab??throw new InvalidOperationException("Native container geometry is not ready");
        var root=new GameObject("CityBikes_ContainerLogos_"+VanProbeJournal.Key(trailer)){hideFlags=HideFlags.HideAndDontSave};
        var offset=V(native.ContainerOffset);var min=V(native.ContainerMin);var max=V(native.ContainerMax);
        var margin=_control.truckLogoMargin>0?_control.truckLogoMargin:0.25f;
        var sideWidth=_control.truckLogoWidth>0?_control.truckLogoWidth:1.1f;
        var rearWidth=Mathf.Min(sideWidth,(max.x-min.x)/2-margin-0.08f);
        void Logo(string name,Vector3 position,Quaternion rotation,float width,Vector3 direction)
        {
            var local=position-offset;
            FitToBody(container,local-direction*2,direction,ref local,ref rotation);
            Panel(root,name,local+offset,rotation,width);
        }
        var sideY=min.y+margin+sideWidth*_logo!.height/_logo.width/2;
        Logo("Container left logo",new Vector3(min.x-0.004f,sideY,max.z-margin-sideWidth/2),Quaternion.Euler(0,90,0),sideWidth,Vector3.right);
        Logo("Container right logo",new Vector3(max.x+0.004f,sideY,min.z+margin+sideWidth/2),Quaternion.Euler(0,-90,0),sideWidth,Vector3.left);
        Logo("Container rear logo",new Vector3(min.x+margin+rearWidth/2,min.y+margin+rearWidth*_logo.height/_logo.width/2,min.z-0.004f),Quaternion.identity,rearWidth,Vector3.forward);
        return root;
    }
}
