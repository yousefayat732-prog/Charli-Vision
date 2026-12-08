using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CharliVision.Renaissance;

internal static class Identity
{
    internal static string Normal(string? value) => string.Join(" ",(value??"").Normalize(NormalizationForm.FormKC).ToUpperInvariant().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    internal static string Resolve(JsonElement query,JsonElement candidates)
    {
        static string Read(JsonElement e,string k)=>e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        static long? Duration(JsonElement e)=>e.TryGetProperty("durationMs",out var v)&&v.TryGetInt64(out long n)&&n>0?n:null;
        var matches=new List<string>();bool review=false;
        foreach(var c in candidates.EnumerateArray()){
            if(Normal(Read(query,"title"))==""||Normal(Read(query,"artist"))==""||Normal(Read(query,"title"))!=Normal(Read(c,"title"))||Normal(Read(query,"artist"))!=Normal(Read(c,"artist")))continue;
            bool conflict=false,strongMatch=false;
            foreach(string k in new[]{"isrc","recordingId","providerTrackId"}){
                string a=Normal(Read(query,k)),b=Normal(Read(c,k));
                if(a!=""&&b!=""){if(a!=b){conflict=true;break;}strongMatch=true;}
            }
            if(conflict)continue;
            foreach(string k in new[]{"language","version","disambiguation","album"}){
                string a=Normal(Read(query,k)),b=Normal(Read(c,k));
                // Identical recording IDs may occur on more than one release.
                // All other explicit version/language conflicts still reject.
                if(k=="album"&&strongMatch)continue;
                if(a!=""&&b!=""&&a!=b){conflict=true;break;}
            }
            if(conflict)continue;
            long? q=Duration(query),d=Duration(c);
            if(q==null||d==null){review=true;continue;}
            if(Math.Abs(q.Value-d.Value)>2000)continue;
            matches.Add(Read(c,"id"));
        }
        return matches.Count>1?"AMBIGUOUS":matches.Count==1&&!review?matches[0]:review?"REVIEW":"UNKNOWN";
    }
}
internal sealed class Timeline
{
    private double _anchor,_rate=1;private long _tick;private bool _playing;private double? _duration;
    internal void Set(double position,double? duration,bool playing,double rate,long tick){_anchor=Math.Max(0,position);_duration=duration;_playing=playing;_rate=double.IsFinite(rate)?Math.Clamp(rate,0,4):1;_tick=tick;}
    internal double At(long tick){double p=_anchor+(_playing?Math.Max(0,tick-_tick)*1000.0/Stopwatch.Frequency*_rate:0);return Math.Clamp(p,0,_duration??double.MaxValue);}
}
internal sealed class EpochGate : IDisposable
{
    private readonly object _gate=new();private CancellationTokenSource _cts=new();private long _epoch;
    internal (long Epoch,CancellationToken Token) Advance(){lock(_gate){_cts.Cancel();_cts.Dispose();_cts=new();return(++_epoch,_cts.Token);}}
    internal bool Accept(long epoch){lock(_gate)return epoch==_epoch&&!_cts.IsCancellationRequested;}
    public void Dispose(){lock(_gate){_cts.Cancel();_cts.Dispose();}}
}
internal static class V13Paths
{
    internal const string AppId="CharliVision.Renaissance";
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),AppId);
    internal static readonly string Local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),AppId+".Data");
    internal static void Save<T>(string name,T value){
        Directory.CreateDirectory(Root);string p=Path.Combine(Root,name),tmp=p+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(tmp,JsonSerializer.Serialize(value));File.Move(tmp,p,true);}finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
internal static class CoreQa
{
    internal static int Run(string input){
        var rows=new List<string>();int fails=0;
        void Check(string id,bool ok){rows.Add((ok?"PASS ":"FAIL ")+id);if(!ok)fails++;}
        using(var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(input,"TESTS","FIXTURES","identity_cases.json")))){
            foreach(var c in doc.RootElement.GetProperty("cases").EnumerateArray()){
                string actual=Identity.Resolve(c.GetProperty("query"),c.GetProperty("candidates"));Check(c.GetProperty("id").GetString()+": "+actual,actual==c.GetProperty("expected").GetString());
            }
        }
        using(var gate=new EpochGate()){
            var old=gate.Advance();bool ok=true;
            for(int i=0;i<100;i++){var next=gate.Advance();ok &= old.Token.IsCancellationRequested&&!gate.Accept(old.Epoch)&&gate.Accept(next.Epoch);old=next;}
            Check("100 epoch invalidations",ok);
        }
        var clock=new Timeline();clock.Set(10000,50000,false,1,0);Check("paused clock",clock.At(3*Stopwatch.Frequency)==10000);
        clock.Set(40000,50000,true,1,0);clock.Set(10000,50000,true,1,Stopwatch.Frequency);Check("backward seek",clock.At(Stopwatch.Frequency)==10000);
        clock.Set(10000,50000,true,1.5,0);Check("playback rate",Math.Abs(clock.At(2*Stopwatch.Frequency)-13000)<.001);
        Directory.CreateDirectory(V13Paths.Root);File.WriteAllLines(Path.Combine(V13Paths.Root,"core-qa.txt"),rows);return fails==0?0:1;
    }
}
