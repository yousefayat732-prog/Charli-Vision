using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace CharliVision;

// Explicit restore on next startup, before the application's settings and library are opened.
internal static class OmniRestore
{
    private const string Pending="restore-pending.zip";
    internal static void Stage(string archive,string root)
    {
        VisionDataBackup.Verify(archive);
        Directory.CreateDirectory(root);
        AssertSafe(root,Pending);
        string target=Path.Combine(root,Pending), temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.Copy(archive,temp,false);
            VisionDataBackup.Verify(temp);
            File.Move(temp,target,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    private static void AssertSafe(string root,string relative)
    {
        var p=Path.Combine(root,relative);
        if(!Path.GetFullPath(p).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Unsafe restore path");
        for(string? current=p;current!=null;current=Path.GetDirectoryName(current))
        {
            if((Directory.Exists(current)||File.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new IOException("Restore path is linked.");
            if(string.Equals(current,root,StringComparison.OrdinalIgnoreCase))break;
        }
    }
    internal static string? ApplyPending(string root)
    {
        string archive=Path.Combine(root,Pending);
        if(!File.Exists(archive))return null;
        AssertSafe(root,Pending);
        string transaction=Path.Combine(root,"RestoreTransaction-"+Guid.NewGuid().ToString("N"));
        string extracted=Path.Combine(transaction,"incoming"), old=Path.Combine(transaction,"previous");
        var applied=new List<(string Relative,bool Existed)>();
        try
        {
            var manifest=VisionDataBackup.Verify(archive);
            VisionDataBackup.RestoreToNewDirectory(archive,extracted);
            // Runtime executable paths and automatic analysis permissions must never be imported from an archive.
            var files=manifest.Files.Where(f=>!new[]{"alignment-engine.json","omnisync-index.json","settings.json.last-good"}.Contains(f.Path,StringComparer.OrdinalIgnoreCase)).ToArray();
            if(files.Any(f=>f.Path.Equals("settings.json",StringComparison.OrdinalIgnoreCase)))
            {
                string path=Path.Combine(extracted,"settings.json");
                var settings=System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path))??throw new InvalidDataException("Invalid restored settings");
                settings.OmniAutomaticAi=false;settings.OmniMusicFolders=new();
                SettingsStore.SaveTo(path,settings);
            }
            foreach(var file in files)AssertSafe(root,file.Path.Replace('/',Path.DirectorySeparatorChar));
            // Preserve a complete pre-restore snapshot and every replaced file.
            string snapshot=VisionDataBackup.Create(root);
            foreach(var file in files)
            {
                string rel=file.Path.Replace('/',Path.DirectorySeparatorChar);
                string dest=Path.Combine(root,rel),src=Path.Combine(extracted,rel),previous=Path.Combine(old,rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                bool exists=File.Exists(dest);
                if(exists){Directory.CreateDirectory(Path.GetDirectoryName(previous)!);File.Copy(dest,previous,false);}
                string temp=dest+"."+Guid.NewGuid().ToString("N")+".restore";
                try{File.Copy(src,temp,false);File.Move(temp,dest,true);applied.Add((rel,exists));}
                finally{if(File.Exists(temp))File.Delete(temp);}
            }
            File.Move(archive,Path.Combine(transaction,"applied.zip"));
            return snapshot;
        }
        catch
        {
            foreach(var item in applied.AsEnumerable().Reverse())
            {
                string dest=Path.Combine(root,item.Relative),prev=Path.Combine(old,item.Relative);
                if(item.Existed)File.Copy(prev,dest,true);
                else if(File.Exists(dest))File.Delete(dest);
            }
            if(File.Exists(archive)){Directory.CreateDirectory(transaction);File.Move(archive,Path.Combine(transaction,"failed.zip"),true);}
            throw;
        }
    }
}
