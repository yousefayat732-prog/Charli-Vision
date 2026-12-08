using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace CharliVision;

internal static class GenesisTranscription
{
    private static readonly SemaphoreSlim Gate = new(1,1);
    internal static string? ModelStateFingerprint(string cache)
    {
        try
        {
            var state = new StringBuilder("genesis-model-state-v1\n");
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (string name in new[] { "asr-models", "genesis-vocals" })
            {
                string root = Path.Combine(cache, name);
                state.Append(name).Append(Directory.Exists(root) ? ":present\n" : ":absent\n");
                if (!Directory.Exists(root)) continue;
                var files = Directory.EnumerateFiles(root, "*", options)
                    .Where(path => !path.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.Ordinal).Take(4097).ToArray();
                if (files.Length > 4096) return null;
                foreach (string path in files)
                {
                    var info = new FileInfo(path);
                    state.Append(Path.GetRelativePath(root, path)).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
                    if (Path.GetFileName(Path.GetDirectoryName(path)) == "refs")
                    {
                        if (info.Length > 1024) return null;
                        state.Append('|').Append(File.ReadAllText(path));
                    }
                    state.Append('\n');
                }
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state.ToString())));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
    internal static Task<LocalAlignmentService.Preview> RunAsync(string audio,string language,IProgress<string>? progress,CancellationToken cancellation,GenesisOptions? options=null)
    {
        options = (options ?? new GenesisOptions()).Resolve();
        return GenesisJobs.Run(options,async token =>
        {
            try{return await RunCoreAsync(audio,language,progress,token,options);}
            catch(InvalidOperationException ex) when(options.Device=="cuda" && !token.IsCancellationRequested && (ex.Message.Contains("cublas",StringComparison.OrdinalIgnoreCase)||ex.Message.Contains("cudnn",StringComparison.OrdinalIgnoreCase)||ex.Message.Contains("CUDA",StringComparison.OrdinalIgnoreCase)||ex.Message.Contains("out of memory",StringComparison.OrdinalIgnoreCase)))
            {
                progress?.Report("GPU-Inferenz nicht verfuegbar; sicherer CPU-Fallback.");
                return await RunCoreAsync(audio,language,progress,token,options with {Device="cpu"});
            }
        },cancellation);
    }

