using System;
using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.Linq;
namespace CharliVision.Renaissance;
internal sealed record MigrationPlan(string SourceSha256,RenaissanceSettings Before,RenaissanceSettings After,string[] Changes);
internal static class RenaissanceMigration
{
    internal static string BetaSettings=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"CharliVision","settings.json");
    internal static MigrationPlan Preview(string source,RenaissanceSettings current){
        var info=new FileInfo(source);
        if(!info.Exists||info.Length is <=0 or >262144||(info.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Invalid Beta settings.");
        byte[] raw=File.ReadAllBytes(source);
        using var doc=JsonDocument.Parse(raw,new JsonDocumentOptions{MaxDepth=12});
        var old=doc.RootElement;if(old.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid Beta schema.");
        var copy=Clone(current);var changes=new System.Collections.Generic.List<string>();
        if(old.TryGetProperty("ReducedMotion",out var reduced)&&reduced.ValueKind is JsonValueKind.True or JsonValueKind.False){
            copy.ReducedMotion=reduced.GetBoolean();if(copy.ReducedMotion!=current.ReducedMotion)changes.Add("Bewegung reduzieren: "+copy.ReducedMotion);
        }
        if(old.TryGetProperty("HyperPulseEnabled",out var hyper)&&hyper.ValueKind is JsonValueKind.True or JsonValueKind.False){
            copy.Profile=copy.ReducedMotion?"Reduced Motion":hyper.GetBoolean()?"Hyper":"Balanced";
            if(copy.Profile!=current.Profile)changes.Add("Darstellungsprofil: "+copy.Profile);
        }
        return new(Convert.ToHexString(SHA256.HashData(raw)),Clone(current),copy,changes.ToArray());
    }
    internal static RenaissanceSettings Commit(MigrationPlan plan,string source,string targetRoot){
        var actual=Preview(source,plan.Before);
        if(actual.SourceSha256!=plan.SourceSha256)throw new IOException("Beta settings changed after preview.");
        Directory.CreateDirectory(targetRoot);
        string current=Path.Combine(targetRoot,"settings.json"),backup=Path.Combine(targetRoot,"migration-rollback-v1.json");
        if(File.Exists(current)){
            if(new FileInfo(current).Length>65536)throw new IOException("Unexpected existing Renaissance profile.");
            var disk=JsonSerializer.Deserialize<RenaissanceSettings>(File.ReadAllText(current));
            if(disk==null||JsonSerializer.Serialize(disk)!=JsonSerializer.Serialize(plan.Before))throw new IOException("Renaissance settings changed after preview.");
        }
        if(File.Exists(backup))throw new IOException("Existing rollback record must be resolved first.");
        Atomic(backup,JsonSerializer.Serialize(new RollbackRecord(1,File.Exists(current),plan.Before,plan.SourceSha256)));
        try{Atomic(current,JsonSerializer.Serialize(plan.After));}
        catch{File.Delete(backup);throw;}
        return Clone(plan.After);
    }
    internal static RenaissanceSettings Rollback(string targetRoot){
        string current=Path.Combine(targetRoot,"settings.json"),backup=Path.Combine(targetRoot,"migration-rollback-v1.json");
        if(!File.Exists(backup)||new FileInfo(backup).Length>65536)throw new IOException("No valid migration backup.");
        var record=JsonSerializer.Deserialize<RollbackRecord>(File.ReadAllText(backup));
        if(record==null||record.Schema!=1||record.Settings.SchemaVersion!=1)throw new InvalidDataException("Unknown rollback schema.");
        // Restore the pre-import settings, not the Beta file. Keep the prior-state
        // settings explicit even if the V13 profile had not yet been persisted.
        Atomic(current,JsonSerializer.Serialize(record.Settings));
        File.Delete(backup);
        return Clone(record.Settings);
    }
    internal static bool HasRollback(string root)=>File.Exists(Path.Combine(root,"migration-rollback-v1.json"));
    private static RenaissanceSettings Clone(RenaissanceSettings s)=>JsonSerializer.Deserialize<RenaissanceSettings>(JsonSerializer.Serialize(s))!;
    private static void Atomic(string path,string json){
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){byte[] b=System.Text.Encoding.UTF8.GetBytes(json);f.Write(b);f.Flush(true);}File.Move(tmp,path,true);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    private sealed record RollbackRecord(int Schema,bool PreviousFileExisted,RenaissanceSettings Settings,string SourceHash);
}
