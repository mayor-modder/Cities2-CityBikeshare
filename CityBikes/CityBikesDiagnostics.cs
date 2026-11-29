using System;
using System.IO;

namespace Bikeshareprototype;

// Support captures are optional. Test controls require an explicitly compiled development build.
internal static class CityBikesDiagnostics
{
    private static bool _enabled;
    private static string? _preferencePath;
    private static Action<string>? _reportError;
    public static uint PreferenceRevision { get; private set; }
    public static bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled != value) PreferenceRevision++;
            _enabled=value;
            if(string.IsNullOrEmpty(_preferencePath))return;
            string temporary=_preferencePath+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_preferencePath)!);
                File.WriteAllText(temporary,value ? "true" : "false");
                if(File.Exists(_preferencePath))File.Replace(temporary,_preferencePath,null);
                else File.Move(temporary,_preferencePath);
            }
            catch(Exception error) { _reportError?.Invoke("Could not save support diagnostics preference: "+error.Message); }
            finally { try { if(File.Exists(temporary))File.Delete(temporary); } catch { } }
        }
    }
    public static void Initialize(string? path, Action<string> reportError)
    {
        _preferencePath=path;_reportError=reportError;_enabled=false;
        if(string.IsNullOrEmpty(path)||!File.Exists(path))return;
        try
        {
            if(!bool.TryParse(File.ReadAllText(path).Trim(),out _enabled))
                throw new FormatException("Expected true or false.");
        }
        catch(Exception error) { _enabled=false;reportError("Could not load support diagnostics preference: "+error.Message); }
    }
    public static bool DevelopmentBuild
    {
        get
        {
#if CITYBIKES_DEVELOPMENT
            return true;
#else
            return false;
#endif
        }
    }
}
