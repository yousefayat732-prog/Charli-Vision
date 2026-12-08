using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Windows.Media.Control;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace CharliVision.Renaissance;
internal sealed record SessionView(string Source,string Title,string Artist,string Album,bool Playing,double Position,double? Duration,double Rate,bool CanPlay,bool CanPause,bool CanNext,bool CanPrev,bool CanSeek,long Epoch);
internal sealed class MediaBroker : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private long _epoch;private string _identity="";private string _source="";private long _revision; private bool _disposed; private string? _selected; internal string[] Sources{get;private set;}=Array.Empty<string>(); internal void Select(string? source){_selected=source;Interlocked.Increment(ref _revision);}
    internal async Task<SessionView?> ReadAsync(){
        if(_disposed)return null;
        _manager??=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        if(!_subscribed){_manager.SessionsChanged+=ManagerChanged;_manager.CurrentSessionChanged+=CurrentChanged;_subscribed=true;}
        var all=_manager.GetSessions();
        Sources=all.Select(x=>x.SourceAppUserModelId).Distinct(StringComparer.Ordinal).OrderBy(x=>x).ToArray();
        var current=_manager.GetCurrentSession();
        var chosen=(_selected==null?null:all.FirstOrDefault(x=>x.SourceAppUserModelId==_selected))
            ??(current?.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing?current:null)
            ??all.FirstOrDefault(x=>x.SourceAppUserModelId==_source&&x.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            ??all.FirstOrDefault(x=>x.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            ??all.FirstOrDefault(x=>x.SourceAppUserModelId==_source)??current??all.FirstOrDefault();
        if(!ReferenceEquals(chosen,_session)){
            Detach();_session=chosen;string id=chosen?.SourceAppUserModelId??"";if(id!=_source){_source=id;_identity="";_epoch++;}
            if(chosen!=null){chosen.MediaPropertiesChanged+=MediaChanged;chosen.PlaybackInfoChanged+=PlaybackChanged;chosen.TimelinePropertiesChanged+=TimelineChanged;}
        }
        if(chosen==null){_identity="";return null;}
        long revision=Interlocked.Read(ref _revision);var p=await chosen.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        if(_disposed||!ReferenceEquals(chosen,_session)||revision!=Interlocked.Read(ref _revision))return null;
        string key=chosen.SourceAppUserModelId+"|"+p.Title+"|"+p.Artist+"|"+p.AlbumTitle;
        if(key!=_identity){_identity=key;_epoch++;}
        var info=chosen.GetPlaybackInfo();var t=chosen.GetTimelineProperties();var c=info.Controls;
        bool playing=info.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        double? duration=t.EndTime>TimeSpan.Zero?t.EndTime.TotalMilliseconds:null;
        double position=t.Position.TotalMilliseconds;
        if(playing){var age=(DateTimeOffset.UtcNow-t.LastUpdatedTime).TotalMilliseconds;if(age>=0&&age<10000)position+=age*(info.PlaybackRate??1);}
        
        return new(chosen.SourceAppUserModelId,p.Title??"",p.Artist??"",p.AlbumTitle??"",playing,position,duration,info.PlaybackRate??1,c.IsPlayEnabled,c.IsPauseEnabled,c.IsNextEnabled,c.IsPreviousEnabled,c.IsPlaybackPositionEnabled,_epoch);
    }
    private bool _subscribed;
    private void ManagerChanged(GlobalSystemMediaTransportControlsSessionManager s,SessionsChangedEventArgs e)=>Interlocked.Increment(ref _revision);
    private void CurrentChanged(GlobalSystemMediaTransportControlsSessionManager s,CurrentSessionChangedEventArgs e)=>Interlocked.Increment(ref _revision);
    private void MediaChanged(GlobalSystemMediaTransportControlsSession s,MediaPropertiesChangedEventArgs e)=>Interlocked.Increment(ref _revision);
    private void PlaybackChanged(GlobalSystemMediaTransportControlsSession s,PlaybackInfoChangedEventArgs e)=>Interlocked.Increment(ref _revision);
    private void TimelineChanged(GlobalSystemMediaTransportControlsSession s,TimelinePropertiesChangedEventArgs e)=>Interlocked.Increment(ref _revision);
    private void Detach(){if(_session==null)return;_session.MediaPropertiesChanged-=MediaChanged;_session.PlaybackInfoChanged-=PlaybackChanged;_session.TimelinePropertiesChanged-=TimelineChanged;}
    internal async Task<bool> Command(string command,double position=0){
        var s=_session;if(s==null)return false;var c=s.GetPlaybackInfo().Controls;
        return command switch{
            "play" when c.IsPlayEnabled=>await s.TryPlayAsync(),
            "pause" when c.IsPauseEnabled=>await s.TryPauseAsync(),
            "next" when c.IsNextEnabled=>await s.TrySkipNextAsync(),
            "previous" when c.IsPreviousEnabled=>await s.TrySkipPreviousAsync(),
            "seek" when c.IsPlaybackPositionEnabled=>await s.TryChangePlaybackPositionAsync(TimeSpan.FromMilliseconds(position).Ticks),
            _=>false};
    }
    public void Dispose(){_disposed=true;Detach();if(_manager!=null&&_subscribed){_manager.SessionsChanged-=ManagerChanged;_manager.CurrentSessionChanged-=CurrentChanged;}}
}
internal sealed class LocalPlayer : IDisposable
{
    private AudioFileReader? _reader;private WaveOutEvent? _output;
    private Tap? _tap;
    private long _baseBytes;private float _streamGain=1;private bool _analysisEnabled=true;
    internal string? FilePath{get;private set;}
    internal bool Playing=>_output?.PlaybackState==PlaybackState.Playing;
    internal bool AnalysisEnabled=>_analysisEnabled;
    internal void SetAnalysisEnabled(bool enabled){_analysisEnabled=enabled;_tap?.SetEnabled(enabled);}
    internal double Duration=>_reader?.TotalTime.TotalMilliseconds??0;
    internal double Position{
        get{
            if(_reader==null||_output==null)return 0;
            return Math.Clamp((_baseBytes+_output.GetPosition())*1000.0/_reader.WaveFormat.AverageBytesPerSecond,0,Duration);
        }
    }
    internal void Open(string path,float streamGain=1){
        Dispose();try{_reader=new AudioFileReader(path);_streamGain=Math.Clamp(streamGain,0,1);_baseBytes=0;CreateOutput();FilePath=path;_output!.Play();}catch{Dispose();throw;}
    }
    private void CreateOutput(){
        
        _tap=new Tap(_reader!,_baseBytes,_streamGain);_tap.SetEnabled(_analysisEnabled);
        _output=new WaveOutEvent{DesiredLatency=80,NumberOfBuffers=3};
        // Explicit float provider: device byte clock and reader byte clock have identical units.
        _output.Init(new SampleToWaveProvider(_tap));
    }
    internal void Toggle(){
        if(_output==null)return;
        if(Playing)_output.Pause();
        else {if(Position>=Duration-30)Seek(0);_output!.Play();}
    }
    internal void Seek(double position){
        if(_reader==null||_output==null)return;
        bool was=Playing;ReleaseOutput();
        try{_reader.CurrentTime=TimeSpan.FromMilliseconds(Math.Clamp(position,0,Duration));_baseBytes=_reader.Position;CreateOutput();if(was)_output!.Play();}catch{Dispose();throw;}
    }
    internal void Snapshot(float[] values){
        if(!Playing||_tap==null||_reader==null){Array.Clear(values);return;}
        _tap.At((long)(Position*_reader.WaveFormat.AverageBytesPerSecond/1000),values);
    }
    private void ReleaseOutput(){_output?.Stop();_output?.Dispose();_output=null;_tap=null;}
    public void Dispose(){ReleaseOutput();_reader?.Dispose();_reader=null;FilePath=null;}
    private sealed class Tap : ISampleProvider{
        private readonly ISampleProvider _source;private HyperPulseDsp _dsp;private int _enabled=1;private bool _wasEnabled=true;
        private readonly float _gain;private long _bytes;
        private readonly object _gate=new();private const int Capacity=64;
        private readonly float[][] _history=Enumerable.Range(0,Capacity).Select(_=>new float[92]).ToArray();
        private readonly long[] _ends=new long[Capacity];
        private int _next,_count;
        internal Tap(ISampleProvider source,long start,float gain){_source=source;_dsp=new HyperPulseDsp(source.WaveFormat.SampleRate,source.WaveFormat.Channels);_bytes=start;_gain=gain;}
        public WaveFormat WaveFormat=>_source.WaveFormat;
        internal void SetEnabled(bool value)=>System.Threading.Volatile.Write(ref _enabled,value?1:0);
        public int Read(float[] buffer,int offset,int count){
            int n=_source.Read(buffer,offset,count);
            if(n>0){
                if(System.Threading.Volatile.Read(ref _enabled)==0){
                    _bytes+=n*sizeof(float);
                    if(_wasEnabled){lock(_gate){_next=_count=0;}_wasEnabled=false;}
                }else{
                    if(!_wasEnabled){_dsp=new HyperPulseDsp(WaveFormat.SampleRate,WaveFormat.Channels);_wasEnabled=true;}
                    int channels=WaveFormat.Channels;
                    for(int i=offset;i+channels<=offset+n;i+=channels){
                        _bytes+=channels*sizeof(float);
                        if(!_dsp.Push(buffer.AsSpan(i,channels),1))continue;
                        lock(_gate){Array.Copy(_dsp.Levels,_history[_next],92);_ends[_next]=_bytes;_next=(_next+1)%Capacity;_count=Math.Min(Capacity,_count+1);}
                    }
                }
                if(_gain!=1)for(int i=offset;i<offset+n;i++)buffer[i]*=_gain;
            }
            return n;
        }
        internal void At(long bytes,float[] dest){
            if(System.Threading.Volatile.Read(ref _enabled)==0){Array.Clear(dest);return;}
            lock(_gate){
                for(int age=0;age<_count;age++){int i=(_next-1-age+Capacity)%Capacity;if(_ends[i]<=bytes){Array.Copy(_history[i],dest,92);return;}}
                Array.Clear(dest);
            }
        }
    }
}
internal sealed record WordTiming(string Text,double Start,double End);
internal sealed record LineTiming(string Text,double Start,double End,WordTiming[] Words);
internal sealed class LocalLyrics
{
    internal string Tier{get;private set;}="UNAVAILABLE";
    internal LineTiming[] Lines{get;private set;}=Array.Empty<LineTiming>();
    internal LocalLyrics WithTier(string tier)=>new LocalLyrics{Tier=tier,Lines=Lines};
    internal static LocalLyrics Plain(string text,double duration)=>new LocalLyrics{Tier="PLAIN_LYRICS",Lines=text.Split('\n').Take(500).Select(t=>new LineTiming(t.TrimEnd('\r'),0,duration,Array.Empty<WordTiming>())).ToArray()};
    internal static LocalLyrics FromLrc(string path,double duration){
        var result=new LocalLyrics();if(!File.Exists(path))return result;
        if(new FileInfo(path).Length>262144)throw new InvalidDataException("Lyrics file exceeds limit");
        var lines=new List<LineTiming>();var plain=new List<string>();
        foreach(string row in File.ReadLines(path)){
            var matches=Regex.Matches(row,@"\[(\d{1,3}):(\d{2})(?:\.(\d{1,3}))?\]");
            if(matches.Count==0){if(!row.StartsWith("[")&&!string.IsNullOrWhiteSpace(row))plain.Add(row.Trim());continue;}
            string text=row.Substring(matches[^1].Index+matches[^1].Length).Trim();
            if(text.Length==0)continue;
            foreach(Match m in matches){double ms=(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value))*1000+ (m.Groups[3].Success?int.Parse(m.Groups[3].Value.PadRight(3,'0')):0);
                if(int.Parse(m.Groups[2].Value)<60&&ms>=0&&ms<duration)lines.Add(new(text,ms,duration,Array.Empty<WordTiming>()));}
        }
        var sorted=lines.OrderBy(x=>x.Start).ToArray();
        if(sorted.Length>0){for(int i=0;i<sorted.Length-1;i++)sorted[i]=sorted[i] with{End=sorted[i+1].Start};result.Lines=sorted.Where(x=>x.End>x.Start).ToArray();result.Tier="LOCAL_LINE_SYNC";}
        else if(plain.Count>0){result.Lines=plain.Select(s=>new LineTiming(s,0,duration,Array.Empty<WordTiming>())).ToArray();result.Tier="PLAIN_LYRICS";}
        return result;
    }
    internal static LocalLyrics FromSidecar(string audioPath,double duration){
        foreach(var ext in new[]{".ttml",".yaml",".yml",".lrc",".txt"}){
            string path=Path.ChangeExtension(audioPath,ext);if(!File.Exists(path))continue;
            if(new FileInfo(path).Length>262144)continue;
            if(ext==".txt"){var text=File.ReadAllText(path);if(!string.IsNullOrWhiteSpace(text))return new LocalLyrics{Tier="PLAIN_LYRICS",Lines=text.Split('\n').Take(500).Select(t=>new LineTiming(t.TrimEnd('\r'),0,duration,Array.Empty<WordTiming>())).ToArray()};continue;}
            string raw=File.ReadAllText(path);IReadOnlyList<LyricLine> parsed;
            if(ext==".ttml")parsed=BetterLyricsTtml.Parse(raw,TimeSpan.FromMilliseconds(duration));
            else if(ext==".yaml"||ext==".yml")parsed=RenaissanceLyricParsers.Yaml(raw);
            else parsed=RenaissanceLyricParsers.Lrc(raw);
            var result=Validate(parsed,duration);
            if(result.Lines.Length>0)return result;
        }
        return new LocalLyrics();
    }
    internal static LocalLyrics Validate(IReadOnlyList<LyricLine> source,double duration){
        if(!double.IsFinite(duration)||duration<=0)return new LocalLyrics();
        var rows=source.Where(x=>x.Time.TotalMilliseconds>=0&&x.Time.TotalMilliseconds<duration&&!string.IsNullOrWhiteSpace(x.Text)&&x.Text.Length<=400).Take(500).GroupBy(x=>x.Time).OrderBy(g=>g.Key).Select(g=>g.Count()==1?g.First():new LyricLine(g.Key,string.Join(Environment.NewLine,g.Select(x=>x.Text)),null)).ToArray();
        var lines=new List<LineTiming>();bool allWords=true;
        for(int i=0;i<rows.Length;i++){
            var row=rows[i];double start=row.Time.TotalMilliseconds,end=i+1<rows.Length?rows[i+1].Time.TotalMilliseconds:duration;
            if(end<=start)continue;
            var words=new List<WordTiming>();double last=start;bool valid=row.Words is {Count:>0 and <=80};
            foreach(var w in row.Words??Array.Empty<LyricWord>()){
                double a=w.Start.TotalMilliseconds,b=w.End?.TotalMilliseconds??-1;
                if(a<last||b<=a||b>end||string.IsNullOrEmpty(w.Text)){valid=false;break;}words.Add(new(w.Text,a,b));last=b;
            }
            valid &= RenaissanceLyricParsers.SameText(string.Concat(words.Select(w=>w.Text)),row.Text)&&RenaissanceLyricParsers.WholeGraphemes(words.Select(w=>w.Text));
            allWords &= valid;
            lines.Add(new(row.Text,start,end,valid?words.ToArray():Array.Empty<WordTiming>()));
        }
        return new LocalLyrics{Lines=lines.ToArray(),Tier=lines.Count==0?"UNAVAILABLE":allWords?"LOCAL_WORD_TIMING":"LOCAL_LINE_TIMING"};
    }
    internal static LocalLyrics Demo(string file){
        using var doc=JsonDocument.Parse(File.ReadAllText(file));var rows=new List<LineTiming>();
        foreach(var l in doc.RootElement.GetProperty("lines").EnumerateArray()){
            var words=l.GetProperty("words").EnumerateArray().Select(w=>new WordTiming(w.GetProperty("text").GetString()??"",w.GetProperty("startMs").GetDouble(),w.GetProperty("endMs").GetDouble())).ToArray();
            double a=l.GetProperty("startMs").GetDouble(),b=l.GetProperty("endMs").GetDouble();double last=a;
            bool valid=double.IsFinite(a)&&double.IsFinite(b)&&a>=0&&b>a;
            foreach(var w in words){valid &= double.IsFinite(w.Start)&&double.IsFinite(w.End)&&w.Start>=last&&w.End>w.Start&&w.End<=b;last=w.End;}
            if(!valid)throw new InvalidDataException("Invalid demo timing");
            rows.Add(new(l.GetProperty("text").GetString()??"",a,b,words));
        }
        return new LocalLyrics{Lines=rows.ToArray(),Tier="DEMO · AUTHOR TIMING"};
    }
}
