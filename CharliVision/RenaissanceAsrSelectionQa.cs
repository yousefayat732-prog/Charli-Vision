using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace CharliVision.Renaissance;
internal static class AsrSelectionQa
{
    internal static async Task<int> Run(string input,string output)
    {
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"asr-selection-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        try{
            Check("Verified local Small snapshot selected for singing quality",RenaissanceGenesis.PreferredAsr(RenaissanceGenesis.Models,"en")=="small"&&RenaissanceGenesis.PreferredAsr(RenaissanceGenesis.Models,"de")=="small");
            string empty=Path.Combine(output,"empty-cache");Directory.CreateDirectory(empty);
            Check("Absent Small falls back to Tiny for English",RenaissanceGenesis.PreferredAsr(empty,"en")=="tiny.en");
            Check("Absent Small falls back to multilingual Tiny",RenaissanceGenesis.PreferredAsr(empty,"de")=="tiny");
            Check("Selection performs no download",Directory.GetFileSystemEntries(empty).Length==0);
            string audio=Path.Combine(input,"demo-voice.wav");
            var result=await RenaissanceGenesis.Analyze(audio,null,"en",true,CancellationToken.None);
            Check("Production Analyze actually uses Small on authorized local speech",result.Model=="small"&&result.Lyrics.Tier=="ESTIMATED_TRANSCRIPTION"&&result.Matched>=5);
            log.WriteLine("Actual selected model="+result.Model+" accepted words="+result.Matched+"; own speech smoke, not R12 singing acceptance.");
        }catch(Exception e){log.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);fails++;}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