    private static async Task<LocalAlignmentService.Preview> RunCoreAsync(string audio,string language,IProgress<string>? progress,CancellationToken cancellation,GenesisOptions options)
    {
        await Gate.WaitAsync(cancellation);
        try
        {
            return await Task.Run(async () =>
            {
                if(!LocalAlignmentService.TryGetConfig(out var env) || env is null)
                    throw new InvalidOperationException("Lokale KI-Runtime fehlt.");
                if(!File.Exists(audio) || new FileInfo(audio).Length is <=0 or >262144000)
                    throw new InvalidDataException("Ungültige Audiodatei.");
                string worker=Path.Combine(AppContext.BaseDirectory,"LocalAlignment","genesis_transcribe.py");
                if(!File.Exists(worker))throw new FileNotFoundException("GENESIS KI-Worker fehlt.");
                string root=OmniDraftCache.Root;
                OmniDraftCache.Prepare(root);
                string hash;
                using(var input=File.OpenRead(audio)) hash=Convert.ToHexString(await SHA256.HashDataAsync(input,cancellation));
                string workerHash=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(worker,cancellation)));
                string vocalWorker=Path.Combine(AppContext.BaseDirectory,"LocalAlignment","genesis_vocals.py");
                string vocalHash=File.Exists(vocalWorker)?Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(vocalWorker,cancellation))):"missing";
                string manifest=Path.Combine(AppContext.BaseDirectory,"LocalAlignment","asr-model-manifest.json");
                string guard=Path.Combine(AppContext.BaseDirectory,"LocalAlignment","genesis_model_security.py");
                workerHash+="|"+Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(manifest,cancellation)))+"|"+Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(guard,cancellation)));
                foreach(string file in new[]{"requirements-lock.txt","genesis_runtime_policy.py","genesis_audio_input.py"}) workerHash+="|"+Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory,"LocalAlignment",file),cancellation)));
                string? modelState=options.UseCache && !options.Live ? ModelStateFingerprint(env.Cache) : null;
                bool cacheable=options.UseCache && !options.Live && modelState!=null;
                string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash+"|"+language+"|"+workerHash+"|"+vocalHash+"|"+modelState+"|"+options.Model+"|"+options.Profile+"|"+options.Device+"|"+options.Threads+"|"+options.Live+"|"+options.Separation)));
                string cache=Path.Combine(root,key+".json");
                if(cacheable && OmniDraftCache.Safe(cache) && new FileInfo(cache).Length<=1000000 && DateTime.UtcNow-File.GetLastWriteTimeUtc(cache)<TimeSpan.FromDays(30))
                {
                    try
                    {
                        var cached=LocalAlignmentService.Parse(await File.ReadAllTextAsync(cache,cancellation),audio,"");
                        if(cached.IsTranscription && ModelStateFingerprint(env.Cache)==modelState){File.SetLastWriteTimeUtc(cache,DateTime.UtcNow);progress?.Report("100 KI-Entwurf aus lokalem Cache");return cached with {FromCache=true};}
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex){SettingsStore.Log(ex);}
                }
                string output=Path.Combine(root,Guid.NewGuid().ToString("N")+".work.json");
                using var process=new Process();
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromMinutes(15));
                var token=timeout.Token;
                var psi=new ProcessStartInfo(env.Python){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
                foreach(var arg in new[]{"-I","-B","-u",worker,"--audio",audio,"--cache",env.Cache,"--output",output,"--language",language,"--model",options.Model,"--profile",options.Profile,"--threads",options.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture),"--device",options.Device}) psi.ArgumentList.Add(arg);
                psi.ArgumentList.Add("--separation");
                psi.ArgumentList.Add(options.Live || options.Profile=="Eco"?"off":options.Separation);
                if(options.Live)psi.ArgumentList.Add("--live");
                if(options.Device=="cuda")
                {
                    string gpu=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CharliVision.Renaissance.Data","GenesisCuda12");
                    await GenesisCudaIntegrity.VerifyAsync(gpu,token);
                    psi.Environment["PATH"]=gpu+Path.PathSeparator+(psi.Environment.TryGetValue("PATH",out var oldPath)?oldPath:"");
                }
                psi.Environment["HF_HUB_OFFLINE"]="1";
                psi.Environment["PYTHONUTF8"]="1";
                process.StartInfo=psi;
                try
                {
                    if(!process.Start())throw new IOException("KI-Worker konnte nicht gestartet werden.");
                    using var registration=token.Register(()=>{try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
                    var errorTask=Task.Run(async ()=>{
                        var error=new StringBuilder();
                        while(await process.StandardError.ReadLineAsync() is string line){if(error.Length<1500)error.AppendLine(line);}
                        return error.ToString();
                    });
                    while(await process.StandardOutput.ReadLineAsync(token) is string line)
                        if(line.StartsWith("PROGRESS\t",StringComparison.Ordinal))progress?.Report(line.Replace('\t',' '));
                        else if(options.Live && (line=="LIVE_READY" || line.StartsWith("PARTIAL\t",StringComparison.Ordinal)))progress?.Report(line);
                    await process.WaitForExitAsync(token);
                    string error=await errorTask;
                    if(process.ExitCode!=0 || !File.Exists(output))throw new InvalidOperationException("KI-Transkription: "+error[..Math.Min(1000,error.Length)]);
                    if(new FileInfo(output).Length>1000000)throw new InvalidDataException("KI-Ergebnis zu groß.");
                    var result=LocalAlignmentService.Parse(await File.ReadAllTextAsync(output,token),audio,"");
                    if(!result.IsTranscription)throw new InvalidDataException("Unbekannte KI-Ergebnisquelle.");
                    using(var input=File.OpenRead(audio))
                        if(Convert.ToHexString(await SHA256.HashDataAsync(input,token))!=hash)throw new IOException("Audiodatei wurde verändert.");
                    if(cacheable && ModelStateFingerprint(env.Cache)==modelState){if(File.Exists(cache)&&!OmniDraftCache.Safe(cache))throw new IOException("Linked cache file.");File.Move(output,cache,true);OmniDraftCache.Trim(root);}
                    return result;
                }
                finally
                {
                    try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                    if(File.Exists(output))File.Delete(output);
                    string temp=Path.ChangeExtension(output,".tmp");
                    if(File.Exists(temp))File.Delete(temp);
                }
            },cancellation);
        }
        finally{Gate.Release();}
    }
}

