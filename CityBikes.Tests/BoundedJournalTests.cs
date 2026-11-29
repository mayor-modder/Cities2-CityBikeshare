using System;
using System.IO;
using System.Linq;
using Bikeshareprototype;
internal static class BoundedJournalTests
{
    public static void Run(Action<bool,string> check)
    {
        var root=Path.Combine(Path.GetTempPath(),"city-bikes-journal-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path=Path.Combine(root,"events.jsonl");
            for(var n=0;n<20;n++)BoundedJournal.Append(path,"event-"+n,15,3);
            check(Directory.GetFiles(root).Length==4,"journals retain one active file and three archives");
            check(File.ReadAllText(path).Contains("event-19"),"latest evidence remains in active journal");
            check(File.ReadAllLines(path+".1").Length>0,"rotation preserves complete records");
            var warnings=0;
            var retry=DateTime.MinValue;
            using(var reader=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            {
                if(Environment.OSVersion.Platform==PlatformID.Win32NT)
                {
                    var blocked = BoundedJournal.TryAppend(path,"blocked",ref retry,_=>warnings++,1);
                    var skipped = BoundedJournal.TryAppend(path,"still blocked",ref retry,_=>warnings++,1);
                    check(!blocked&&!skipped&&warnings==1&&retry>DateTime.UtcNow,
                        "A blocked or suppressed append reports that the record was not written");
                }
            }
            retry = DateTime.MinValue;
            check(BoundedJournal.TryAppend(path,"capture resumed",ref retry,_=>warnings++,1) &&
                File.ReadAllText(path).Contains("capture resumed"),
                "A successful append after backoff reports that the new capture record was written");
            File.AppendAllText(path, "{\"partial\":");
            retry = DateTime.UtcNow.AddSeconds(-1);
            check(BoundedJournal.TryAppend(path, "new run marker", ref retry, _=>warnings++) &&
                File.ReadAllLines(path).SequenceEqual(new[] { "capture resumed", "{\"partial\":", "new run marker" }),
                "Write recovery keeps the unfinished record and starts the new run on a clean line");
        }
        finally{Directory.Delete(root,true);}
    }
}
