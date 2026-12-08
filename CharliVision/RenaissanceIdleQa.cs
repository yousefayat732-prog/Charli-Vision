using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Collections.Generic;
namespace CharliVision.Renaissance;
internal static class IdleQa
{
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int cx,int cy,uint flags);
    internal static async Task<int> Run(string output)
    {
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"idle-report.txt")){AutoFlush=true};
        using var csv=new StreamWriter(Path.Combine(output,"idle-ab.csv")){AutoFlush=true};
        csv.WriteLine("trial,mode,seconds,cpu_ms,core_percent,frames,private_bytes,working_set_bytes,position_start_ms,position_end_ms,analysis_enabled");
        RenaissanceWindow? win=null;
        try{
            win=new RenaissanceWindow(isolatedRun:true){Title="Renaissance isolated idle A/B",ShowActivated=false,ShowInTaskbar=false};
            win.Show();var secondary=System.Windows.Forms.Screen.AllScreens.FirstOrDefault(x=>!x.Primary);if(secondary!=null){var area=secondary.WorkingArea;SetWindowPos(new WindowInteropHelper(win).Handle,IntPtr.Zero,area.Left+30,area.Top+30,0,0,0x0001|0x0004|0x0010);}win.QaStartUiSession();using var proc=Process.GetCurrentProcess();
            var active=new List<double>();var hidden=new List<double>();
            for(int trial=0;trial<3;trial++){
                foreach(bool visible in trial%2==0?new[]{true,false}:new[]{false,true}){
                    win.WindowState=visible?WindowState.Normal:WindowState.Minimized;
                    win.QaSeek(0);if(!win.QaPlaying)win.QaPauseOrResume();
                    await Task.Delay(450);
                    if(win.QaRendering!=visible||win.QaAnalysisEnabled!=visible||!win.QaPlaying)throw new InvalidOperationException("Mode or playback mismatch.");
                    proc.Refresh();double before=proc.TotalProcessorTime.TotalMilliseconds,pos=win.QaPosition;long frames=win.QaRenderFrames;var clock=Stopwatch.StartNew();
                    await Task.Delay(4000);clock.Stop();proc.Refresh();
                    double end=win.QaPosition,cpu=proc.TotalProcessorTime.TotalMilliseconds-before,seconds=clock.Elapsed.TotalSeconds,load=cpu/(seconds*10);
                    long frameCount=win.QaRenderFrames-frames;
                    log.WriteLine(FormattableString.Invariant($"RAW mode={visible} wall={seconds:F3}s pos={pos:F3}->{end:F3} frameCount={frameCount} analysis={win.QaAnalysisEnabled} playing={win.QaPlaying}"));if(end-pos<3500||win.QaAnalysisEnabled!=visible||(!visible&&frameCount!=0)||(visible&&frameCount==0))throw new InvalidDataException("Unmatched audio or render interval.");
                    (visible?active:hidden).Add(load);
                    csv.WriteLine(FormattableString.Invariant($"{trial+1},{(visible?"active":"hidden")},{seconds:F4},{cpu:F3},{load:F4},{frameCount},{proc.PrivateMemorySize64},{proc.WorkingSet64},{pos:F3},{end:F3},{win.QaAnalysisEnabled}"));
                    log.WriteLine(FormattableString.Invariant($"MEASURE trial={trial+1} {(visible?"active":"hidden")} CPU one-core equivalent={load:F2}% frames={frameCount} audio_delta={end-pos:F1}ms"));
                }
            }
            double a=active.OrderBy(x=>x).ElementAt(1),h=hidden.OrderBy(x=>x).ElementAt(1);
            log.WriteLine(FormattableString.Invariant($"MEDIAN active={a:F3}% hidden={h:F3}% reduction={(1-h/Math.Max(.0001,a))*100:F2}%"));
            log.WriteLine("Scope: same isolated WPF/NAudio process, same original muted 8s demo, three alternating 4s pairs; CPU process time, not gaming FPS, GPU load or physical display timings. No claim of whole-system idle. Other system workload may vary.");
            return h<a?0:1;
        }catch(Exception e){log.WriteLine("FAIL "+e);return 1;}
        finally{win?.Close();}
    }
}
