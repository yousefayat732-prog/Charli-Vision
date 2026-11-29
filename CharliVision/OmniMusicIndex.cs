using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace CharliVision;

internal static class OmniMusicIndex
{
    internal sealed record Entry(string Path,string Title,string Artist,string Album,double Duration,long Bytes,long ModifiedNs,string Sha256,string Isrc);
    internal sealed record Index(int Schema,Entry[] Files,int Scanned,int Errors,bool Truncated);
    private static readonly SemaphoreSlim Gate=new(1,1);
    private static string FilePath => Path.Combine(SettingsStore.DirectoryPath,"omnisync-index.json");
    private static Index Empty => new(1,Array.Empty<Entry>(),0,0,false);
    internal static bool NeedsRefresh => !File.Exists(FilePath)||DateTime.UtcNow-File.GetLastWriteTimeUtc(FilePath)>TimeSpan.FromMinutes(10);
    internal static Index Read()
    {
        try
        {
            if(!File.Exists(FilePath) || new FileInfo(FilePath).Length>16*1024*1024)return Empty;
            var r=JsonSerializer.Deserialize<Index>(File.ReadAllText(FilePath));
            return r is {Schema:1,Files:not null} && r.Files.Length<=10000?r:Empty;
        }
        catch(Exception ex){SettingsStore.Log(ex);return Empty;}
    }
    internal static bool SafeFolder(string path)
    {
        try
        {
            if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!Directory.Exists(path))return false;
            var d=new DirectoryInfo(path);
            if(d.Parent==null)return false;
            for(DirectoryInfo? p=d;p!=null;p=p.Parent)
                if((p.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }catch{return false;}
    }
    internal static bool Authorized(string path,IEnumerable<string> roots)
    {
        try
        {
            if(!Path.IsPathFullyQualified(path)||!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
            var parent=Path.GetDirectoryName(path);
            if(parent==null||!SafeFolder(parent))return false;
            string full=Path.GetFullPath(path);
            return roots.Any(r=>SafeFolder(r)&&full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(r))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
        }catch{return false;}
    }
    internal static string Normalize(string? s)=>string.Join(" ",(s??"").Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    internal static Entry? Match(IEnumerable<Entry> entries,TrackState track)
    {
        if(track.Duration is not TimeSpan duration||duration.TotalSeconds<1||string.IsNullOrWhiteSpace(track.Title)||string.IsNullOrWhiteSpace(track.Artist))return null;
        var candidates=entries.Where(e=>e!=null && Normalize(e.Title)==Normalize(track.Title)&&Normalize(e.Artist)==Normalize(track.Artist)
            && !string.IsNullOrWhiteSpace(track.Album)&&Normalize(e.Album)==Normalize(track.Album)&&double.IsFinite(e.Duration)
            && Math.Abs(e.Duration-duration.TotalSeconds)<=2.0 && e.Sha256?.Length==64).ToArray();
        if(candidates.Length==0||candidates.Select(e=>e.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1)return null;
        return candidates[0];
    }
    internal static async Task<bool> VerifyAsync(Entry e,string[] roots,CancellationToken ct)
    {
        if(!Authorized(e.Path,roots))return false;
        var f=new FileInfo(e.Path);
        if(f.Length!=e.Bytes||f.Length<=0||f.Length>262144000)return false;
        using var stream=File.OpenRead(e.Path);
        return string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)),e.Sha256,StringComparison.OrdinalIgnoreCase);
    }
    internal static async Task<Index> RefreshAsync(string[] roots,CancellationToken token)
    {
        if(!LocalAlignmentService.TryGetConfig(out var env)||env==null)throw new InvalidOperationException("KI-Runtime fehlt. Bitte zuerst installieren.");
        roots=roots.Where(SafeFolder).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
        await Gate.WaitAsync(token);
        string request=Path.Combine(Path.GetTempPath(),"omni-"+Guid.NewGuid().ToString("N")+".json"), output=request+".out";
        try
        {
            await File.WriteAllTextAsync(request,JsonSerializer.Serialize(new{Roots=roots,Previous=Read().Files}),token);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var ct=timeout.Token;
            var psi=new ProcessStartInfo(env.Python){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
            foreach(var s in new[]{"-I","-B","-u",Path.Combine(AppContext.BaseDirectory,"LocalAlignment","omnisync_index.py"),"--request",request,"--output",output})psi.ArgumentList.Add(s);
            using var p=Process.Start(psi)??throw new IOException("Indexer konnte nicht gestartet werden.");
            using var cancel=ct.Register(()=>{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
            var error=p.StandardError.ReadToEndAsync(ct);var stdout=p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);await stdout;var err=await error;
            if(p.ExitCode!=0||!File.Exists(output))throw new IOException("Indexierung fehlgeschlagen: "+err[..Math.Min(500,err.Length)]);
            if(new FileInfo(output).Length>16*1024*1024)throw new IOException("Index zu groß.");
            var index=JsonSerializer.Deserialize<Index>(await File.ReadAllTextAsync(output,ct))??throw new IOException("Index fehlt.");
            if(index.Schema!=1||index.Files==null||index.Files.Length>10000)throw new IOException("Ungültiger Index.");
            index=index with {Files=index.Files.Where(e=>e!=null&&Authorized(e.Path,roots)).ToArray()};
            string temp=FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(index),ct);File.Move(temp,FilePath,true);}
            finally{if(File.Exists(temp))File.Delete(temp);}
            return index;
        }
        finally{if(File.Exists(request))File.Delete(request);if(File.Exists(output))File.Delete(output);Gate.Release();}
    }
}

internal static class OmniQuality
{
    internal static int Rank(LyricResult r)
    {
        if(r.Source.StartsWith("OMNISYNC",StringComparison.Ordinal))return r.Synchronized?(r.Source=="OMNISYNC Forced Alignment"?4:2):0;
        if(r.Source is "Eigene Datei" or "Lokale Audioausrichtung")return 10;
        return r.Quality switch{"Word"=>5,"Line"=>3,"Plain"=>1,_=>0};
    }
    internal static bool Valid(IReadOnlyList<LyricLine> lines,TimeSpan duration)
    {
        if(lines.Count is <1 or >500)return false;
        TimeSpan lastLine=TimeSpan.Zero,lastWord=TimeSpan.Zero;
        foreach(var line in lines)
        {
            if(line.Time<lastLine||line.Time>duration||string.IsNullOrWhiteSpace(line.Text)||line.Text.Length>400)return false;
            lastLine=line.Time;
            if(line.Words is not {Count:>0} words)return false;
            foreach(var w in words)
            {
                if(w.Start<line.Time||w.Start<lastWord||w.End is not TimeSpan end||end<=w.Start||end-w.Start>TimeSpan.FromSeconds(30)||end>duration+TimeSpan.FromMilliseconds(100)||string.IsNullOrWhiteSpace(w.Text))return false;
                lastWord=end;
            }
        }
        return true;
    }
    internal static LyricResult? Draft(LocalAlignmentService.Preview p,TimeSpan duration)
    {
        if(!p.HasWordTiming||!double.IsFinite(p.Coverage)||p.Coverage<.75||p.MatchedWords<3||p.SourceWords<p.MatchedWords||Math.Abs(p.DurationMs-duration.TotalMilliseconds)>2000)return null;
        if(!p.IsTranscription&&(!double.IsFinite(p.TextSimilarity)||p.TextSimilarity<.8))return null;
        var lines=p.ToLyricLines();
        if(!Valid(lines,duration))return null;
        // Forced alignment of explicitly authorized text outranks plain lyrics, but not verified word sync.
        return new LyricResult(lines,"Ungeprüfter KI-Entwurf · "+p.ModelName+" "+p.InferenceDevice,true,p.IsTranscription?"OMNISYNC KI-Transkription":"OMNISYNC Forced Alignment","Word");
    }
    internal static bool Prefer(LyricResult current,LyricResult candidate)=>Rank(candidate)>Rank(current);
}
