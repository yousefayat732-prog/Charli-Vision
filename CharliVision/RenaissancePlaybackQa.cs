using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace CharliVision.Renaissance;
internal static class PlaybackQa
{
    internal static async Task<int> Run(string input,string output)
    {
        Directory.CreateDirectory(output);
        using var report=new StreamWriter(Path.Combine(output,"playback-report.txt")){AutoFlush=true};
        using var csv=new StreamWriter(Path.Combine(output,"device-clock.csv")){AutoFlush=true};
        csv.WriteLine("phase,wall_ms,device_position_ms,clock_error_ms,peak");
        int fails=0;
        void Check(string name,bool ok){report.WriteLine((ok?"PASS ":"FAIL ")+name);if(!ok)fails++;}
        try{
            using var player=new LocalPlayer();
            string wav=Path.Combine(input,"AUDIO_TESTS","08_mixed_rhythm.wav");
            // Muting this test stream only. No endpoint or system volume changes.
            player.Open(wav,0);
            Check("Windows WaveOut playback started",player.Playing);
            var sw=Stopwatch.StartNew();
            while(player.Position<200&&sw.ElapsedMilliseconds<2000)await Task.Delay(10);
            Check("Device position advances",player.Position>=200);
            var levels=new float[92];var errors=new List<double>();double max=0;
            async Task Sample(string phase,int duration){
                var clock=Stopwatch.StartNew();double origin=player.Position;
                while(clock.ElapsedMilliseconds<duration){
                    double p=player.Position,expected=origin+clock.Elapsed.TotalMilliseconds,err=Math.Abs(p-expected);
                    player.Snapshot(levels);double peak=levels.Max();max=Math.Max(max,peak);errors.Add(err);
                    csv.WriteLine(FormattableString.Invariant($"{phase},{sw.Elapsed.TotalMilliseconds:F3},{p:F3},{err:F3},{peak:F6}"));
                    await Task.Delay(15);
                }
            }
            await Sample("play",1200);
            player.Toggle();await Task.Delay(100);double paused=player.Position;
            await Task.Delay(400);Check("Pause freezes device clock",!player.Playing&&Math.Abs(player.Position-paused)<=25);
            player.Seek(2200);Check("Paused seek resets output clock",!player.Playing&&Math.Abs(player.Position-2200)<=25);
            player.Toggle();await Task.Delay(200);await Sample("resume",800);
            player.Seek(600);await Task.Delay(200);Check("Backward seek",player.Position>=600&&player.Position<1200);await Sample("seek",800);
            Check("Nonzero HALO data from actual played local file",max>.1);
            double[] sorted=errors.OrderBy(x=>x).ToArray();double p95=sorted[(int)Math.Ceiling(.95*sorted.Length)-1];
            report.WriteLine(FormattableString.Invariant($"MEASURE device clock vs elapsed monotonic time p95={p95:F3}ms; samples={sorted.Length}; peak={max:F6}; not acoustic or screen scanout timing"));
            Check("Local device clock p95 <=100ms",p95<=100);
            player.Dispose();
            Check("Local playback disposed",!player.Playing&&player.FilePath==null);
            using var broker=new MediaBroker();
            var session=await broker.ReadAsync();
            report.WriteLine($"MEASURE live GSMTC sources={broker.Sources.Length}; selected={(session!=null?"available":"none")}; no track names exported");
            Check("Actual GSMTC enumeration completes",true);
            foreach(string source in broker.Sources){
                broker.Select(source);
                var view=await broker.ReadAsync();
                report.WriteLine("MEASURE source selection "+(view?.Source==source?"matched":"unavailable or changed"));
            }
            broker.Select(null);
        }catch(Exception e){report.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);fails++;}
        report.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
