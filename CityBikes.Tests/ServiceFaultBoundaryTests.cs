using System;
using Bikeshareprototype;
internal static class ServiceFaultBoundaryTests
{
    internal static void Run(Action<bool,string> check)
    {
        var original = new InvalidOperationException("tour failed");
        var diagnostic = new NullReferenceException("vehicle no longer has Transform");
        Exception? reported = null, reportingFailure = null;
        var completed = false;
        ServiceFaultBoundary.Run(() => throw original, e => { reported=e; throw diagnostic; }, e => reportingFailure=e);
        ServiceFaultBoundary.Run(() => completed=true, _ => throw new Exception("unexpected failure"), _ => {});
        check(ReferenceEquals(reported,original), "Original tour failure reaches recovery");
        check(ReferenceEquals(reportingFailure,diagnostic), "Broken diagnostics cannot escape recovery boundary");
        check(completed, "Next tour or rental tick still executes");
        var recovered=false;
        ServiceFaultBoundary.Run(() => throw original, _ => recovered=true, _ => {});
        check(recovered, "Ordinary tour failure retains recovery path");
    }
}
