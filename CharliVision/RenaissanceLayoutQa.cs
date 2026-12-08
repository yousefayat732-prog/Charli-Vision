using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision.Renaissance;
internal static class LayoutQa
{
    internal static int Run(string output){
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"layout-report.txt")){AutoFlush=true};int failures=0;
        void Check(string name,bool ok){log.WriteLine((ok?"PASS ":"FAIL ")+name);if(!ok)failures++;}
        RenaissanceWindow? win=null;
        try{
            win=new RenaissanceWindow(qa:true,isolatedRun:true);
            Check("Default size is bounded by usable primary screen",win.Width>=win.MinWidth&&win.Height>=win.MinHeight&&win.Width<=Math.Max(win.MinWidth,SystemParameters.WorkArea.Width-40)&&win.Height<=Math.Max(win.MinHeight,SystemParameters.WorkArea.Height-40));
            var content=(FrameworkElement)win.Content;
            var levels=new float[92];for(int i=0;i<levels.Length;i++)levels[i]=.36f;
            win.QaDemo(2700,levels);
            double Draw(double width,double height,string name){
                content.Measure(new Size(width,height));content.Arrange(new Rect(0,0,width,height));content.UpdateLayout();
                double diameter=win.QaRecordDiameter;
                var bmp=new RenderTargetBitmap((int)width,(int)height,96,96,PixelFormats.Pbgra32);bmp.Render(content);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));using var fs=File.Create(Path.Combine(output,name));png.Save(fs);
                log.WriteLine(FormattableString.Invariant($"MEASURE viewport={width}x{height} record_diameter={diameter:F1} DIP"));return diameter;
            }
            double old=Draw(1180,740,"main-1180.png"),large=Draw(1400,900,"main-1400.png");
            Check("Larger viewport gives the record more room",large>old&&old>0);
            Check("Synthetic timed lyric is visible",win.QaCurrentLine.Contains("Licht",StringComparison.Ordinal));
            double narrow=Draw(720,540,"main-720.png");
            Check("Narrow layout retains a nonzero record area",narrow>0);
            log.WriteLine("Scope: offscreen WPF layout and synthetic content; no physical DPI, motion or visual acceptance claim.");
        }catch(Exception e){log.WriteLine("FAIL "+e);failures++;}
        finally{win?.Close();}
        log.WriteLine("FAILURES="+failures);return failures==0?0:1;
    }
}
