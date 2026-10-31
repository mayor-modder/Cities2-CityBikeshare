using System;
using System.IO;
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
        }
        finally{Directory.Delete(root,true);}
    }
}
