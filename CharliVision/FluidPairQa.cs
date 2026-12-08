#if !CHARLI_DISTRIBUTION
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace CharliVision;
internal static class FluidPairQa
{
    static T Field<T>(object target,string name) => (T)target.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(target)!;
    static async Task<string> Key(GlobalSystemMediaTransportControlsSession s) {
        var p=await s.TryGetMediaPropertiesAsync(); return p.Artist+"|"+p.Title+"|"+p.AlbumTitle;
    }
    static void Capture(MainWindow host,string path)
    {
        const int w=810,h=360;
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen()){
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(10,15,23)),null,new Rect(0,0,w,h));
            dc.DrawRectangle(new VisualBrush((Visual)host.Content){Stretch=Stretch.Uniform},null,new Rect(0,0,w,h));
        }
        var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var enc=new JpegBitmapEncoder{QualityLevel=82};enc.Frames.Add(BitmapFrame.Create(bitmap));
        using var f=File.Create(path);enc.Save(f);
    }
    internal static async void Run(Application app)
    {
        var root=SettingsStore.DirectoryPath;Directory.CreateDirectory(root);
        var folder=Path.Combine(root,"frames");Directory.CreateDirectory(folder);
        bool driver=Environment.GetEnvironmentVariable("CHARLI_FLUID_QA_DRIVER")=="1";
        var report=Path.Combine(root,"pair-report.txt");
        MainWindow? host=null;
        GlobalSystemMediaTransportControlsSession? session=null;
        string original="",next="";
        bool pausedByUs=false,skippedByUs=false,wasPlaying=false;
        long originalPosition=0;
        var start=DateTimeOffset.Parse(Environment.GetEnvironmentVariable("CHARLI_FLUID_QA_START")!);
        try {
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            host=new MainWindow();app.MainWindow=host;
            var settings=Field<AppSettings>(host,"_settings");
            settings.HyperPulseEnabled=true;settings.ReducedMotion=false;settings.AlbumColorsEnabled=true;
            settings.AutoStart=false;settings.GlobalHotkeysEnabled=false;settings.AutomaticUpdateChecks=false;settings.AutomaticDailyBackup=false;
            host.ApplyControlSettings();
            OmegaSecondaryDisplayQa.Show(host);
            var vinyl=(VinylVisual)host.FindName("Vinyl");
            var manager=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            session=manager.GetSessions().FirstOrDefault(s=>s.SourceAppUserModelId.Contains("spotify",StringComparison.OrdinalIgnoreCase));
            if(session==null)throw new InvalidOperationException("No Spotify session");
            original=await Key(session);wasPlaying=session.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            originalPosition=session.GetTimelineProperties().Position.Ticks;
            if(!wasPlaying)throw new InvalidOperationException("Spotify not playing; no user playback changed");
            using var log=new StreamWriter(report){AutoFlush=true};
            using var csv=new StreamWriter(Path.Combine(root,"frames.csv")){AutoFlush=true};
            csv.WriteLine("index,utc,elapsed,playing,track,lyrics,clock,hyper,accent,rotation,peak,radius,frame_p95");
            log.WriteLine("Actual full WPF app visuals, shared live Spotify session; local JPEG capture, no audio recording. Driver="+driver);
            var saved=VisionProfiles.Capture(settings);
            NamedVisionProfiles.Create(root,"QA-Hyper",settings);
            settings.HyperPulseEnabled=false;settings.RenderProfile="Smooth";NamedVisionProfiles.Create(root,"QA-Smooth",settings);
            VisionProfiles.Apply(settings,saved);host.ApplyControlSettings();
            while(DateTimeOffset.UtcNow<start) await Task.Delay(50);
            int i=0,stage=0;
            while((DateTimeOffset.UtcNow-start).TotalSeconds<30){
                double t=(DateTimeOffset.UtcNow-start).TotalSeconds;
                if(stage==0 && t>=8){
                    stage=1;if(driver && await Key(session)==original){pausedByUs=await session.TryPauseAsync();log.WriteLine("PAUSE accepted="+pausedByUs);}
                }
                if(stage==1 && t>=10){
                    stage=2;if(driver && pausedByUs && await Key(session)==original){bool ok=await session.TryPlayAsync();if(ok)pausedByUs=false;log.WriteLine("RESUME accepted="+ok);}
                }
                if(stage==2 && t>=14){
                    stage=3;if(driver && await Key(session)==original){
                        bool ok=await session.TrySkipNextAsync();await Task.Delay(650);next=await Key(session);skippedByUs=ok&&next!=original;
                        log.WriteLine("NEXT accepted="+ok+" changed="+skippedByUs);
                    }
                }
                if(stage==3 && t>=20){
                    stage=4;NamedVisionProfiles.Load(root,"QA-Smooth",settings);host.ApplyControlSettings();
                    log.WriteLine("SMOOTH profile applied="+(!vinyl.HyperPulseEnabled));
                }
                if(stage==4 && t>=24){
                    stage=5;NamedVisionProfiles.Load(root,"QA-Hyper",settings);host.ApplyControlSettings();
                    log.WriteLine("HYPER profile restored="+vinyl.HyperPulseEnabled);
                }
                var sample=host.CaptureLiveAcceptanceSample();
                string id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sample.TrackKey??""))).Substring(0,12);
                double peak=0;for(int b=0;b<92;b++)peak=Math.Max(peak,vinyl.SpectrumValue(b));
                var utc=DateTimeOffset.UtcNow;
                Capture(host,Path.Combine(folder,$"{i:D4}.jpg"));
                csv.WriteLine(FormattableString.Invariant($"{i},{utc:O},{t:F3},{sample.Playing},{id},{sample.LyricsVisible},{sample.ClockValid},{vinyl.HyperPulseEnabled},{vinyl.CurrentPalette.Accent},{vinyl.RotationDegrees:F3},{peak:F6},{vinyl.QaWaveMaxRadius:F4},{sample.FrameP95Ms:F3}"));
                i++;await Task.Delay(55);
            }
            log.WriteLine("COMPLETE frames="+i);
        }catch(Exception e){File.AppendAllText(report,"FAIL "+e+Environment.NewLine);}
        finally{
            try {
                if(driver&&session!=null){
                    if(skippedByUs&&await Key(session)==next){
                        await session.TryChangePlaybackPositionAsync(0);await Task.Delay(250);
                        bool prev=await session.TrySkipPreviousAsync();await Task.Delay(600);
                        bool restored=await Key(session)==original;
                        if(restored) await session.TryChangePlaybackPositionAsync(originalPosition+TimeSpan.FromSeconds(14).Ticks);
                        File.AppendAllText(report,$"RESTORE previous={prev} original_track={restored}\n");
                    }
                    if(pausedByUs&&await Key(session)==original)await session.TryPlayAsync();
                }
            }catch(Exception ex){File.AppendAllText(report,"RESTORE WARNING "+ex.Message+"\n");}
            host?.Close();app.Shutdown();
        }
    }
}
#endif
