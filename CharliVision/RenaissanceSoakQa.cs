using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace CharliVision.Renaissance;
internal static class SoakQa
{
    internal static async Task<int> Run(string input,string output)
    {
        Directory.CreateDirectory(output);
        using var report=new StreamWriter(Path.Combine(output,"soak-report.txt")){AutoFlush=true};
        using var csv=new StreamWriter(Path.Combine(output,"soak-telemetry.csv")){AutoFlush=true};
        csv.WriteLine("elapsed_s,phase,cycles,private_bytes,working_set_bytes,managed_bytes,cpu_ms,handles,gc0,gc1,gc2,rendering,render_frames,orbit,lyric_checks,orbit_checks");
        RenaissanceWindow? win=null;
        bool closed=false;int cycles=0,lyricChecks=0,orbitChecks=0;var timer=Stopwatch.StartNew();
        var memory=new List<(double Time,long Bytes)>();using var proc=Process.GetCurrentProcess();
        try{
            string[] audio=Directory.GetFiles(Path.Combine(input,"AUDIO_TESTS"),"*.wav").OrderBy(x=>x).ToArray();
            if(audio.Length!=9)throw new InvalidDataException("Expected nine test signals.");
            if(ProtectedFullscreenOnTestDisplay())throw new InvalidOperationException("Fullscreen foreground on test display, or display unknown - test not started.");
            report.WriteLine("START "+DateTimeOffset.UtcNow.ToString("O")+" pid="+Environment.ProcessId+"; 30-minute combined stress/soak, shortened by owner directive V14.1. Synthetic package WAVs, own stream muted. No system volume changes. Owner authorized test on secondary display while game runs on the other display; shared CPU/GPU may be loaded.");
            win=new RenaissanceWindow(isolatedRun:true){Title="Renaissance · Dauerprüfung (Schließen beendet Test)",ShowActivated=false,ShowInTaskbar=false};win.Closed+=(_,_)=>closed=true;
            win.Show();
            var secondary=System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s=>!s.Primary);
            if(secondary!=null){
                var area=secondary.WorkingArea;
                bool moved=SetWindowPos(new WindowInteropHelper(win).Handle,IntPtr.Zero,area.Left+40,area.Top+40,0,0,0x0001|0x0004|0x0010);
                report.WriteLine("SECONDARY_SCREEN test window placement "+(moved?"requested":"failed"));
            }else report.WriteLine("SECONDARY_SCREEN unavailable; primary screen used.");
            win.QaShowOrbit();
            // Authored synthetic words exercise the renderer without using user lyrics.
            var fixture=LocalLyrics.Validate(new[]{
                new LyricLine(TimeSpan.Zero,"Light moves",new[]{
                    new LyricWord(TimeSpan.Zero,TimeSpan.FromMilliseconds(500),"Light "),
                    new LyricWord(TimeSpan.FromMilliseconds(500),TimeSpan.FromMilliseconds(1000),"moves")}),
                new LyricLine(TimeSpan.FromMilliseconds(1000),"Colors flow",new[]{
                    new LyricWord(TimeSpan.FromMilliseconds(1000),TimeSpan.FromMilliseconds(1500),"Colors "),
                    new LyricWord(TimeSpan.FromMilliseconds(1500),TimeSpan.FromMilliseconds(2000),"flow")}),
                new LyricLine(TimeSpan.FromMilliseconds(2000),"Music rises",new[]{
                    new LyricWord(TimeSpan.FromMilliseconds(2000),TimeSpan.FromMilliseconds(2500),"Music "),
                    new LyricWord(TimeSpan.FromMilliseconds(2500),TimeSpan.FromMilliseconds(3000),"rises")})},60000);
            double nextTrack=0,nextSample=0,nextInteraction=25,nextOrbit=20;bool stressComplete=false,hidden=false;
            const double stressEnd=900,soakEnd=1800;
            while(timer.Elapsed.TotalSeconds<soakEnd)
            {
                double elapsed=timer.Elapsed.TotalSeconds;bool stress=elapsed<stressEnd;
                if(closed||File.Exists(Path.Combine(output,"STOP"))){report.WriteLine("INTERRUPTED requested or window closed at "+elapsed.ToString("F1"));return 2;}
                bool QaPauseRequested()=>Environment.GetEnvironmentVariable("CHARLI_SOAK_PAUSE_TEST")=="1"&&File.Exists(Path.Combine(output,"QA_PAUSE"));
                if(ProtectedFullscreenOnTestDisplay()||QaPauseRequested()){
                    // Preserve the process and completed active-time evidence without
                    // rendering over a fullscreen application on the test display.
                    timer.Stop();var pause=Stopwatch.StartNew();bool resumePlayback=win.QaPlaying;
                    if(resumePlayback)win.QaPauseOrResume();
                    win.QaOrbitTransition("Hidden");win.Hide();
                    report.WriteLine("PAUSED fullscreen on test display or display unknown; active seconds="+elapsed.ToString("F1"));
                    do{
                        await Task.Delay(500);
                        if(closed||File.Exists(Path.Combine(output,"STOP"))){report.WriteLine("INTERRUPTED while paused");return 2;}
                    }while(ProtectedFullscreenOnTestDisplay()||QaPauseRequested());
                    win.Show();if(resumePlayback&&!win.QaPlaying)win.QaPauseOrResume();
                    win.QaOrbitTransition("Peek");
                    report.WriteLine("RESUMED after fullscreen pause wall seconds="+pause.Elapsed.TotalSeconds.ToString("F1"));
                    timer.Start();continue;
                }
                if(!stress&& !stressComplete){stressComplete=true;report.WriteLine("STRESS_COMPLETE actual elapsed="+elapsed.ToString("F1")+" cycles="+cycles);}
                if(elapsed>=nextTrack)
                {
                    win.QaOpenLocal(audio[cycles%audio.Length]);cycles++;
                    win.QaSetLyrics(fixture,250);
                    if(win.QaCurrentLine!="Light moves"||win.QaLyricsState.Words!=2)throw new InvalidDataException("Synthetic lyrics renderer failed after track switch.");
                    lyricChecks++;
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
                if(elapsed>=nextOrbit){
                    foreach(string state in new[]{"Open","Hidden","Peek"}){
                        if(!win.QaOrbitTransition(state))throw new InvalidDataException("Integrated ORBIT transition failed: "+state);
                        orbitChecks++;
                    }
                    nextOrbit=elapsed+60;
                }
                if(elapsed>=nextSample){
                    proc.Refresh();long bytes=proc.PrivateMemorySize64;memory.Add((elapsed,bytes));
                    csv.WriteLine(FormattableString.Invariant($"{elapsed:F3},{(stress?"stress":"soak")},{cycles},{bytes},{proc.WorkingSet64},{GC.GetTotalMemory(false)},{proc.TotalProcessorTime.TotalMilliseconds:F3},{proc.HandleCount},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)},{win.QaRendering},{win.QaRenderFrames},{win.QaOrbitState},{lyricChecks},{orbitChecks}"));
                    if(memory.Count%12==0)report.WriteLine(FormattableString.Invariant($"HEARTBEAT {elapsed:F1}s cycles={cycles} privateMiB={bytes/1048576.0:F1}"));
                    nextSample=elapsed+5;
                }
                await Task.Delay(150);
            }
            if(!stressComplete||memory.Count<330||timer.Elapsed.TotalSeconds<soakEnd)throw new InvalidDataException("Incomplete duration/samples.");
            var first=memory.Where(x=>x.Time>=300&&x.Time<600).Select(x=>x.Bytes).OrderBy(x=>x).ToArray();
            var last=memory.Where(x=>x.Time>=1500&&x.Time<=1805).Select(x=>x.Bytes).OrderBy(x=>x).ToArray();
            if(first.Length==0||last.Length==0)throw new InvalidDataException("Incomplete memory windows.");
            double change=(last[last.Length/2]-first[first.Length/2])/1048576.0;
            report.WriteLine(FormattableString.Invariant($"DURATION_COMPLETE elapsed={timer.Elapsed.TotalSeconds:F2}s cycles={cycles} samples={memory.Count} lyric_checks={lyricChecks} orbit_checks={orbitChecks}; private memory median delta={change:F2} MiB"));
            // This threshold is an explicit local regression guard, not a proof of
            // absence of every leak, network/device transition or suspend issue.
            bool bounded=change<=50;
            report.WriteLine("MEMORY_GUARD "+(bounded?"PASS":"FAIL")+" (median growth <=50 MiB)");
            report.WriteLine("Synthetic test lyrics verify renderer state, not actual vocal alignment; GPU requires separately recorded OS telemetry. Any fullscreen pauses are excluded from active duration and must be considered separately in stability review.");
            report.WriteLine("Remaining R27 evidence: external network/device changes, suspend/resume and integrated worker interruptions were not forced by this run.");
            return bounded?0:1;
        }catch(Exception e){report.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);return 1;}
        finally{if(win!=null&&!closed)win.Close();report.WriteLine("END "+DateTimeOffset.UtcNow.ToString("O"));}
    }
    // The owner explicitly allowed this isolated workload on a second monitor
    // while a game runs elsewhere. The application's own protection is unchanged.
    private static bool ProtectedFullscreenOnTestDisplay(){
        if(!DisplayProbe.FullscreenForeground())return false;
        try{
            var secondary=System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s=>!s.Primary);
            if(secondary==null)return true;
            var foreground=GetForegroundWindow();
            if(foreground==IntPtr.Zero)return true;
            return string.Equals(System.Windows.Forms.Screen.FromHandle(foreground).DeviceName,secondary.DeviceName,StringComparison.OrdinalIgnoreCase);
        }catch{return true;}
    }
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int cx,int cy,uint flags);
}
