using System;
using System.IO;
using Colossal.UI;
namespace Bikeshareprototype;

internal static class CityBikesMenuArtwork
{
    private const string Host="citybikes";
    private static string _path="";
    private static string? _executablePath;
    private static bool _registered,_warnedMissing,_local;
    internal static void Configure(string? executablePath,bool local)
    {_executablePath=executablePath;_local=local;_warnedMissing=false;}
    internal static void TryRegister()
    {
        if(_registered)return;
        try
        {
            // The native loader uses Assembly.Load(byte[]), so Assembly.Location
            // is empty. The executable asset supplies the actual installed path.
            if(string.IsNullOrWhiteSpace(_executablePath))return;
            var directory=Path.GetDirectoryName(_executablePath);
            if(string.IsNullOrEmpty(directory)||!Path.IsPathRooted(directory))return;
            _path=Path.Combine(directory,"Icons");
            if(!Directory.Exists(_path))
            {WarnOnce("City Bikes menu artwork is missing from the installed mod's Icons folder.");return;}
            var ui=UIManager.defaultUISystem;
            if(ui==null)return; // Prefab updates retry if the UI is not ready at mod load.
            ui.AddHostLocation(Host,_path,_local);_registered=true;
        }
        catch(Exception error){WarnOnce("City Bikes menu artwork deferred: "+error.Message);}
    }
    private static void WarnOnce(string message)
    {
        if(_warnedMissing)return;
        _warnedMissing=true;
        // Optional artwork and its diagnostics must not prevent gameplay startup.
        try{Mod.Log.Warn(message);}catch{}
    }
    internal static void Dispose()
    {
        try{if(_registered)UIManager.defaultUISystem?.RemoveHostLocation(Host,_path);}
        catch(Exception error){WarnOnce("City Bikes menu artwork cleanup failed: "+error.Message);}
        finally{_registered=false;_warnedMissing=false;_path="";_executablePath=null;_local=false;}
    }
}
