using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Windows.Media.Control;
using NAudio.Wave;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace CharliVision.Renaissance;
internal sealed record SessionView(string Source,string Title,string Artist,string Album,bool Playing,double Position,double? Duration,double Rate,bool CanPlay,bool CanPause,bool CanNext,bool CanPrev,bool CanSeek,long Epoch);
internal sealed class MediaBroker : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private long _epoch;private string _identity="";private string _source="";private volatile bool _dirty=true; private bool _disposed;
    internal async Task<SessionView?> ReadAsync(){
        if(_disposed)return null;
        _manager??=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        if(!_subscribed){_manager.SessionsChanged+=ManagerChanged;_manager.CurrentSessionChanged+=CurrentChanged;_subscribed=true;}
        var all=_manager.GetSessions();
        var chosen=all.FirstOrDefault(x=>x.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)??_manager.GetCurrentSession()??all.FirstOrDefault();
        if(!ReferenceEquals(chosen,_session)){
            Detach();_session=chosen;string id=chosen?.SourceAppUserModelId??"";if(id!=_source){_source=id;_identity="";_epoch++;}
            if(chosen!=null){chosen.MediaPropertiesChanged+=MediaChanged;chosen.PlaybackInfoChanged+=PlaybackChanged;chosen.TimelinePropertiesChanged+=TimelineChanged;}
        }
        if(chosen==null){_identity="";return null;}
        var p=await chosen.TryGetMediaPropertiesAsync();
        if(_disposed||!ReferenceEquals(chosen,_session))return null;
        string key=chosen.SourceAppUserModelId+"|"+p.Title+"|"+p.Artist+"|"+p.AlbumTitle;
        if(key!=_identity){_identity=key;_epoch++;}
        var info=chosen.GetPlaybackInfo();var t=chosen.GetTimelineProperties();var c=info.Controls;
        bool playing=info.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        double? duration=t.EndTime>TimeSpan.Zero?t.EndTime.TotalMilliseconds:null;
        double position=t.Position.TotalMilliseconds;
        if(playing){var age=(DateTimeOffset.UtcNow-t.LastUpdatedTime).TotalMilliseconds;if(age>=0&&age<10000)position+=age*(info.PlaybackRate??1);}
        if(_dirty)_dirty=false;
        return new(chosen.SourceAppUserModelId,p.Title??"",p.Artist??"",p.AlbumTitle??"",playing,position,duration,info.PlaybackRate??1,c.IsPlayEnabled,c.IsPauseEnabled,c.IsNextEnabled,c.IsPreviousEnabled,c.IsPlaybackPositionEnabled,_epoch);
    }
    private bool _subscribed;
    private void ManagerChanged(GlobalSystemMediaTransportControlsSessionManager s,SessionsChangedEventArgs e)=>_dirty=true;
    private void CurrentChanged(GlobalSystemMediaTransportControlsSessionManager s,CurrentSessionChangedEventArgs e)=>_dirty=true;
    private void MediaChanged(GlobalSystemMediaTransportControlsSession s,MediaPropertiesChangedEventArgs e)=>_dirty=true;
    private void PlaybackChanged(GlobalSystemMediaTransportControlsSession s,PlaybackInfoChangedEventArgs e)=>_dirty=true;
    private void TimelineChanged(GlobalSystemMediaTransportControlsSession s,TimelinePropertiesChangedEventArgs e)=>_dirty=true;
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
    private AudioFileReader? _reader;private WaveOutEvent? _output;private AudioEngine? _audio;
    private readonly object _gate=new();private long _baseBytes;
    internal string? FilePath{get;private set;}
    internal bool Playing=>_output?.PlaybackState==PlaybackState.Playing;
    internal double Duration=>_reader?.TotalTime.TotalMilliseconds??0;
    internal double Position{get{lock(_gate){if(_reader==null||_output==null)return 0;return Math.Clamp((_baseBytes+_output.GetPosition())*1000.0/_reader.WaveFormat.AverageBytesPerSecond,0,Duration);}}}
    internal void Open(string path){
        Dispose();try{_reader=new AudioFileReader(path);_audio=new AudioEngine{HyperPulseEnabled=true};_output=new WaveOutEvent{DesiredLatency=80,NumberOfBuffers=3};
        _output.Init(new Tap(_reader,_audio));_baseBytes=0;FilePath=path;_output.Play();}catch{Dispose();throw;}
    }
    internal void Toggle(){if(_output==null)return;if(Playing)_output.Pause();else _output.Play();}
    internal void Seek(double position){
        if(_reader==null||_output==null)return;
        // Recreate output to clear queued audio, then reset analysis.
        bool was=Playing;_output.Stop();_output.Dispose();_audio?.Dispose();_reader.CurrentTime=TimeSpan.FromMilliseconds(Math.Clamp(position,0,Duration));_baseBytes=_reader.Position;
        _audio=new AudioEngine{HyperPulseEnabled=true};_output=new WaveOutEvent{DesiredLatency=80,NumberOfBuffers=3};_output.Init(new Tap(_reader,_audio));if(was)_output.Play();
    }
    internal void Snapshot(float[] values){if(Playing&&_audio!=null)_audio.SnapshotInto(values);else Array.Clear(values);}
    public void Dispose(){_output?.Stop();_output?.Dispose();_output=null;_reader?.Dispose();_reader=null;_audio?.Dispose();_audio=null;FilePath=null;}
    private sealed class Tap : ISampleProvider{
        private readonly ISampleProvider _source;private readonly AudioEngine _engine;
        internal Tap(ISampleProvider source,AudioEngine engine){_source=source;_engine=engine;}
        public WaveFormat WaveFormat=>_source.WaveFormat;
        public int Read(float[] buffer,int offset,int count){
            int n=_source.Read(buffer,offset,count);
            if(n>0){var block=new float[n];Array.Copy(buffer,offset,block,0,n);_engine.ProcessInterleavedSamplesForTest(block,WaveFormat.Channels,WaveFormat.SampleRate);}
            return n;
        }
    }
}
internal sealed record WordTiming(string Text,double Start,double End);
internal sealed record LineTiming(string Text,double Start,double End,WordTiming[] Words);
internal sealed class LocalLyrics
{
    internal string Tier{get;private set;}="UNAVAILABLE";
    internal LineTiming[] Lines{get;private set;}=Array.Empty<LineTiming>();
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
            else if(ext==".yaml"||ext==".yml"){
                // Restrict legacy parser to bounded, simple authoring documents.
                if(raw.Split('\n').Length>10000||raw.Contains('\t')||raw.IndexOfAny(new[]{'&','*','!','{','}','[',']'})>=0||raw.Split('\n').Any(x=>x.Length-x.TrimStart(' ').Length>32))continue;
                parsed=WordLyricsParser.ParseLyricsfile(raw);
            }else parsed=LyricsService.ParseLrc(raw);
            var result=Validate(parsed,duration);
            if(result.Lines.Length>0)return result;
        }
        return new LocalLyrics();
    }
    internal static LocalLyrics Validate(IReadOnlyList<LyricLine> source,double duration){
        if(!double.IsFinite(duration)||duration<=0)return new LocalLyrics();
        var rows=source.Where(x=>x.Time.TotalMilliseconds>=0&&x.Time.TotalMilliseconds<duration&&!string.IsNullOrWhiteSpace(x.Text)&&x.Text.Length<=400).Take(500).OrderBy(x=>x.Time).ToArray();
        var lines=new List<LineTiming>();bool allWords=true;
        for(int i=0;i<rows.Length;i++){
            var row=rows[i];double start=row.Time.TotalMilliseconds,end=i+1<rows.Length?rows[i+1].Time.TotalMilliseconds:duration;
            if(end<=start)continue;
            var words=new List<WordTiming>();double last=start;bool valid=row.Words is {Count:>0 and <=80};
            foreach(var w in row.Words??Array.Empty<LyricWord>()){
                double a=w.Start.TotalMilliseconds,b=w.End?.TotalMilliseconds??-1;
                if(a<last||b<=a||b>end||string.IsNullOrEmpty(w.Text)){valid=false;break;}words.Add(new(w.Text,a,b));last=b;
            }
            valid &= Identity.Normal(string.Concat(words.Select(w=>w.Text)))==Identity.Normal(row.Text);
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
