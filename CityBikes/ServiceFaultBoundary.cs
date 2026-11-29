using System;
namespace Bikeshareprototype;
internal static class ServiceFaultBoundary
{
    public static void Run(Action operation, Action<Exception> failed, Action<Exception> reportingFailed)
    {
        try { operation(); }
        catch (Exception error)
        {
            try { failed(error); }
            catch (Exception reportingError) { reportingFailed(reportingError); }
        }
    }
}
