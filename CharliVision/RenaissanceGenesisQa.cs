using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
namespace CharliVision.Renaissance;
internal static class GenesisQa
{
    internal static async Task<int> Run(string input,string output)
    {
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"genesis-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        try{
            string audio=Path.Combine(input,"demo-voice.wav");
            string text=await File.ReadAllTextAsync(Path.Combine(input,"demo-voice.txt"));
            Check("Isolated offline runtime and models present",RenaissanceGenesis.Ready);
            try{await RenaissanceGenesis.Analyze(audio,null,"en",false,CancellationToken.None);Check("Rights denied",false);}catch(UnauthorizedAccessException){Check("Rights denied before inference",true);}
            var timer=Stopwatch.StartNew();
            var aligned=await RenaissanceGenesis.Analyze(audio,text,"en",true,CancellationToken.None);
            log.WriteLine(FormattableString.Invariant($"MEASURE CTC CPU elapsed={timer.Elapsed.TotalSeconds:F2}s coverage={aligned.Coverage:F6} words={aligned.Matched}/{aligned.SourceWords} lines={aligned.Lyrics.Lines.Length}"));
            Check("Real CTC local alignment",aligned.Lyrics.Tier=="LOCAL_AI_ALIGNMENT"&&aligned.Matched>=5&&aligned.Lyrics.Lines.Any(x=>x.Words.Length>0));
            timer.Restart();
            var asr=await RenaissanceGenesis.Analyze(audio,null,"en",true,CancellationToken.None);
            log.WriteLine(FormattableString.Invariant($"MEASURE ASR CPU elapsed={timer.Elapsed.TotalSeconds:F2}s model={asr.Model} coverage={asr.Coverage:F6} words={asr.Matched}/{asr.SourceWords}"));
            Check("Real faster-whisper CPU int8 transcription",asr.Lyrics.Tier=="ESTIMATED_TRANSCRIPTION"&&asr.Device=="cpu"&&asr.Matched>=2);
            using(var cancel=new CancellationTokenSource(350)){
                try{await RenaissanceGenesis.RunWorker(audio,null,"en",RenaissanceGenesis.Models,TimeSpan.FromSeconds(60),cancel.Token);Check("Cancel running worker",false);}
                catch(OperationCanceledException){Check("Cancel running worker",true);}
            }
            try{await RenaissanceGenesis.RunWorker(audio,null,"en",RenaissanceGenesis.Models,TimeSpan.FromMilliseconds(300),CancellationToken.None);Check("Worker deadline",false);}
            catch(TimeoutException){Check("Worker deadline",true);}
            string empty=Path.Combine(output,"empty-cache");Directory.CreateDirectory(empty);
            try{await RenaissanceGenesis.RunWorker(audio,text,"en",empty,TimeSpan.FromSeconds(60),CancellationToken.None);Check("Missing pinned model",false);}
            catch(InvalidOperationException){Check("Missing pinned model rejects without download",true);}
            Check("Missing model path remains empty",!Directory.EnumerateFiles(empty,"*",SearchOption.AllDirectories).Any());
            string invalid=Path.Combine(output,"invalid.wav");await File.WriteAllBytesAsync(invalid,new byte[]{1,2,3,4});
            try{await RenaissanceGenesis.RunWorker(invalid,null,"en",RenaissanceGenesis.Models,TimeSpan.FromSeconds(60),CancellationToken.None);Check("Invalid input worker exit",false);}
            catch(InvalidOperationException){Check("Nonzero worker exit handled",true);}
            var recovered=await RenaissanceGenesis.Analyze(audio,null,"en",true,CancellationToken.None);
            Check("Actual inference recovered after cancellation and worker failures",recovered.Matched>=2);
            string jobs=Path.Combine(RenaissanceGenesis.Root,"jobs");
            Check("No residual job directories",!Directory.Exists(jobs)||!Directory.EnumerateDirectories(jobs).Any());
            log.WriteLine("Speech-only authorized fixture. No singing accuracy, GPU or physical latency claim. No network download.");
        }catch(Exception e){log.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);fails++;}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
