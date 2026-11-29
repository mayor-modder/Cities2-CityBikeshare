using System;
using System.IO;
namespace Bikeshareprototype;
internal static class BoundedJournal
{
    public static bool TryAppend(string path,string line,ref DateTime retryAt,Action<string> warn,
        long maximumBytes=16*1024*1024, bool startOnNewLine=false)
    {
        var now=DateTime.UtcNow;
        if(now<retryAt)return false;
        try
        {
            if (startOnNewLine || retryAt != DateTime.MinValue) FinishLastLine(path);
            Append(path,line,maximumBytes);
            retryAt = DateTime.MinValue;
            return true;
        }
        catch(Exception error) when(error is IOException || error is UnauthorizedAccessException)
        {
            retryAt=now.AddMinutes(1);
            warn(error.Message);
            return false;
        }
    }
    // Keep an interrupted record for replay, but leave the next capture marker
    // on a separate line even when the previous process stopped mid-write.
    private static void FinishLastLine(string path)
    {
        if (!File.Exists(path)) return;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        if (stream.Length == 0) return;
        stream.Position = stream.Length - 1;
        if (stream.ReadByte() != '\n') stream.WriteByte((byte)'\n');
    }

    public static void Append(string path,string line,long maximumBytes=16*1024*1024,int archives=3)
    {
        if(File.Exists(path)&&new FileInfo(path).Length>=maximumBytes)
        {
            for(var n=archives;n>=1;n--)
            {
                var destination=path+"."+n;
                var source=n==1?path:path+"."+(n-1);
                if(!File.Exists(source))continue;
                if(File.Exists(destination))File.Delete(destination);
                File.Move(source,destination);
            }
        }
        File.AppendAllText(path,line+Environment.NewLine);
    }
}
