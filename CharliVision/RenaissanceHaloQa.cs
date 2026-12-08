using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
namespace CharliVision.Renaissance;
internal static class HaloQa
{
    private sealed record Frame(double Wall,double Device,double Bass,double Mid,double High,double Radius,double RenderMs)
    {internal double Peak=>Math.Max(Bass,Math.Max(Mid,High));internal double Band(string b)=>b=="bass"?Bass:b=="high"?High:Mid;}
    internal static async Task<int> Run(string input,string output)
    {
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"halo-report.txt")){AutoFlush=true};
        using var csv=new StreamWriter(Path.Combine(output,"render-frames.csv")){AutoFlush=true};csv.WriteLine("case,wall_ms,device_ms,bass,mid,high,peak,extent,render_ms");
        using var events=new StreamWriter(Path.Combine(output,"onsets.csv")){AutoFlush=true};events.WriteLine("case,onset_ms,band,baseline,threshold,latency_ms,peak");
        int fails=0;void Check(string n,bool b){log.WriteLine((b?"PASS ":"FAIL ")+n);if(!b)fails++;}
        RenaissanceWindow? win=null;
        try{
            using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(input,"AUDIO_TESTS","manifest.json")));
            win=new RenaissanceWindow(isolatedRun:true){ShowActivated=false,ShowInTaskbar=false};win.Show();await Task.Delay(200);
            var allLatencies=new List<double>();int expected=0,misses=0,framesTotal=0,saturatedTotal=0,bounds=0;
            foreach(var item in manifest.RootElement.GetProperty("signals").EnumerateObject()){
                string name=item.Name;var spec=item.Value;var frames=new List<Frame>();var clock=Stopwatch.StartNew();
                double duration=spec.GetProperty("duration_s").GetDouble()*1000;
                win.QaOpenLocal(Path.Combine(input,"AUDIO_TESTS",name+".wav"));
                win.QaSetHaloCallback((device,bass,mid,high,radius,ms)=>{
                    if(frames.Count>=5000)return;
                    frames.Add(new(clock.Elapsed.TotalMilliseconds,device,bass,mid,high,radius,ms));
                });
                while(clock.Elapsed.TotalMilliseconds<duration+1800&&win.QaPlaying)await Task.Delay(20);
                await Task.Delay(250);win.QaSetHaloCallback(null);
                foreach(var f in frames)csv.WriteLine(FormattableString.Invariant($"{name},{f.Wall:F3},{f.Device:F3},{f.Bass:F6},{f.Mid:F6},{f.High:F6},{f.Peak:F6},{f.Radius:F5},{f.RenderMs:F5}"));
                framesTotal+=frames.Count;int sat=frames.Count(f=>f.Peak>=.94);saturatedTotal+=sat;
                bounds+=frames.Count(f=>!double.IsFinite(f.Radius)||f.Radius>175);
                Check(name+" real OnRender samples "+frames.Count,frames.Count>=100);
                log.WriteLine(FormattableString.Invariant($"MEASURE {name}: max={frames.Select(x=>x.Peak).DefaultIfEmpty().Max():F6}; saturated={sat}/{frames.Count}"));
                if(name.StartsWith("07"))Check("Digital silence after 750 ms",frames.Where(x=>x.Device>=750).Any()&&frames.Where(x=>x.Device>=750).Max(x=>x.Peak)<=.02);
                if(name.StartsWith("09"))Check("Actual stereo antiphase nonzero",frames.Max(x=>x.Peak)>.12);
                // Mixed rhythm has overlapping events: retain its full render/saturation data,
                // but predeclare isolated events as latency sample set.
                if(name.StartsWith("08"))continue;
                foreach(var ev in spec.GetProperty("events").EnumerateArray()){
                    expected++;
                    double onset=ev.GetProperty("onset_ms").GetDouble(),end=ev.GetProperty("end_ms").GetDouble();string band=ev.GetProperty("band").GetString()!;
                    double baseline=frames.Where(x=>x.Device>=onset-120&&x.Device<onset).Select(x=>x.Band(band)).DefaultIfEmpty(0).Max();
                    double delta=ev.TryGetProperty("peak_dbfs",out var db)&&db.GetDouble()<=-48?.015:.045;
                    double threshold=Math.Max(delta,baseline+delta);
                    var candidates=frames.Where(x=>x.Device>=onset&&x.Device<=Math.Min(onset+200,end+180)).ToArray();
                    var hit=candidates.FirstOrDefault(x=>x.Band(band)>=threshold);
                    double peak=candidates.Select(x=>x.Band(band)).DefaultIfEmpty(0).Max();
                    if(hit==null){misses++;events.WriteLine(FormattableString.Invariant($"{name},{onset},{band},{baseline:F5},{threshold:F5},,{peak:F5}"));}
                    else{double latency=hit.Device-onset;allLatencies.Add(latency);events.WriteLine(FormattableString.Invariant($"{name},{onset},{band},{baseline:F5},{threshold:F5},{latency:F3},{peak:F5}"));}
                    if(name.StartsWith("04")&&ev.TryGetProperty("frequency_hz",out var freq)){
                        double own=frames.Where(x=>x.Device>=onset+150&&x.Device<=end).Select(x=>x.Band(band)).DefaultIfEmpty().Max();
                        double other=frames.Where(x=>x.Device>=onset+150&&x.Device<=end).Select(x=>band=="bass"?Math.Max(x.Mid,x.High):band=="mid"?Math.Max(x.Bass,x.High):Math.Max(x.Bass,x.Mid)).DefaultIfEmpty().Max();
                        log.WriteLine(FormattableString.Invariant($"MEASURE separation {freq.GetDouble():F0}Hz own={own:F4}, other={other:F4}"));
                    }
                }
            }
            double[] sorted=allLatencies.OrderBy(x=>x).ToArray();double p95=sorted.Length==0?double.PositiveInfinity:sorted[(int)Math.Ceiling(sorted.Length*.95)-1];
            log.WriteLine(FormattableString.Invariant($"MEASURE isolated onsets detected={sorted.Length}/{expected}; misses={misses}; p95={p95:F3}ms; frames={framesTotal}; saturated={saturatedTotal}; radius violations={bounds}"));
            Check("All isolated events detected and p95 <=100ms",expected>=20&&misses==0&&p95<=100);
            Check("Saturation <=5% actual rendered frames",framesTotal>0&&saturatedTotal/(double)framesTotal<=.05);
            Check("Actual render bounds",bounds==0);
            log.WriteLine("Audio device sample-clock to WPF OnRender completion; muted QA stream only, pre-gain DSP. Not physical screen scanout. No mixed-overlap event latency claim.");
        }catch(Exception e){log.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);fails++;}
        finally{win?.Close();}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
