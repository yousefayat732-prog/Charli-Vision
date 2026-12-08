using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
namespace CharliVision.Renaissance;
internal static class EpochQa
{
    internal static async Task<int> Run(string input,string output){
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"epoch-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        RenaissanceWindow? win=null;
        try{
            string a=Path.Combine(input,"AUDIO_TESTS","08_mixed_rhythm.wav"),b=Path.Combine(input,"AUDIO_TESTS","09_stereo_antiphase.wav");
            win=new RenaissanceWindow{ShowActivated=false,ShowInTaskbar=false};win.Show();
            var requests=new List<TaskCompletionSource<LocalLyrics>>();var completion=new List<Task<bool>>();
            int switches=0;
            for(int i=0;i<101;i++){
                win.QaOpenLocal(i%2==0?a:b);
                if(win.QaLocal&&win.QaPlaying)switches++;
                var pending=new TaskCompletionSource<LocalLyrics>(TaskCreationOptions.RunContinuationsAsynchronously);
                requests.Add(pending);
                completion.Add(win.QaApplyDelayedLyrics(pending.Task));
                if(i%10==0)await Task.Delay(10);
            }
            Check("101 actual local file opens, 100 rapid track changes",switches==101);
            for(int i=requests.Count-1;i>=0;i--)requests[i].SetResult(LocalLyrics.Plain("OWN_QA_EPOCH_"+i,8000));
            bool[] result=await Task.WhenAll(completion);
            Check("Only current track epoch can update live WPF lyrics",result.Count(x=>x)==1&&result[^1]&&result.Take(100).All(x=>!x));
            await Task.Delay(150);
            Check("Actual UI shows newest result only",win.QaCurrentLine.Contains("OWN_QA_EPOCH_100",StringComparison.Ordinal));
            Check("100 stale UI writes rejected",result.Take(100).Count(x=>x)==0);
            var pendingClose=new TaskCompletionSource<LocalLyrics>(TaskCreationOptions.RunContinuationsAsynchronously);
            var closedTask=win.QaApplyDelayedLyrics(pendingClose.Task);win.Close();win=null;
            pendingClose.SetResult(LocalLyrics.Plain("CLOSED_QA",8000));
            Check("Delayed response after window close rejected",!await closedTask);
            log.WriteLine("Actual local muted Windows audio opens, WPF view and production epoch guard; deliberately delayed test provider results, not network lyrics.");
        }catch(Exception e){log.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);fails++;}
        finally{win?.Close();}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
