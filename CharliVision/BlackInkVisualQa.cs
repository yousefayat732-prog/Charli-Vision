using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace CharliVision;
internal static class BlackInkVisualQa
{
    private const int W=570,H=320;
    internal static bool Run()
    {
        var c=new Canvas{Width=W,Height=H,Background=Brushes.White};
        var motion=new LyricMotion(c);
        var options=new BlackInkOptions(true,true,1,.45,1,.5);
        var accent=Color.FromRgb(20,118,171);
        motion.Configure(W,1,false,.55);
        motion.ApplyTheme(Colors.Black,Colors.Black,Colors.Gray);
        motion.ConfigureBlack(options,accent);
        var lines=new[]{
            new LyricLine(TimeSpan.Zero,"Previous lyric"),
            new LyricLine(TimeSpan.FromSeconds(1),"Hold the rhythm",new[]{
                new LyricWord(TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(2.8),"Hold "),
                new LyricWord(TimeSpan.FromSeconds(2.8),TimeSpan.FromSeconds(2.96),"the "),
                new LyricWord(TimeSpan.FromSeconds(2.96),TimeSpan.FromSeconds(3.8),"rhythm")}),
            new LyricLine(TimeSpan.FromSeconds(4),"Next lyric"),
            new LyricLine(TimeSpan.FromSeconds(5),"Far lyric")};
        motion.Show(lines,1,0,0);
        var row=(TextBlock)c.Children[1];
        var first=(Run)row.Inlines.FirstInline;
        motion.SetPlayback(TimeSpan.FromSeconds(1),true);
        var early=Capture(c,"chromatic-black-start-white.png");
        motion.SetPlayback(TimeSpan.FromSeconds(1.9),true);
        var middle=Capture(c,"chromatic-black-mid-white.png");
        c.Background=new SolidColorBrush(Color.FromRgb(246,239,231));
        var warm=Capture(c,"chromatic-black-mid-warm.png");
        // The short word gets its own precise 160 ms progression.
        motion.SetPlayback(TimeSpan.FromSeconds(2.88),true);
        var second=(Run)first.NextInline;
        bool rap=second.Foreground is LinearGradientBrush shortGradient &&
            Math.Abs(shortGradient.GradientStops[2].Offset-.5)<.01;
        motion.SetPlayback(TimeSpan.FromSeconds(3.9),true);
        var finish=Capture(c,"chromatic-black-finished.png");
        bool sung=first.Foreground is SolidColorBrush solid && solid.Color==Colors.Black;
        motion.SetPlayback(TimeSpan.FromSeconds(1.9),true);
        bool seek=first.Foreground is LinearGradientBrush;
        motion.ConfigureBlack(options with {AccentEnabled=false,Lift=0},accent);
        bool disable=first.Foreground is LinearGradientBrush noAccent &&
            noAccent.GradientStops[2].Color.R==noAccent.GradientStops[2].Color.G &&
            first.TextEffects.Count==0;
        motion.ConfigureBlack(options,accent);
        var timings=new double[360];
        for(int i=0;i<timings.Length;i++){
            long start=Stopwatch.GetTimestamp();
            motion.SetPlayback(TimeSpan.FromSeconds(1+2.79*i/(timings.Length-1)),true);
            timings[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(timings);
        double p95=timings[(int)(timings.Length*.95)-1];
        motion.ConfigureBlack(options with {Enabled=false},accent);
        motion.ApplyTheme(accent,Colors.White,Colors.LightGray);
        c.Background=new SolidColorBrush(Color.FromRgb(20,24,32));
        motion.SetPlayback(TimeSpan.FromSeconds(1.9),true);
        var white=Capture(c,"chromatic-white-dark.png");
        motion.ApplyTheme(Colors.White,Colors.White,Colors.Gray);
        motion.ConfigureBlack(options with {White=true},accent);
        motion.SetPlayback(TimeSpan.FromSeconds(1),true);
        var whiteStart=Capture(c,"chromatic-white-start-dark.png");
        motion.SetPlayback(TimeSpan.FromSeconds(1.9),true);
        var whiteMid=Capture(c,"chromatic-white-ink-dark.png");
        motion.SetPlayback(TimeSpan.FromSeconds(3.9),true);
        var whiteEnd=Capture(c,"chromatic-white-finished-dark.png");
        bool whiteInkPass=whiteStart.Gray>50 && whiteMid.White>20 && whiteMid.Colored>8 && whiteEnd.White>whiteMid.White;
        File.WriteAllText(Path.Combine(SettingsStore.DirectoryPath,"chromatic-white-qa.txt"),$"RESULT={(whiteInkPass?"PASS":"FAIL")}\nStart={whiteStart}\nMid={whiteMid}\nEnd={whiteEnd}");
        motion.ApplyTheme(Colors.Black,Colors.Black,Colors.Gray);
        motion.ConfigureBlack(options,accent);
        c.Background=Brushes.White;
        motion.Show(new[]{new LyricLine(TimeSpan.Zero,"Line timed lyrics")},0,0,0);
        motion.SetPlayback(TimeSpan.FromSeconds(.5),true);
        var line=Capture(c,"chromatic-black-line.png");
        bool success=early.Gray>50 && middle.Black>30 && middle.Colored>8 &&
            warm.Colored>8 && finish.Black>middle.Black && rap && sung && seek && disable &&
            white.White>30 && line.Black>30 && whiteInkPass;
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        File.WriteAllText(Path.Combine(SettingsStore.DirectoryPath,"chromatic-black-qa.txt"),
            $"RESULT={(success?"PASS":"FAIL")}\nStart={early}\nMid={middle}\nWarm={warm}\nFinished={finish}\nWhiteOnDark={white}\nLine={line}\nShortWord={rap} Seek={seek} Sung={sung} AccentAndLiftOff={disable}\n360 synthetic playback CPU update calls, P95_MS={p95:F3} (not measured monitor FPS)\n");
        return success;
    }
    private readonly record struct PixelCounts(int Black,int Gray,int Colored,int White);
    private static PixelCounts Capture(Canvas c,string name){
        c.Measure(new Size(W,H));c.Arrange(new Rect(0,0,W,H));c.UpdateLayout();
        var bitmap=new RenderTargetBitmap(W,H,96,96,PixelFormats.Pbgra32);
        bitmap.Render(c);
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        using(var output=File.Create(Path.Combine(SettingsStore.DirectoryPath,name)))enc.Save(output);
        byte[] pixels=new byte[W*H*4];bitmap.CopyPixels(pixels,W*4,0);
        int black=0,gray=0,colored=0,white=0;
        for(int y=85;y<220;y++)for(int x=0;x<W;x++){
            int i=(y*W+x)*4,b=pixels[i],g=pixels[i+1],r=pixels[i+2];
            int hi=Math.Max(r,Math.Max(g,b)),lo=Math.Min(r,Math.Min(g,b));
            if(hi<=35)black++;
            if(hi-lo<=8&&hi>=90&&hi<=210)gray++;
            if(hi-lo>32&&lo<135&&hi<230)colored++;
            if(lo>=225)white++;
        }
        return new PixelCounts(black,gray,colored,white);
    }
}
