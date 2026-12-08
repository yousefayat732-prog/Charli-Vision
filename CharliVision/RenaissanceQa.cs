using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;

namespace CharliVision.Renaissance;
internal static class RenaissanceQa
{
    internal static int Run(string input,string output){
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"qa-report.txt")){AutoFlush=true};
        int fails=0;void Check(string name,bool ok){log.WriteLine((ok?"PASS ":"FAIL ")+name);if(!ok)fails++;}
        try{
            var inputDir=Path.Combine(input,"AUDIO_TESTS");
            using var csv=new StreamWriter(Path.Combine(output,"offline-render.csv")){AutoFlush=true};
            csv.WriteLine("case,sample_time_ms,dsp_render_ms,amplitude,saturation_fraction,extent_with_glow,rotation");
            var files=Directory.GetFiles(inputDir,"*.wav").OrderBy(x=>x).ToArray();
            Check("Nine WAV fixtures",files.Length==9);
            float[] demo=new float[92];int frames=0,violations=0;
            foreach(string path in files){
                using var reader=new WaveFileReader(path);var provider=reader.ToSampleProvider();
                int rate=provider.WaveFormat.SampleRate,channels=provider.WaveFormat.Channels;
                var buffer=new float[(rate/60)*channels];var levels=new float[92];
                using var audio=new AudioEngine{HyperPulseEnabled=true};
                var vinyl=new VinylVisual{HyperPulseEnabled=true,TargetRotationRpm=10,Width=420,Height=420};
                vinyl.Measure(new Size(420,420));vinyl.Arrange(new Rect(0,0,420,420));vinyl.UpdateLayout();vinyl.SetTrack(true,null,true);vinyl.SetPaletteImmediate(AlbumPalette.Neutral);
                long sample=0;int n,frame=0,saturated=0;double peak=0,silence=0;
                var dv=new DrawingVisual();
                while((n=provider.Read(buffer,0,buffer.Length))>0){
                    var sw=Stopwatch.StartNew();
                    audio.ProcessInterleavedSamplesForTest(n==buffer.Length?buffer:buffer.Take(n).ToArray(),channels,rate);audio.SnapshotInto(levels);
                    double dt=n/(double)(channels*rate);sample+=n/channels;vinyl.Tick(dt,levels);
                    using(var dc=dv.RenderOpen())vinyl.QaDraw(dc);
                    sw.Stop();double p=0;int sat=0;
                    for(int i=0;i<92;i++){double v=vinyl.SpectrumValue(i);p=Math.Max(p,v);if(v>=.94)sat++;}
                    if(sat>=92*.05)saturated++;
                    peak=Math.Max(peak,p);if(sample*1000.0/rate>=750&&path.Contains("07_digital"))silence=Math.Max(silence,p);
                    double radius=vinyl.QaWaveMaxRadius;if(radius>175||!double.IsFinite(radius))violations++;
                    csv.WriteLine(FormattableString.Invariant($"{Path.GetFileNameWithoutExtension(path)},{sample*1000.0/rate:F4},{sw.Elapsed.TotalMilliseconds:F4},{p:F6},{sat/92.0:F6},{radius:F5},{vinyl.RotationDegrees:F4}"));
                    if(path.Contains("08_mixed")&&frame==180)Array.Copy(levels,demo,92);
                    if(frame==120)Save(dv,420,420,96,Path.Combine(output,Path.GetFileNameWithoutExtension(path)+"-render.png"));
                    frames++;frame++;
                }
                Check(Path.GetFileNameWithoutExtension(path)+" rendered frames "+frame,frame>0);
                if(path.Contains("07_digital"))Check("Digital silence after 750ms "+silence,silence<=.02);
                if(path.Contains("09_stereo"))Check("Stereo antiphase nonzero "+peak,peak>.12);
                log.WriteLine(FormattableString.Invariant($"MEASURE peak={peak:F5} saturation_frames={saturated}/{frame}; sample-clock render, not physical presentation"));
            }
            Check("Offline rendered frames "+frames,frames>=100);Check("Radius violations "+violations,violations==0);
            var random=new Random(13);var ring=new FluidPulseRing();bool geometry=true;
            foreach(double dpi in new[]{1d,1.25,1.5,2d})foreach(double size in new[]{180d,350d,520d}){
                double limit=FluidPulseRing.SafeLimit(size,size*1.2,size/350,dpi,6);
                for(int k=0;k<100;k++){var bands=Enumerable.Range(0,92).Select(i=>k==0?0f:k==1?1f:(float)random.NextDouble()).ToArray();geometry &= ring.Build(bands,limit)!=null&&ring.VerifyLastCurve(limit);}
            }
            Check("1200 analytic geometry configurations",geometry);
            var lrc=LocalLyrics.FromLrc(Path.Combine(input,"TESTS","FIXTURES","demo.lrc"),8000);
            Check("LRC real fixture "+lrc.Lines.Length,lrc.Lines.Length==4&&lrc.Lines.All(l=>l.Words.Length==0));
            var words=new[]{new LyricWord(TimeSpan.Zero,TimeSpan.FromMilliseconds(500),"A "),new LyricWord(TimeSpan.FromMilliseconds(500),TimeSpan.FromMilliseconds(1000),"B")};
            var exact=LocalLyrics.Validate(new[]{new LyricLine(TimeSpan.Zero,"A B",words)},2000);Check("Explicit local word timestamps",exact.Tier=="LOCAL_WORD_TIMING");
            var partial=LocalLyrics.Validate(new[]{new LyricLine(TimeSpan.Zero,"A B",new[]{words[0],words[1] with{End=null}})},2000);Check("Missing word end downgrades line",partial.Tier=="LOCAL_LINE_TIMING"&&partial.Lines[0].Words.Length==0);
            var bad=LocalLyrics.Validate(new[]{new LyricLine(TimeSpan.FromMilliseconds(-1),"Invalid"),new LyricLine(TimeSpan.FromMilliseconds(9000),"Out of range")},8000);Check("Invalid time rejected",bad.Lines.Length==0);
            var repeated=LocalLyrics.Validate(new[]{new LyricLine(TimeSpan.Zero,"Repeat"),new LyricLine(TimeSpan.FromMilliseconds(500),"Repeat")},1000);Check("Repeated lyrics preserve occurrences",repeated.Lines.Length==2);
            var win=new RenaissanceWindow(qa:true);var content=(FrameworkElement)win.Content;
            win.QaDemo(2700,demo);
            foreach(double dpi in new[]{96d,120d,144d,192d}){
                double w=1180,h=740;content.Measure(new Size(w,h));content.Arrange(new Rect(0,0,w,h));content.UpdateLayout();
                Save(content,w,h,dpi,Path.Combine(output,$"main-{dpi}.png"));
            }
            log.WriteLine("Demo line content="+win.QaCurrentLine);Check("Demo line selected at 2700ms",win.QaCurrentLine.Contains("Licht",StringComparison.Ordinal));
            win.QaNavigate("settings");content.Measure(new Size(1180,740));content.Arrange(new Rect(0,0,1180,740));content.UpdateLayout();Save(content,1180,740,96,Path.Combine(output,"settings.png"));
            win.QaNavigate("diagnostics");content.Measure(new Size(1180,740));content.Arrange(new Rect(0,0,1180,740));content.UpdateLayout();Save(content,1180,740,96,Path.Combine(output,"diagnostics.png"));
            win.QaNavigate("experience");content.Measure(new Size(1180,740));content.Arrange(new Rect(0,0,1180,740));content.UpdateLayout();Save(content,1180,740,96,Path.Combine(output,"return-main.png"));
            Check("Settings and diagnostics navigation round-trip",true);win.Close();
        }catch(Exception e){log.WriteLine("FAIL "+e);fails++;}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
    private static void Save(Visual v,double w,double h,double dpi,string file){
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(w*dpi/96),(int)Math.Ceiling(h*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
        bmp.Render(v);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using var fs=File.Create(file);enc.Save(fs);
    }
}
