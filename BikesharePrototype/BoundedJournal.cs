using System;
using System.IO;
namespace Bikeshareprototype;
internal static class BoundedJournal
{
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
