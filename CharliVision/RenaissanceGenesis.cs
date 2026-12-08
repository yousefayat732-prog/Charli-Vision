using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace CharliVision.Renaissance;
internal sealed record GenesisResult(LocalLyrics Lyrics,double Coverage,int Matched,int SourceWords,string Device,string Model);
internal static class RenaissanceGenesis
{
    internal static string Root=>Path.Combine(V13Paths.Local,"Genesis");
    internal static string Python=>Path.Combine(Root,"venv","Scripts","python.exe");
    internal static string Models=>Path.Combine(Root,"models");
    internal static bool Ready=>File.Exists(Python)&&Directory.Exists(Models);
    private static readonly string[] AudioExtensions={".wav",".mp3",".flac",".m4a",".aac",".wma",".ogg",".opus"};
    internal static async Task<GenesisResult> Analyze(string audio,string? ownText,string language,bool permitted,CancellationToken cancel,IProgress<int>? progress=null)
    {
        if(!permitted)throw new UnauthorizedAccessException("GENESIS requires explicit local-source consent.");
        if(!Ready)throw new InvalidOperationException("Isolated offline GENESIS runtime unavailable.");
        if(language is not ("en" or "de" or "es" or "fr" or "it" or "ar" or "auto"))throw new ArgumentException("Unsupported language.");
        if(ownText!=null&&language is not ("en" or "de" or "es" or "fr" or "it"))throw new ArgumentException("Choose a supported explicit alignment language.");
        var file=new FileInfo(audio);
        if(!Path.IsPathFullyQualified(audio)||audio.StartsWith(@"\\",StringComparison.Ordinal)||!file.Exists||file.Length is <=0 or >262144000||!AudioExtensions.Contains(file.Extension,StringComparer.OrdinalIgnoreCase)||(file.Attributes&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Local audio file not supported.");
        if(ownText!=null&&(ownText.Length>40000||string.IsNullOrWhiteSpace(ownText)))throw new InvalidDataException("Own lyrics exceed bounds.");
        var options=new GenesisOptions(Profile:"Balanced",Device:"cpu",Threads:Math.Clamp(Environment.ProcessorCount/2,1,4),GamingProtection:true,UseCache:false,Separation:"off");
        return await GenesisJobs.Run(options,token=>RunWorker(audio,ownText,language,Models,TimeSpan.FromMinutes(8),token,progress),cancel);
    }
    internal static string PreferredAsr(string cache,string language){
        // Selection only; the worker verifies every pinned byte before inference.
        // An existing but corrupt snapshot is rejected, never silently downgraded.
        string manifest=Path.Combine(AppContext.BaseDirectory,"LocalAlignment","asr-model-manifest.json");
        using var doc=JsonDocument.Parse(File.ReadAllBytes(manifest),new JsonDocumentOptions{MaxDepth=12});
        var model=doc.RootElement.GetProperty("small");
        string repo=model.GetProperty("repo").GetString()??"";
        string revision=model.GetProperty("revision").GetString()??"";
        if(repo!="Systran/faster-whisper-small"||revision.Length!=40||!revision.All(Uri.IsHexDigit))throw new InvalidDataException("Invalid trusted Small manifest.");
        string path=Path.Combine(cache,"asr-models","models--Systran--faster-whisper-small","snapshots",revision);
        return Directory.Exists(path)?"small":language=="en"?"tiny.en":"tiny";
    }
    // Same process supervisor used in production and missing-model/cancellation QA.
    internal static async Task<GenesisResult> RunWorker(string audio,string? ownText,string language,string cache,TimeSpan limit,CancellationToken cancel,IProgress<int>? progress=null)
    {
        cancel.ThrowIfCancellationRequested();
        string parent=Path.Combine(Root,"jobs");Directory.CreateDirectory(parent);
        string job=Path.Combine(parent,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(job);
        string output=Path.Combine(job,"output.json"),text=Path.Combine(job,"own.txt");
        string script=Path.Combine(AppContext.BaseDirectory,"LocalAlignment",ownText==null?"genesis_transcribe.py":"align_audio.py");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(limit);var token=deadline.Token;
        try{
            if(ownText!=null)await File.WriteAllTextAsync(text,ownText,token);
            string before;
            using(var f=File.OpenRead(audio))before=Convert.ToHexString(await SHA256.HashDataAsync(f,token));
            var psi=new ProcessStartInfo(Python){WorkingDirectory=job,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
            foreach(var arg in new[]{"-I","-B","-u",script,"--audio",audio,"--output",output,"--cache",cache,"--language",language})psi.ArgumentList.Add(arg);
            if(ownText!=null){psi.ArgumentList.Add("--lyrics");psi.ArgumentList.Add(text);}
            else foreach(var arg in new[]{"--model",PreferredAsr(cache,language),"--profile","Balanced","--threads",Math.Clamp(Environment.ProcessorCount/2,1,4).ToString(System.Globalization.CultureInfo.InvariantCulture),"--device","cpu","--separation","off"})psi.ArgumentList.Add(arg);
            foreach(string k in new[]{"PYTHONPATH","PYTHONHOME","HF_TOKEN","HUGGING_FACE_HUB_TOKEN","HTTP_PROXY","HTTPS_PROXY","ALL_PROXY"})psi.Environment.Remove(k);
            psi.Environment["HF_HUB_OFFLINE"]="1";psi.Environment["HF_HUB_DISABLE_TELEMETRY"]="1";
            psi.Environment["TRANSFORMERS_OFFLINE"]="1";psi.Environment["CHARLI_GENESIS_OFFLINE"]="1";
            psi.Environment["HF_HOME"]=Path.Combine(cache,"huggingface");
            psi.Environment["TORCH_HOME"]=Path.Combine(cache,"torch");
            psi.Environment["XDG_CACHE_HOME"]=cache;psi.Environment["CUDA_VISIBLE_DEVICES"]="";
            psi.Environment["OMP_NUM_THREADS"]="4";
            psi.Environment["PYTHONUTF8"]="1";psi.Environment["TEMP"]=job;psi.Environment["TMP"]=job;
            using var p=new Process{StartInfo=psi};
            if(!p.Start())throw new IOException("GENESIS worker failed to start.");
            void Kill(){try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
            using var registration=token.Register(Kill);
            var stderr=Drain(p.StandardError,null,token);
            var stdout=Drain(p.StandardOutput,progress,token);
            try{
                await p.WaitForExitAsync(token);
                await Task.WhenAll(stdout,stderr);
                token.ThrowIfCancellationRequested();
                if(p.ExitCode!=0||!File.Exists(output))throw new InvalidOperationException("GENESIS worker rejected the input or offline model/runtime.");
                var info=new FileInfo(output);
                if(info.Length is <=0 or >1000000)throw new InvalidDataException("GENESIS output size.");
                string json=await File.ReadAllTextAsync(output,token);
                using(var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=20})){
                    string? engine=doc.RootElement.GetProperty("engine").GetString();
                    if(engine!=(ownText==null?"genesis-faster-whisper-transcription-v1":"torchaudio-ctc-forced-alignment"))throw new InvalidDataException("Unexpected GENESIS engine.");
                }
                var preview=LocalAlignmentService.Parse(json,audio,"");
                using(var f=File.OpenRead(audio))if(Convert.ToHexString(await SHA256.HashDataAsync(f,token))!=before)throw new IOException("Audio changed during inference.");
                var result=LocalLyrics.Validate(preview.ToLyricLines(),preview.DurationMs);
                if(result.Lines.Length==0)throw new InvalidDataException("No valid lyric lines.");
                return new(result.WithTier(ownText==null?"ESTIMATED_TRANSCRIPTION":"LOCAL_AI_ALIGNMENT"),preview.Coverage,preview.MatchedWords,preview.SourceWords,"cpu",preview.ModelName.Length>0?preview.ModelName:"wav2vec2");
            }finally{
                Kill();try{await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}catch(TimeoutException){}
                try{await Task.WhenAll(stdout,stderr).WaitAsync(TimeSpan.FromSeconds(5));}catch(OperationCanceledException){}catch(TimeoutException){}
            }
        }catch(OperationCanceledException)when(!cancel.IsCancellationRequested){throw new TimeoutException("GENESIS job exceeded its bounded time budget.");}
        finally{try{Directory.Delete(job,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    private static async Task Drain(StreamReader stream,IProgress<int>? progress,CancellationToken token){
        char[] buffer=new char[2048];var line=new StringBuilder();int n;
        while((n=await stream.ReadAsync(buffer.AsMemory(),token))>0){
            if(progress==null)continue;
            for(int i=0;i<n;i++){
                char c=buffer[i];if(c=='\n'){
                    string s=line.ToString();line.Clear();
                    if(s.StartsWith("PROGRESS\t",StringComparison.Ordinal)){int end=s.IndexOf('\t',9);if(end>9&&int.TryParse(s.AsSpan(9,end-9),out int value))progress.Report(Math.Clamp(value,0,100));}
                }else if(line.Length<256)line.Append(c);
            }
        }
    }
}
