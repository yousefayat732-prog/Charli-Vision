using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;

namespace CharliVision.Renaissance;
internal static class SoakQa
{
    internal static async Task<int> Run(string input,string output)
    {
        Directory.CreateDirectory(output);
        using var report=new StreamWriter(Path.Combine(output,"soak-report.txt")){AutoFlush=true};
        using var csv=new StreamWriter(Path.Combine(output,"soak-telemetry.csv")){AutoFlush=true};
        csv.WriteLine("elapsed_s,phase,cycles,private_bytes,working_set_bytes,managed_bytes,cpu_ms,handles,gc0,gc1,gc2,rendering");
        RenaissanceWindow? win=null;
        bool closed=false;int cycles=0;var timer=Stopwatch.StartNew();
        var memory=new List<(double Time,long Bytes)>();using var proc=Process.GetCurrentProcess();
        try{
            string[] audio=Directory.GetFiles(Path.Combine(input,"AUDIO_TESTS"),"*.wav").OrderBy(x=>x).ToArray();
            if(audio.Length!=9)throw new InvalidDataException("Expected nine test signals.");
            if(DisplayProbe.FullscreenForeground())throw new InvalidOperationException("Fullscreen foreground - test not started.");
            report.WriteLine("START "+DateTimeOffset.UtcNow.ToString("O")+" pid="+Environment.ProcessId+"; 30-minute stress followed by 120-minute soak. Synthetic package WAVs, own stream muted. No system volume changes.");
            win=new RenaissanceWindow(isolatedRun:true){Title="Renaissance · Dauerprüfung (Schließen beendet Test)",ShowActivated=false,ShowInTaskbar=false};win.Closed+=(_,_)=>closed=true;
            win.Show();
            double nextTrack=0,nextSample=0,nextInteraction=25;bool stressComplete=false,hidden=false;
            const double stressEnd=1800,soakEnd=9000;
            while(timer.Elapsed.TotalSeconds<soakEnd)
            {
                double elapsed=timer.Elapsed.TotalSeconds;bool stress=elapsed<stressEnd;
                if(closed||File.Exists(Path.Combine(output,"STOP"))){report.WriteLine("INTERRUPTED requested or window closed at "+elapsed.ToString("F1"));return 2;}
                if(DisplayProbe.FullscreenForeground()){report.WriteLine("INTERRUPTED gaming/fullscreen protection at "+elapsed.ToString("F1"));return 2;}
                if(!stress&& !stressComplete){stressComplete=true;report.WriteLine("STRESS_COMPLETE actual elapsed="+elapsed.ToString("F1")+" cycles="+cycles);}
                if(elapsed>=nextTrack)
                {
                    win.QaOpenLocal(audio[cycles%audio.Length]);cycles++;
                    nextTrack=elapsed+(stress?3:12);
                }
                if(elapsed>=nextInteraction){
                    if(!stress){
                        // Alternate actual visible and minimized modes, without touching other apps.
                        hidden=!hidden;win.WindowState=hidden?WindowState.Minimized:WindowState.Normal;
                        if(!hidden){win.QaNavigate("settings");await Task.Delay(150);win.QaNavigate("experience");}
                    }else if(win.QaPlaying){win.QaPauseOrResume();await Task.Delay(100);win.QaSeek(500);win.QaPauseOrResume();}
                    nextInteraction=elapsed+(stress?15:30);
                }
                if(elapsed>=nextSample){
                    proc.Refresh();long bytes=proc.PrivateMemorySize64;memory.Add((elapsed,bytes));
                    csv.WriteLine(FormattableString.Invariant($"{elapsed:F3},{(stress?"stress":"soak")},{cycles},{bytes},{proc.WorkingSet64},{GC.GetTotalMemory(false)},{proc.TotalProcessorTime.TotalMilliseconds:F3},{proc.HandleCount},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)},{win.QaRendering}"));
                    if(memory.Count%12==0)report.WriteLine(FormattableString.Invariant($"HEARTBEAT {elapsed:F1}s cycles={cycles} privateMiB={bytes/1048576.0:F1}"));
                    nextSample=elapsed+5;
                }
                await Task.Delay(150);
            }
            if(!stressComplete||memory.Count<1500||timer.Elapsed.TotalSeconds<soakEnd)throw new InvalidDataException("Incomplete duration/samples.");
            var first=memory.Where(x=>x.Time>=1800&&x.Time<2400).Select(x=>x.Bytes).OrderBy(x=>x).ToArray();
            var last=memory.Where(x=>x.Time>=8400).Select(x=>x.Bytes).OrderBy(x=>x).ToArray();
            if(first.Length==0||last.Length==0)throw new InvalidDataException("Incomplete memory windows.");
            double change=(last[last.Length/2]-first[first.Length/2])/1048576.0;
            report.WriteLine(FormattableString.Invariant($"DURATION_COMPLETE elapsed={timer.Elapsed.TotalSeconds:F2}s cycles={cycles} samples={memory.Count}; private memory median delta={change:F2} MiB"));
            // This threshold is an explicit local regression guard, not a proof of
            // absence of every leak, network/device transition or suspend issue.
            bool bounded=change<=50;
            report.WriteLine("MEMORY_GUARD "+(bounded?"PASS":"FAIL")+" (median growth <=50 MiB)");
            report.WriteLine("Remaining R27 evidence: external network/device changes, suspend/resume and integrated worker interruptions were not forced by this run.");
            return bounded?0:1;
        }catch(Exception e){report.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);return 1;}
        finally{if(win!=null&&!closed)win.Close();report.WriteLine("END "+DateTimeOffset.UtcNow.ToString("O"));}
    }
}
