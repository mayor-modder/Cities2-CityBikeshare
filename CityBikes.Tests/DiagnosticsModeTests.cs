using System;
using System.IO;
using Bikeshareprototype;
internal static class DiagnosticsModeTests
{
    public static void Run(Action<bool,string> check)
    {
        check(!CityBikesDiagnostics.Enabled,"Public build starts without support captures");
#if CITYBIKES_DEVELOPMENT
        check(CityBikesDiagnostics.DevelopmentBuild,"Explicit development build enables research controls");
#else
        check(!CityBikesDiagnostics.DevelopmentBuild,"Public build ignores test controls");
        CityBikesDiagnostics.Enabled=true;
        check(!CityBikesDiagnostics.DevelopmentBuild,"Enabling support captures cannot enable destructive test controls");
#endif
        var directory=Path.Combine(Path.GetTempPath(),"CityBikes-diagnostics-"+Guid.NewGuid().ToString("N"));
        var file=Path.Combine(directory,"support-diagnostics.txt");
        int errors=0;
        try
        {
            CityBikesDiagnostics.Initialize(file,_=>errors++);
            check(!CityBikesDiagnostics.Enabled,"First installation remains opt-in");
            CityBikesDiagnostics.Enabled=true;
            CityBikesDiagnostics.Initialize(file,_=>errors++);
            check(CityBikesDiagnostics.Enabled,"Enabled support setting survives a new initialization");
            check(!CityBikesDiagnostics.DevelopmentBuild,"Restored diagnostics never enables fault probes");
            CityBikesDiagnostics.Enabled=false;
            CityBikesDiagnostics.Initialize(file,_=>errors++);
            check(!CityBikesDiagnostics.Enabled,"Disabled preference also survives restart");
            File.WriteAllText(file,"invalid");
            CityBikesDiagnostics.Initialize(file,_=>errors++);
            check(!CityBikesDiagnostics.Enabled && errors==1,"Corrupt preference falls back safely and reports the error");
            CityBikesDiagnostics.Initialize(directory,_=>errors++);
            CityBikesDiagnostics.Enabled=true;
            check(CityBikesDiagnostics.Enabled && errors==2,"Persistence failure does not stop support capture or gameplay");
        }
        finally
        {
            CityBikesDiagnostics.Initialize(null!,_=>{});
            if(Directory.Exists(directory))Directory.Delete(directory,true);
        }
        CityBikesDiagnostics.Enabled=false;
        check(!CityBikesDiagnostics.Enabled,"Support capture can be turned off again without changing gameplay");
    }
}