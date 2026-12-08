using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace CharliVision.Renaissance;
internal static class LivingLyricsQa
{
    internal static async Task<int> Run(string input,string output){
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"lyrics-visual-report.txt")){AutoFlush=true};
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        RenaissanceWindow? win=null;
        try{
            win=new RenaissanceWindow(qa:true,isolatedRun:true){ShowActivated=false,ShowInTaskbar=false};win.Show();await Task.Delay(150);
            LyricWord W(int a,int b,string text)=>new(TimeSpan.FromMilliseconds(a),TimeSpan.FromMilliseconds(b),text);
            LyricLine L(int a,string text,params LyricWord[] w)=>new(TimeSpan.FromMilliseconds(a),text,w);
            var lyrics=LocalLyrics.Validate(new[]{
                L(0,"Light moves",W(0,500,"Light "),W(500,1000,"moves")),
                L(1100,"مرحبا بك",W(1100,1450,"مرحبا "),W(1450,1800,"بك")),
                L(1900,"日本語 🎵",W(1900,2100,"日本語 "),W(2100,2300,"🎵")),
                L(2400,"Café 👩‍💻",W(2400,2650,"Café "),W(2650,2900,"👩‍💻")),
                L(3000,"Again",W(3000,3150,"Again")),
                L(3200,"Again",W(3200,3350,"Again"))
            },4000);
            Check("Original Unicode fixture has genuine authored word intervals",lyrics.Tier=="LOCAL_WORD_TIMING"&&lyrics.Lines.Length==6);
            win.QaSetLyrics(lyrics,250);win.UpdateLayout();var initial=win.QaLyricsState;
            Check("Partial word uses real gradient mask",initial.Words==2&&initial.GradientWords==1&&Math.Abs(initial.FirstProgress-.5)<.001);
            win.QaLyricClock(400);win.UpdateLayout();var advanced=win.QaLyricsState;
            Check("Gradient advances without changing layout",Math.Abs(advanced.FirstProgress-.8)<.001&&Math.Abs(advanced.Height-initial.Height)<.01);
            Save(win,Path.Combine(output,"word-mask.png"));
            win.QaLyricClock(1000);win.QaLyricClock(1250);win.UpdateLayout();
            Check("RTL line immediate and correctly directed",win.QaCurrentLine=="مرحبا بك"&&win.QaLyricsState.Rtl);
            Check("Stable current-line region on transition",Math.Abs(win.QaLyricsState.Height-initial.Height)<.01);
            Check("Sequential line transition animates when system motion allowed",!SystemParameters.ClientAreaAnimation||win.QaLyricsState.Animated);await Task.Delay(200);Save(win,Path.Combine(output,"rtl.png"));
            win.QaLyricClock(1990);win.UpdateLayout();
            Check("CJK and emoji retained",win.QaCurrentLine=="日本語 🎵"&&!win.QaLyricsState.Rtl);
            Save(win,Path.Combine(output,"cjk.png"));
            win.QaLyricClock(2750);Check("Combining character and emoji ZWJ preserved",win.QaCurrentLine=="Café 👩‍💻");
            Save(win,Path.Combine(output,"graphemes.png"));
            win.QaLyricClock(3100);win.QaLyricClock(3300);Check("Rapid repeated line uses its own timestamp",win.QaCurrentLine=="Again"&&Math.Abs(win.QaLyricsState.FirstProgress-2.0/3)<.001);
            win.QaLyricClock(250);Check("Backward seek immediately restores correct line and mask",win.QaCurrentLine=="Light moves"&&Math.Abs(win.QaLyricsState.FirstProgress-.5)<.001&&!win.QaLyricsState.Animated);
            win.QaReducedMotion(true);win.QaLyricClock(400);Check("Reduced motion disables continuous mask",win.QaLyricsState.GradientWords==0&&!win.QaLyricsState.Animated);
            win.QaLyricClock(1200);Check("Reduced-motion line switch is immediate",win.QaCurrentLine=="مرحبا بك"&&!win.QaLyricsState.Animated);
            win.QaSetLyrics(LocalLyrics.Plain(string.Join("\n",Enumerable.Range(1,40).Select(i=>"Original line "+i)),4000),100);
            Check("Plain text uses full scrollable region, no word mask",win.QaLyricsState.Plain&&win.QaLyricsState.Words==0&&win.QaCurrentLine.Contains("Original line 40"));
            Save(win,Path.Combine(output,"plain-scroll.png"));
            win.QaReducedMotion(false);win.QaSetLyrics(lyrics,250);
            foreach(double dpi in new[]{96d,120d,144d,192d})Save(win,Path.Combine(output,$"lyrics-{dpi}.png"),dpi);
            win.Width=740;win.Height=560;await Task.Delay(200);win.UpdateLayout();Save(win,Path.Combine(output,"narrow.png"));
            win.QaScrollLyricsIntoView();await Task.Delay(120);Save(win,Path.Combine(output,"narrow-lyrics.png"));Check("Narrow layout retains active text and scrolls to lyrics",win.QaCurrentLine=="Light moves"&&win.QaLyricsState.Height>0&&win.QaOuterScroll>0);
            log.WriteLine("Actual WPF window and authored test lyric timestamps, not inferred song alignment; DPI raster captures, not physical monitor switching.");
        }catch(Exception e){log.WriteLine("FAIL "+e);fails++;}
        finally{win?.Close();}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
    private static void Save(Window w,string file,double dpi=96){
        var v=(FrameworkElement)w.Content;v.UpdateLayout();var b=new RenderTargetBitmap((int)Math.Ceiling(v.ActualWidth*dpi/96),(int)Math.Ceiling(v.ActualHeight*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
        b.Render(v);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var fs=File.Create(file);e.Save(fs);
    }
}
