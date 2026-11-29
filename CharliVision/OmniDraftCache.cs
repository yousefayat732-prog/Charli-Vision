using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
namespace CharliVision;

internal static class OmniDraftCache
{
    private static readonly Regex Name = new(@"\A[0-9A-F]{64}\.json\z",RegexOptions.CultureInvariant);
    internal static string Root => Path.Combine(SettingsStore.DirectoryPath,"GenesisResults");
    internal static bool Safe(string path) => File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
    internal static void Prepare(string root)
    {
        Directory.CreateDirectory(root);
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked AI cache.");
    }
    internal static void Trim(string root,long maxBytes=100*1024*1024,int maxEntries=200,DateTime? now=null)
    {
        Prepare(root);
        var utc=now??DateTime.UtcNow;
        var files=new DirectoryInfo(root).EnumerateFiles("*.json").Where(f=>Name.IsMatch(f.Name)&&Safe(f.FullName))
            .OrderByDescending(f=>f.LastWriteTimeUtc).ToArray();
        long total=0;int count=0;
        foreach(var f in files)
        {
            if(f.Length>1000000 || utc-f.LastWriteTimeUtc>TimeSpan.FromDays(30)||count>=maxEntries||total+f.Length>maxBytes)
            {try{f.Delete();}catch(IOException ex){SettingsStore.Log(ex);}continue;}
            total+=f.Length;count++;
        }
    }
    internal static string Summary()
    {
        if(!Directory.Exists(Root))return "0 KI-Entwürfe";
        try
        {
            var files=new DirectoryInfo(Root).EnumerateFiles("*.json").Where(f=>Name.IsMatch(f.Name)&&Safe(f.FullName)).ToArray();
            return $"{files.Length} KI-Entwürfe · {files.Sum(f=>f.Length)/1048576.0:F1} MB";
        }
        catch(Exception ex){SettingsStore.Log(ex);return "KI-Cache nicht lesbar";}
    }
}
