using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace CharliVision;

internal sealed record LiveAcceptanceSample(bool Playing,bool Visible,bool ClockValid,bool LyricsVisible,
    string TrackKey,string LyricsQuality,double ClockErrorMs,double FrameP95Ms,double FrameP99Ms,int Frames,double UiWorkMs,string LyricsStage,string Provider,int ProviderAttempts);

internal static class LiveAcceptance
{
    internal static bool Requested => Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1" &&
        Array.Exists(Environment.GetCommandLineArgs(),arg=>arg=="--infinity-live-qa");

    internal static bool MeetsTarget(double active,int tracks)=>double.IsFinite(active) && active>=7200 && tracks>=30;
    internal static bool ShouldFinish(double active,int tracks,double elapsed)=>MeetsTarget(active,tracks)||elapsed>=14400;
    internal static void Start(Application app)
    {
        if(!Requested)throw new InvalidOperationException("Live QA requires isolated QA data.");
#if !CHARLI_DISTRIBUTION
        if(Array.Exists(Environment.GetCommandLineArgs(),x=>x=="--fluid-pair-qa")) { FluidPairQa.Run(app); return; }
#endif
        var watch=Stopwatch.StartNew();
        var host=new MainWindow { ShowInTaskbar=true, Title="Charli Vision - Live QA" };
        app.MainWindow=host;
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        string root=SettingsStore.DirectoryPath;
        Directory.CreateDirectory(root);
        string report=Path.Combine(root,"infinity-live-acceptance.json");
        string samplesPath=Path.Combine(root,"infinity-live-samples.jsonl");
        var tracks=new HashSet<string>();
        double active=0, last=0, synced=0, lyrics=0, worstP95=0, worstP99=0;
        int sampleCount=0, clockValid=0;
        long startRam=0,maxRam=0;
        bool completed=false, successful=false, wasActive=false;
        using var process=Process.GetCurrentProcess();
        // The process object used for CPU/RAM is reacquired on each timer tick.
        var startCpu=process.TotalProcessorTime;
        void Save(string status)
        {
            string temp=report+".tmp";
            using var current=Process.GetCurrentProcess();
            File.WriteAllText(temp,JsonSerializer.Serialize(new {
                Status=status, StartedUtc=DateTimeOffset.UtcNow.AddSeconds(-watch.Elapsed.TotalSeconds),
                ElapsedSeconds=watch.Elapsed.TotalSeconds, VisiblePlayingSeconds=active,
                RequiredVisibleSeconds=7200, DistinctTracks=tracks.Count, RequiredTracks=30,
                Samples=sampleCount, ValidClockSamples=clockValid, SynchronizedSeconds=synced,
                LyricsVisibleSeconds=lyrics, WorstSampleP95Ms=worstP95,WorstSampleP99Ms=worstP99,
                InitialRamBytes=startRam,MaxRamBytes=maxRam,CpuSeconds=(current.TotalProcessorTime-startCpu).TotalSeconds,
                Measurement="WPF render callbacks; visible, not minimized window (may be occluded); no audio recording or song titles; no independent lyric verification."
            },new JsonSerializerOptions{WriteIndented=true}));
            File.Move(temp,report,true);
        }
        var timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(5)};
        host.Closed+=(_,_) =>
        {
            timer.Stop();
            if(!completed)Save("ABORTED");
            app.Shutdown(successful?0:2);
        };
        timer.Tick+=(_,_) =>
        {
            try
            {
                double now=watch.Elapsed.TotalSeconds;
                double delta=Math.Clamp(now-last,0,6);
                last=now;
                var s=host.CaptureLiveAcceptanceSample();
                using var current=Process.GetCurrentProcess();
                long ram=current.WorkingSet64;
                if(startRam==0)startRam=ram;
                maxRam=Math.Max(maxRam,ram);
                bool activeNow=s.Playing && s.Visible;
                if(activeNow && wasActive)
                {
                    active+=delta;sampleCount++;
                    if(s.ClockValid)clockValid++;
                    if(s.LyricsVisible)lyrics+=delta;
                    if(s.LyricsVisible && s.LyricsQuality is "Word" or "Line")synced+=delta;
                    if(!string.IsNullOrEmpty(s.TrackKey))tracks.Add(s.TrackKey);
                    if(s.Frames>=20){worstP95=Math.Max(worstP95,s.FrameP95Ms);worstP99=Math.Max(worstP99,s.FrameP99Ms);}
                    File.AppendAllText(samplesPath,JsonSerializer.Serialize(new {
                        Elapsed=now,s.ClockValid,s.LyricsVisible,s.LyricsQuality,s.LyricsStage,s.Provider,s.ProviderAttempts,s.ClockErrorMs,s.FrameP95Ms,s.FrameP99Ms,s.UiWorkMs,RamBytes=ram
                    })+Environment.NewLine);
                }
                wasActive=activeNow;
                if(ShouldFinish(active,tracks.Count,now))
                {
                    completed=true;
                    successful=MeetsTarget(active,tracks.Count) && sampleCount>0 && clockValid>=sampleCount*.95;
                    Save(successful ? "MEASUREMENT_COMPLETE_REVIEW_REQUIRED" : "INCOMPLETE_ACCEPTANCE");
                    timer.Stop();host.Close();return;
                }
                Save("RUNNING");
            }
            catch(Exception ex){SettingsStore.Log(ex);Save("FAILED");completed=true;timer.Stop();host.Close();}
        };
        File.WriteAllText(samplesPath,"");
        Save("RUNNING");
#if !CHARLI_DISTRIBUTION
        if(OmegaSecondaryDisplayQa.Requested)OmegaSecondaryDisplayQa.Show(host);
        else {host.Show();host.Activate();}
#else
        host.Show();host.Activate();
#endif
        timer.Start();
    }
}
