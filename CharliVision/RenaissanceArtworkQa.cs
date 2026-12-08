using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision.Renaissance;
internal static class ArtworkQa
{
    internal static int Run(string output){
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"artwork-report.txt")){AutoFlush=true};int fails=0;
        void Check(string name,bool ok){log.WriteLine((ok?"PASS ":"FAIL ")+name);if(!ok)fails++;}
        void Reject(string name,Action action){try{action();Check(name,false);}catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or NotSupportedException or FormatException){Check(name,true);}}
        try{
            string valid=Path.Combine(AppContext.BaseDirectory,"RenaissanceAssets","ARTWORK_1.png");
            BitmapSource image=RenaissanceArtwork.Load(valid);
            Check("Own synthetic artwork decodes to bounded immutable image",image.IsFrozen&&image.PixelWidth>0&&image.PixelHeight>0&&image.PixelWidth<=512&&image.PixelHeight<=512);
            Reject("Network path rejected",()=>RenaissanceArtwork.Load(@"\\example.invalid\share\art.png"));
            Reject("Relative path rejected",()=>RenaissanceArtwork.Load("art.png"));
            var invalid=Path.Combine(output,"invalid.png");File.WriteAllText(invalid,"not an image");
            Reject("Malformed image rejected",()=>RenaissanceArtwork.Load(invalid));
            var huge=Path.Combine(output,"oversized.png");using(var f=new FileStream(huge,FileMode.CreateNew,FileAccess.Write)){f.SetLength(8388609);}
            Reject("Oversized encoded image rejected",()=>RenaissanceArtwork.Load(huge));File.Delete(huge);
            var wide=Path.Combine(output,"too-wide.png");
            var row=BitmapSource.Create(4097,1,96,96,PixelFormats.Bgra32,null,new byte[4097*4],4097*4);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(row));using(var f=File.Create(wide))encoder.Save(f);
            Reject("Image dimensions over limit rejected",()=>RenaissanceArtwork.Load(wide));
            var win=new RenaissanceWindow(qa:true,isolatedRun:true);
            try{
                win.QaOpenLocal(Path.Combine(AppContext.BaseDirectory,"RenaissanceAssets","demo.wav"));
                win.QaApplyOwnArtwork(valid);
                Check("Actual local window applies owned cover",win.QaOwnArtwork is {IsFrozen:true});
                var commands=new System.Collections.Generic.List<string>();
                var orbit=new OrbitWindow(win,c=>{commands.Add(c);return System.Threading.Tasks.Task.CompletedTask;});
                try{
                    orbit.UpdatePlayback(true,true,win.QaOwnArtwork,true,false,false);
                    Check("Actual ORBIT receives the selected cover",orbit.QaUsesCover(win.QaOwnArtwork));
                    Check("Unavailable skips are disabled",!orbit.QaInvokeControl(0)&&!orbit.QaInvokeControl(2));
                    Check("Play control dispatches toggle",orbit.QaInvokeControl(1)&&commands.Count==1&&commands[0]=="toggle");
                    orbit.UpdatePlayback(true,true,win.QaOwnArtwork,true,true,true);
                    Check("Enabled skip controls dispatch correct commands",orbit.QaInvokeControl(0)&&orbit.QaInvokeControl(2)&&commands.Count==3&&commands[1]=="previous"&&commands[2]=="next");
                    orbit.UpdatePlayback(true,true,null,true,false,false);
                    Check("Actual ORBIT clears cover when unavailable",orbit.QaUsesCover(null));
                }finally{orbit.Close();}
                win.QaOpenLocal(Path.Combine(AppContext.BaseDirectory,"RenaissanceAssets","demo.wav"));
                Check("Track reopen clears previously selected cover",win.QaOwnArtwork==null);
            }finally{win.Close();}
            log.WriteLine("Scope: synthetic owned image, image reader and validation; no real user cover or physical UI acceptance.");
        }catch(Exception e){log.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);fails++;}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
