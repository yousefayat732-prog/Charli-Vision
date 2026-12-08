using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision.Renaissance;
internal static class IntegrationQa
{
    internal static async Task<int> Run(string input,string output)
    {
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"integration-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        RenaissanceWindow? win=null;
        var intervals=new List<double>();TimeSpan? last=null;
        EventHandler render=(_,e)=>{if(e is RenderingEventArgs r){if(last.HasValue&&r.RenderingTime>last.Value)intervals.Add((r.RenderingTime-last.Value).TotalMilliseconds);last=r.RenderingTime;}};
        try{
            win=new RenaissanceWindow{ShowActivated=false,ShowInTaskbar=false};win.Show();await Task.Delay(350);
            win.QaOpenLocal(Path.Combine(input,"AUDIO_TESTS","08_mixed_rhythm.wav"));
            await Task.Delay(300);Check("Real local playback and main render subscription",win.QaLocal&&win.QaPlaying&&win.QaRendering);
            CompositionTarget.Rendering+=render;
            double initial=win.QaAngle;await Task.Delay(1300);
            Check("Real main renderer nonzero HALO",win.QaPeak>.02);
            Check("Disc advances during playback",Math.Abs(win.QaAngle-initial)>10);
            Save(win,Path.Combine(output,"playing.png"));
            win.QaPauseOrResume();await Task.Delay(900);double paused=win.QaPosition,angle=win.QaAngle;
            await Task.Delay(400);Check("Actual pause freezes clock",Math.Abs(paused-win.QaPosition)<=25);
            Check("Disc decelerates after pause",Math.Abs(win.QaAngle-angle)<15);
            win.QaSeek(1000);Check("Backward paused seek",Math.Abs(win.QaPosition-1000)<=25);
            win.QaPauseOrResume();await Task.Delay(400);Check("Resume after seek",win.QaPlaying&&win.QaPosition>1200);
            win.QaNavigate("settings");await Task.Delay(300);Check("Settings stops main frame subscription",!win.QaRendering);
            Save(win,Path.Combine(output,"settings.png"));
            win.QaNavigate("experience");await Task.Delay(300);Check("Experience resumes main render",win.QaRendering);
            win.WindowState=WindowState.Minimized;await Task.Delay(250);Check("Minimized stops main frame subscription",!win.QaRendering);
            win.WindowState=WindowState.Normal;await Task.Delay(350);Check("Restored window resumes frame subscription",win.QaRendering);
            win.QaOpenLocal(Path.Combine(input,"AUDIO_TESTS","09_stereo_antiphase.wav"));await Task.Delay(650);
            Check("Local file change replaces playing stream",win.QaPlaying&&win.QaPosition>250&&win.QaPosition<1800);
            Save(win,Path.Combine(output,"track-change.png"));
            if(intervals.Count>20){var p=intervals.OrderBy(x=>x).ToArray();log.WriteLine(FormattableString.Invariant($"MEASURE WPF callback intervals n={p.Length}, p95={p[(int)Math.Ceiling(.95*p.Length)-1]:F3}ms, p99={p[(int)Math.Ceiling(.99*p.Length)-1]:F3}ms; not display scanout, mixed transitions, no Beta comparison"));}
            else Check("Sufficient composition callbacks",false);
            File.WriteAllLines(Path.Combine(output,"callback-intervals.csv"),new[]{"frame_ms"}.Concat(intervals.Select(x=>x.ToString("R",System.Globalization.CultureInfo.InvariantCulture))));
        }catch(Exception e){log.WriteLine("FAIL "+e);fails++;}
        finally{CompositionTarget.Rendering-=render;win?.Close();}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
    private static void Save(Window w,string file){
        var v=(FrameworkElement)w.Content;v.UpdateLayout();var b=new RenderTargetBitmap((int)Math.Ceiling(v.ActualWidth),(int)Math.Ceiling(v.ActualHeight),96,96,PixelFormats.Pbgra32);
        b.Render(v);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var fs=File.Create(file);e.Save(fs);
    }
}
