#if !CHARLI_DISTRIBUTION
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.CoreAudioApi;
using Windows.Media.Control;

namespace CharliVision;
internal static class FluidOffscreenQa
{
    static async Task<string> Key(GlobalSystemMediaTransportControlsSession s) {
        var p=await s.TryGetMediaPropertiesAsync();return p.Artist+"|"+p.Title+"|"+p.AlbumTitle;
    }
    internal static void DrawPair(QaPreviousVinylVisual before,VinylVisual after,string path){
        const int size=420,w=size*2,h=size+30;
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen()){
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(10,15,23)),null,new Rect(0,0,w,h));
            var font=new Typeface("Segoe UI");
            foreach(var pair in new[]{(Label:"HYPER PULSE",X:0),(Label:"FLUID PULSE",X:size)})
                dc.DrawText(new FormattedText(pair.Label,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,font,15,Brushes.White,1),new Point(pair.X+12,7));
            dc.PushTransform(new TranslateTransform(0,30));before.QaDraw(dc);dc.Pop();
            dc.PushTransform(new TranslateTransform(size,30));after.QaDraw(dc);dc.Pop();
        }
        var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var enc=new JpegBitmapEncoder{QualityLevel=85};enc.Frames.Add(BitmapFrame.Create(bitmap));
        using var f=File.Create(path);enc.Save(f);
    }
    static MMDevice? SpotifyEndpoint(MMDeviceEnumerator en,StreamWriter log)
    {
        MMDevice? best=null;float score=-1;
        string def=en.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia).ID;
        foreach(var dev in en.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active)){
            float peak=0;bool found=false;
            try{
                var sessions=dev.AudioSessionManager.Sessions;
                for(int i=0;i<sessions.Count;i++){
                    var s=sessions[i];
                    try{using var p=Process.GetProcessById((int)s.GetProcessID);
                        if(p.ProcessName.Equals("Spotify",StringComparison.OrdinalIgnoreCase)){
                            found=true;peak=Math.Max(peak,s.AudioMeterInformation.MasterPeakValue);
                        }
                    }catch{}
                }
                log.WriteLine($"endpoint={dev.FriendlyName}; default={dev.ID==def}; spotify={found}; spotify_peak={peak:F6}; total_peak={dev.AudioMeterInformation.MasterPeakValue:F6}");
                if(found && peak>score){best?.Dispose();best=dev;score=peak;}
                else dev.Dispose();
            }catch{dev.Dispose();}
        }
        return best;
    }
    internal static async void Run(Application app)
    {
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        string root=SettingsStore.DirectoryPath;Directory.CreateDirectory(root);
        string folder=Path.Combine(root,"frames");Directory.CreateDirectory(folder);
        GlobalSystemMediaTransportControlsSession? session=null;string original="",next="";long originalPosition=0;
        bool skipped=false,paused=false;int exit=1;
        using var log=new StreamWriter(Path.Combine(root,"report.txt")){AutoFlush=true};
        try{
            using var en=new MMDeviceEnumerator();
            using var device=SpotifyEndpoint(en,log);
            using var audio=new AudioEngine{HyperPulseEnabled=true,Sensitivity=SettingsStore.Load().AudioSensitivity};
            if(device==null)audio.Start();else audio.StartForQa(device);
            if(!audio.Available)throw new InvalidOperationException("WASAPI capture unavailable");
            log.WriteLine("Capture endpoint="+(device?.FriendlyName??"default"));
            using var media=new MediaController();
            var before=new QaPreviousVinylVisual{HyperPulseEnabled=true,Width=420,Height=420};
            var after=new VinylVisual{HyperPulseEnabled=true,Width=420,Height=420};
            before.Measure(new Size(420,420));before.Arrange(new Rect(0,0,420,420));before.UpdateLayout();
            after.Measure(new Size(420,420));after.Arrange(new Rect(0,0,420,420));after.UpdateLayout();
            var settings=SettingsStore.Load();
            before.SmoothingFactor=after.SmoothingFactor=settings.AudioSmoothing;
            if(Enum.TryParse<VinylQuality>(settings.VinylQuality,true,out var quality)){before.SetQuality(quality);after.SetQuality(quality);}
            before.CoverRotates=after.CoverRotates=settings.CoverRotates;
            before.RotationEnabled=after.RotationEnabled=settings.VinylRotationEnabled;
            string track="";bool playing=false;int changes=0;
            media.Changed+=s=>{
                string key=s.Artist+"|"+s.Title+"|"+s.Album;bool changed=track!=key;track=key;playing=s.Playing;
                before.SetTrack(s.Playing,s.Cover,changed);after.SetTrack(s.Playing,s.Cover,changed);
                if(changed){changes++;var palette=AlbumPalette.Analyze(s.Cover);before.SetPalette(palette);after.SetPalette(palette);log.WriteLine("TRACK "+changes+" "+palette.Accent);}
            };
            await media.PollAsync();
            var manager=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            session=manager.GetSessions().FirstOrDefault(s=>s.SourceAppUserModelId.Contains("spotify",StringComparison.OrdinalIgnoreCase));
            if(session==null||session.GetPlaybackInfo().PlaybackStatus!=GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)throw new InvalidOperationException("No playing Spotify session");
            original=await Key(session);originalPosition=session.GetTimelineProperties().Position.Ticks;
            await Task.Delay(1500);
            using var csv=new StreamWriter(Path.Combine(root,"frames.csv")){AutoFlush=true};
            csv.WriteLine("index,seconds,track,playing,rms,before_peak,after_peak,before_radius,after_radius,before_color,after_color,before_angle,after_angle");
            var sw=Stopwatch.StartNew();double last=0,nextPoll=0,nextFrame=0;int frame=0,stage=0,active=0;var levels=new float[92];
            while(sw.Elapsed.TotalSeconds<32){
                double t=sw.Elapsed.TotalSeconds;
                if(t>=nextPoll){await media.PollAsync();nextPoll=t+.4;}
                if(stage==0 && t>=9){stage=1;if(await Key(session)==original){paused=await session.TryPauseAsync();log.WriteLine("PAUSE accepted="+paused);}}
                if(stage==1 && t>=11){stage=2;if(paused&&await Key(session)==original){bool ok=await session.TryPlayAsync();if(ok)paused=false;log.WriteLine("RESUME accepted="+ok);}}
                if(stage==2 && t>=16){stage=3;if(await Key(session)==original){bool ok=await session.TrySkipNextAsync();await Task.Delay(600);next=await Key(session);skipped=ok&&next!=original;log.WriteLine("NEXT accepted="+ok+" changed="+skipped);}}
                t=sw.Elapsed.TotalSeconds;double dt=Math.Clamp(t-last,0,.2);last=t;
                audio.SnapshotInto(levels);
                before.Tick(dt,playing?levels:null);after.Tick(dt,playing?levels:null);
                if(t>=nextFrame){
                    DrawPair(before,after,Path.Combine(folder,$"{frame:D4}.jpg"));
                    double p=0,q=0;for(int b=0;b<92;b++){p=Math.Max(p,before.SpectrumValue(b));q=Math.Max(q,after.SpectrumValue(b));}
                    if(playing&&q>.01)active++;
                    var id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(track))).Substring(0,12);
                    csv.WriteLine(FormattableString.Invariant($"{frame},{t:F5},{id},{playing},{audio.LastRms:F7},{p:F6},{q:F6},{before.QaWaveMaxRadius:F4},{after.QaWaveMaxRadius:F4},{before.CurrentPalette.Accent},{after.CurrentPalette.Accent},{before.RotationDegrees:F3},{after.RotationDegrees:F3}"));
                    frame++;nextFrame=t+1.0/15;
                }
                await Task.Delay(8);
            }
            log.WriteLine($"COMPLETE frames={frame} active_audio_frames={active} track_changes={changes}");exit=active>30&&changes>=2?0:1;
        }catch(Exception e){log.WriteLine("FAIL "+e);}
        finally{
            try{if(session!=null){
                if(skipped&&await Key(session)==next){
                    await session.TryChangePlaybackPositionAsync(0);await Task.Delay(250);
                    bool prev=await session.TrySkipPreviousAsync();await Task.Delay(600);bool restored=await Key(session)==original;
                    if(restored)await session.TryChangePlaybackPositionAsync(originalPosition+TimeSpan.FromSeconds(16).Ticks);
                    log.WriteLine($"RESTORE previous={prev} original_track={restored}");
                }
                if(paused&&await Key(session)==original)await session.TryPlayAsync();
            }}catch(Exception ex){log.WriteLine("RESTORE WARNING "+ex.Message);}
            app.Shutdown(exit);
        }
    }
}
#endif
