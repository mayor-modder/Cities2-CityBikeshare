using System;
using System.Collections.Generic;
using System.IO;
using Bikeshareprototype;
using Colossal.UI;

internal static class MenuArtworkTests
{
    public static void Run(Action<bool,string> check)
    {
        var root=Path.Combine(Path.GetTempPath(),"city-bikes-menu-test-"+Guid.NewGuid().ToString("N"));
        var icons=Path.Combine(root,"Icons");Directory.CreateDirectory(icons);
        var ui=new TestUISystem();UIManager.defaultUISystem=ui;
        CityBikesMenuArtwork.Dispose();
        CityBikesMenuArtwork.Configure(Path.Combine(root,"BikesharePrototype.dll"),true);
        CityBikesMenuArtwork.TryRegister();
        check(ui.Paths.Count==1&&ui.Paths[0]==icons&&ui.Local,"Menu host resolves Icons beside the game's executable asset rather than Assembly.Location");
        CityBikesMenuArtwork.TryRegister();
        check(ui.Paths.Count==1,"Repeated prefab updates do not register duplicate hosts");
        CityBikesMenuArtwork.Dispose();
        CityBikesMenuArtwork.Configure("",true);CityBikesMenuArtwork.TryRegister();
        CityBikesMenuArtwork.Configure("\0",true);CityBikesMenuArtwork.TryRegister();
        check(ui.Paths.Count==1,"Missing or invalid executable paths cannot crash mod initialization");
        CityBikesMenuArtwork.Configure(Path.Combine(root,"BikesharePrototype.dll"),true);
        UIManager.defaultUISystem=null;CityBikesMenuArtwork.TryRegister();
        check(ui.Paths.Count==1,"Unavailable UI waits without aborting gameplay registration");
        UIManager.defaultUISystem=ui;ui.ThrowOnAdd=true;CityBikesMenuArtwork.TryRegister();
        check(ui.Paths.Count==1,"An artwork host failure cannot abort mod initialization");
        ui.ThrowOnAdd=false;CityBikesMenuArtwork.TryRegister();
        check(ui.Paths.Count==2,"A failed artwork registration can retry when the UI is ready");
        ui.ThrowOnRemove=true;CityBikesMenuArtwork.Dispose();
        CityBikesMenuArtwork.Configure(Path.Combine(root,"missing","BikesharePrototype.dll"),true);CityBikesMenuArtwork.TryRegister();
        check(ui.Paths.Count==2,"Missing icons and disposal errors leave the service lifecycle usable");
        UIManager.defaultUISystem=null;
    }
}

// The harness has no game UI runtime. Keep the real registration/path logic and
// substitute only the external UI host boundary and logger.
namespace Colossal.UI
{
    internal static class UIManager { public static TestUISystem? defaultUISystem; }
    internal sealed class TestUISystem
    {
        public readonly List<string> Paths=new();
        public bool Local,ThrowOnAdd,ThrowOnRemove;
        public void AddHostLocation(string host,string path,bool local)
        {if(ThrowOnAdd)throw new IOException("host unavailable");Paths.Add(path);Local=local;}
        public void RemoveHostLocation(string host,string path)
        {if(ThrowOnRemove)throw new IOException("host disposal unavailable");}
    }
}
namespace Bikeshareprototype
{
    internal static class Mod { public static readonly TestModLog Log=new(); }
    internal sealed class TestModLog { public void Warn(string message){} }
}
