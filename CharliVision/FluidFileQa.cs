#if !CHARLI_DISTRIBUTION
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using NAudio.Wave;

namespace CharliVision;
internal static class FluidFileQa
{
    internal static int Run(string input)
    {
        string root=SettingsStore.DirectoryPath;Directory.CreateDirectory(root);
        using var report=new StreamWriter(Path.Combine(root,"report.txt")){AutoFlush=true};
        try{
            var settings=SettingsStore.Load();
            foreach(string file in Directory.GetFiles(input).Where(p=>new[]{".mp4",".mp3",".wav"}.Contains(Path.GetExtension(p).ToLowerInvariant())).OrderBy(x=>x)){
                string label=Path.GetFileNameWithoutExtension(file);
                using WaveStream reader=Path.GetExtension(file).Equals(".wav",StringComparison.OrdinalIgnoreCase)?new WaveFileReader(file):new MediaFoundationReader(file);
                var provider=reader.ToSampleProvider();
                int rate=provider.WaveFormat.SampleRate,channels=provider.WaveFormat.Channels;
                if(label.Contains("jazz")&&reader.TotalTime.TotalSeconds>20)reader.CurrentTime=TimeSpan.FromSeconds(15);
                int step=Math.Max(1,rate/60);var pcm=new float[step*channels];var levels=new float[92];
                using var audio=new AudioEngine{HyperPulseEnabled=true,Sensitivity=settings.AudioSensitivity};
                var a=new QaPreviousVinylVisual{HyperPulseEnabled=true,Width=420,Height=420};
                var b=new VinylVisual{HyperPulseEnabled=true,Width=420,Height=420};
                a.SmoothingFactor=b.SmoothingFactor=settings.AudioSmoothing;
                if(Enum.TryParse<VinylQuality>(settings.VinylQuality,true,out var quality)){a.SetQuality(quality);b.SetQuality(quality);}
                a.Measure(new Size(420,420));a.Arrange(new Rect(0,0,420,420));a.UpdateLayout();
                b.Measure(new Size(420,420));b.Arrange(new Rect(0,0,420,420));b.UpdateLayout();
                a.SetTrack(true,null,true);b.SetTrack(true,null,true);
                string dir=Path.Combine(root,label);Directory.CreateDirectory(dir);
                using var csv=new StreamWriter(Path.Combine(dir,"frames.csv")){AutoFlush=true};
                csv.WriteLine("index,sample_time_ms,before_peak,after_peak,before_radius,after_radius");
                int tick=0,index=0,active=0;long samples=0;double maxdiff=0,minr=double.MaxValue,maxr=0;
                while(samples<rate*10L){
                    int n=provider.Read(pcm,0,pcm.Length);if(n==0)break;if(n%channels!=0)throw new InvalidDataException("Unaligned PCM");
                    audio.ProcessInterleavedSamplesForTest(n==pcm.Length?pcm:pcm.Take(n).ToArray(),channels,rate);
                    audio.SnapshotInto(levels);double dt=n/(double)(channels*rate);samples+=n/channels;
                    a.Tick(dt,levels);b.Tick(dt,levels);
                    if(++tick%2!=0)continue;
                    FluidOffscreenQa.DrawPair(a,b,Path.Combine(dir,$"{index:D4}.jpg"));
                    double ap=0,bp=0;for(int j=0;j<92;j++){ap=Math.Max(ap,a.SpectrumValue(j));bp=Math.Max(bp,b.SpectrumValue(j));}
                    maxdiff=Math.Max(maxdiff,Math.Abs(ap-bp));if(bp>.02)active++;
                    minr=Math.Min(minr,b.QaWaveMaxRadius);maxr=Math.Max(maxr,b.QaWaveMaxRadius);
                    csv.WriteLine(FormattableString.Invariant($"{index},{samples*1000.0/rate:F5},{ap:F6},{bp:F6},{a.QaWaveMaxRadius:F4},{b.QaWaveMaxRadius:F4}"));
                    index++;
                }
                if(index<120||active<30||maxdiff>1e-6||maxr>175||maxr-minr<2)throw new InvalidDataException($"Insufficient motion: {label}, frames={index}, active={active}, delta={maxdiff}, range={maxr-minr}");
                MakeAvi(dir,Path.Combine(root,label+"-comparison.avi"),840,450,30);
                report.WriteLine(FormattableString.Invariant($"PASS {label}: {index} actual rendered pairs, active={active}, PCM {rate}Hz/{channels}ch, same gain, band max difference={maxdiff}, ring radius range={minr:F3}..{maxr:F3}; sample-clock 30fps silent AVI"));
            }
            return 0;
        }catch(Exception e){report.WriteLine("FAIL "+e);return 1;}
    }
    static void Four(BinaryWriter w,string s)=>w.Write(Encoding.ASCII.GetBytes(s));
    static long Chunk(BinaryWriter w,string name){Four(w,name);long p=w.BaseStream.Position;w.Write(0u);return p;}
    static void End(BinaryWriter w,long p){long e=w.BaseStream.Position;w.BaseStream.Position=p;w.Write((uint)(e-p-4));w.BaseStream.Position=e;if((e-p-4)%2!=0)w.Write((byte)0);}
    static void MakeAvi(string folder,string path,int width,int height,int fps)
    {
        var images=Directory.GetFiles(folder,"*.jpg").OrderBy(x=>x).ToArray();int n=images.Length;
        using var w=new BinaryWriter(File.Create(path));
        long riff=Chunk(w,"RIFF");Four(w,"AVI ");
        long hdrl=Chunk(w,"LIST");Four(w,"hdrl");
        long avih=Chunk(w,"avih");w.Write(1000000/fps);w.Write(0);w.Write(0);w.Write(0x10);w.Write(n);w.Write(0);w.Write(1);w.Write(width*height*3);w.Write(width);w.Write(height);for(int i=0;i<4;i++)w.Write(0);End(w,avih);
        long strl=Chunk(w,"LIST");Four(w,"strl");long strh=Chunk(w,"strh");Four(w,"vids");Four(w,"MJPG");w.Write(0);w.Write((ushort)0);w.Write((ushort)0);w.Write(0);w.Write(1);w.Write(fps);w.Write(0);w.Write(n);w.Write(width*height*3);w.Write(-1);w.Write(0);w.Write((short)0);w.Write((short)0);w.Write((short)width);w.Write((short)height);End(w,strh);
        long strf=Chunk(w,"strf");w.Write(40);w.Write(width);w.Write(height);w.Write((ushort)1);w.Write((ushort)24);Four(w,"MJPG");w.Write(width*height*3);w.Write(0);w.Write(0);w.Write(0);w.Write(0);End(w,strf);End(w,strl);End(w,hdrl);
        long movi=Chunk(w,"LIST");long origin=w.BaseStream.Position;Four(w,"movi");
        var offsets=new System.Collections.Generic.List<(uint,uint)>();
        foreach(var img in images){var data=File.ReadAllBytes(img);uint offset=(uint)(w.BaseStream.Position-origin);long p=Chunk(w,"00dc");w.Write(data);End(w,p);offsets.Add((offset,(uint)data.Length));}End(w,movi);
        long idx=Chunk(w,"idx1");foreach(var entry in offsets){Four(w,"00dc");w.Write(0x10);w.Write(entry.Item1);w.Write(entry.Item2);}End(w,idx);End(w,riff);
    }
}
#endif
