using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text.Json;
using System.Linq;
namespace CharliVision;

internal sealed record GenesisOptions(string Profile="Balanced",string Model="auto",string Device="cpu",int Threads=4,bool GamingProtection=true,bool UseCache=true,bool Live=false,string Separation="auto")
{
    internal static GenesisOptions From(AppSettings s) => new(
        s.GenesisProfile is "Eco" or "Balanced" or "Maximum Quality" or "Gaming" or "Automatic" ? s.GenesisProfile : "Balanced",
        GenesisModelManager.Models.Contains(s.GenesisModel) ? s.GenesisModel : "auto",
        s.GenesisDevice is "cpu" or "cuda" ? s.GenesisDevice : "cpu",
        s.GenesisProfile=="Eco" ? Math.Min(2,Math.Clamp(s.GenesisThreads,1,4)) : Math.Clamp(s.GenesisThreads,1,4),
        s.GenesisGamingProtection,s.GenesisUseCache,Separation:s.GenesisSeparation is "off" or "auto" or "always" ? s.GenesisSeparation : "auto");

    internal GenesisOptions Resolve()
    {
        if(Profile!="Automatic")return this;
        long available=GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        bool low=available<4L*1024*1024*1024 || Environment.ProcessorCount<4;
        return this with {Profile=low?"Eco":"Balanced",Model="auto",Threads=low?Math.Min(2,Threads):Math.Min(4,Threads),
            Separation=low?"off":Separation};
    }
}

internal static class GenesisJobs
{
    private static readonly SemaphoreSlim Gate=new(1,1);
    internal static Task<T> Run<T>(GenesisOptions options,Func<CancellationToken,Task<T>> work,CancellationToken cancellation)
        => RunWithProbe(options,work,cancellation,DisplayProbe.FullscreenForeground);

    // Probe injection is internal and used by regression tests only.
    internal static async Task<T> RunWithProbe<T>(GenesisOptions options,Func<CancellationToken,Task<T>> work,
        CancellationToken cancellation,Func<bool> fullscreenForeground)
    {
        void EnsureAllowed()
        {
            cancellation.ThrowIfCancellationRequested();
            if(options.Profile=="Gaming")throw new InvalidOperationException("Gaming-Profil: KI-Analyse ist deaktiviert.");
            if(options.GamingProtection && fullscreenForeground())throw new InvalidOperationException("Gaming-Schutz: Vollbildanwendung aktiv.");
        }
        EnsureAllowed();
        await Gate.WaitAsync(cancellation);
        try
        {
            // A game may have entered fullscreen while this request was queued.
            EnsureAllowed();
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            Timer? timer=null;
            try
            {
                if(options.GamingProtection)
                    timer=new Timer(_=>{
                        if(fullscreenForeground())
                            try{linked.Cancel();}catch(ObjectDisposedException){}
                    },null,TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(1));
                linked.Token.ThrowIfCancellationRequested();
                var result=await work(linked.Token);
                linked.Token.ThrowIfCancellationRequested();
                return result;
            }
            finally
            {
                // Wait for in-flight callbacks before releasing the job gate
                // and disposing the linked cancellation source.
                if(timer!=null)await timer.DisposeAsync();
            }
        }
        finally{Gate.Release();}
    }
}

internal static class GenesisModelManager
{
    internal static readonly string[] Models={"auto","tiny.en","tiny","base.en","base","small.en","small","medium","turbo"};
    internal static async Task<string> RunAsync(string action,string model,GenesisOptions options,IProgress<string>? progress,CancellationToken cancellation)
    {
        if(action is not ("list" or "download" or "remove") || !Models.Contains(model) || model=="auto" && action!="list")
            throw new ArgumentException("Invalid model operation.");
        return await GenesisJobs.Run(options,async token=>
        {
            if(!LocalAlignmentService.TryGetConfig(out var env) || env is null)throw new InvalidOperationException("Lokale KI-Runtime fehlt.");
            string script=Path.Combine(AppContext.BaseDirectory,"LocalAlignment","genesis_models.py");
            if(!File.Exists(script))throw new FileNotFoundException("Modellverwaltung fehlt.");
            using var p=new Process();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            var ct=timeout.Token;
            var psi=new ProcessStartInfo(env.Python){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
            foreach(string a in new[]{"-I","-B","-u",script,"--cache",env.Cache,"--action",action,"--model",model=="auto"?"tiny":model})psi.ArgumentList.Add(a);
            psi.Environment["PYTHONUTF8"]="1";
            psi.Environment["HF_HUB_DISABLE_TELEMETRY"]="1";
            p.StartInfo=psi;
            if(!p.Start())throw new IOException("Model worker did not start.");
            using var cancel=ct.Register(()=>{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
            var err=Task.Run(async()=>{var b=new StringBuilder();while(await p.StandardError.ReadLineAsync() is string s){if(b.Length<2000)b.AppendLine(s);}return b.ToString();});
            string result="";
            try
            {
                while(await p.StandardOutput.ReadLineAsync(ct) is string s)
                {
                    if(s.StartsWith("PROGRESS\t",StringComparison.Ordinal))progress?.Report(s.Replace('\t',' '));
                    if(s.StartsWith("RESULT\t",StringComparison.Ordinal))result=s[7..];
                }
                await p.WaitForExitAsync(ct);
                var error=await err;
                if(p.ExitCode!=0)throw new InvalidOperationException("Model manager: "+error[..Math.Min(error.Length,1200)]);
                if(action=="list")
                {
                    using var j=JsonDocument.Parse(result);
                    var models=j.RootElement.GetProperty("models").EnumerateArray()
                        .Select(x=>x.GetProperty("name").GetString()+": "+(x.GetProperty("installed").GetBoolean()?$"{x.GetProperty("bytes").GetInt64()/1048576.0:F1} MB":"nicht installiert"));
                    return string.Join(" | ",models)+$" | CPU-Kerne logisch: {j.RootElement.GetProperty("logical_cores").GetInt32()} | CUDA-Geräte: {j.RootElement.GetProperty("cuda_devices").GetInt32()} | Freier Speicher: {j.RootElement.GetProperty("free_bytes").GetInt64()/1073741824.0:F1} GB";
                }
                return action=="download"?"Modell heruntergeladen und anhand der Anbieter-Prüfdaten verifiziert.":"Modell entfernt.";
            }
            finally{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
        },cancellation);
    }
}
