using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CharliVision.Renaissance;
internal sealed record AuthorizedTrack(string Title,string Artist,string Album,double DurationMs,bool RightsConfirmed)
{
    internal string Key=>JsonSerializer.Serialize(new[]{Identity.Normal(Title),Identity.Normal(Artist),Identity.Normal(Album),DurationMs.ToString("R",CultureInfo.InvariantCulture)});
    internal bool Valid=>RightsConfirmed&&!string.IsNullOrWhiteSpace(Title)&&!string.IsNullOrWhiteSpace(Artist)&&!string.IsNullOrWhiteSpace(Album)&&Title.Length<=250&&Artist.Length<=250&&Album.Length<=250&&double.IsFinite(DurationMs)&&DurationMs>=1000&&DurationMs<=3600000;
}
internal sealed record ProviderOutcome(string Status,LocalLyrics? Lyrics=null);
internal interface ILyricsProvider{Task<ProviderOutcome> Fetch(AuthorizedTrack track,CancellationToken cancel);}
internal sealed class LrcLibProvider : ILyricsProvider, IDisposable
{
    private readonly HttpClient _http;private readonly SemaphoreSlim _serial=new(1,1);
    private readonly Func<DateTimeOffset> _now;private DateTimeOffset _blockedUntil;
    private readonly TimeSpan _timeout;
    internal LrcLibProvider(HttpMessageHandler? handler=null,Func<DateTimeOffset>? now=null,TimeSpan? timeout=null){
        _http=new HttpClient(handler??new HttpClientHandler{AllowAutoRedirect=false}){Timeout=Timeout.InfiniteTimeSpan};
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("CharliVision-Renaissance/13.0 (https://github.com/yousefayat732-prog/Charli-Vision)");
        _now=now??(()=>DateTimeOffset.UtcNow);_timeout=timeout??TimeSpan.FromSeconds(5);
    }
    public async Task<ProviderOutcome> Fetch(AuthorizedTrack track,CancellationToken cancel){
        if(!track.Valid)return new("DISALLOWED_OR_UNKNOWN");
        await _serial.WaitAsync(cancel);
        try{
            if(_now()<_blockedUntil)return new("RATE_LIMITED");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);timeout.CancelAfter(_timeout);
            var token=timeout.Token;
            string q="https://lrclib.net/api/get?track_name="+Uri.EscapeDataString(track.Title)+"&artist_name="+Uri.EscapeDataString(track.Artist)+"&album_name="+Uri.EscapeDataString(track.Album)+"&duration="+(track.DurationMs/1000).ToString("F3",CultureInfo.InvariantCulture);
            try{
                using var response=await _http.GetAsync(q,HttpCompletionOption.ResponseHeadersRead,token);
                if(response.StatusCode==HttpStatusCode.NotFound)return new("NOT_FOUND");
                if((int)response.StatusCode is 429 or 503){
                    var retry=response.Headers.RetryAfter;
                    var delay=retry?.Delta??(retry?.Date is DateTimeOffset until?until-_now():TimeSpan.FromSeconds(30));
                    if(delay<TimeSpan.Zero)delay=TimeSpan.Zero;
                    _blockedUntil=_now()+delay+TimeSpan.FromMilliseconds(250);
                    return new((int)response.StatusCode==429?"RATE_LIMITED":"SERVER_BUSY");
                }
                if(!response.IsSuccessStatusCode)return new("HTTP_ERROR");
                if(response.Content.Headers.ContentType?.MediaType!="application/json"||response.Content.Headers.ContentLength>524288)return new("INVALID");
                using var stream=await response.Content.ReadAsStreamAsync(token);using var ms=new MemoryStream();var buffer=new byte[8192];
                int n;while((n=await stream.ReadAsync(buffer.AsMemory(),token))>0){if(ms.Length+n>524288)return new("INVALID");ms.Write(buffer,0,n);}
                using var doc=JsonDocument.Parse(ms.ToArray(),new JsonDocumentOptions{MaxDepth=16});
                var r=doc.RootElement;
                if(r.ValueKind!=JsonValueKind.Object)return new("INVALID");
                string Text(string name)=>r.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
                if(!r.TryGetProperty("duration",out var duration)||duration.ValueKind!=JsonValueKind.Number||!duration.TryGetDouble(out double seconds)||!double.IsFinite(seconds)||seconds<=0||seconds>3600)return new("AMBIGUOUS");
                var query=JsonSerializer.SerializeToElement(new{title=track.Title,artist=track.Artist,album=track.Album,durationMs=(long)Math.Round(track.DurationMs)});
                var candidates=JsonSerializer.SerializeToElement(new[]{new{id="lrclib",title=Text("trackName"),artist=Text("artistName"),album=Text("albumName"),durationMs=(long)Math.Round(seconds*1000)}});
                // Provider needs a known matching album, not merely an omitted field.
                if(string.IsNullOrWhiteSpace(Text("albumName"))||Identity.Resolve(query,candidates)!="lrclib")return new("AMBIGUOUS");
                var yaml=LocalLyrics.Validate(RenaissanceLyricParsers.Yaml(Text("lyricsfile")),track.DurationMs);
                var lrc=LocalLyrics.Validate(RenaissanceLyricParsers.Lrc(Text("syncedLyrics")),track.DurationMs);
                // Provider times and exact metadata are validated structurally; not independent recording/alignment verification.
                if(yaml.Tier=="LOCAL_WORD_TIMING")return new("SUCCESS",yaml.WithTier("PROVIDER_WORD_TIMING"));
                if(lrc.Lines.Length>0)return new("SUCCESS",lrc.WithTier("PROVIDER_LINE_TIMING"));
                if(yaml.Lines.Length>0)return new("SUCCESS",yaml.WithTier("PROVIDER_LINE_TIMING"));
                string plain=Text("plainLyrics");if(plain.Length>0&&plain.Length<=250000)return new("SUCCESS",LocalLyrics.Plain(plain,track.DurationMs));
                if(r.TryGetProperty("instrumental",out var ins)&&ins.ValueKind==JsonValueKind.True)return new("INSTRUMENTAL_REPORTED");
                return new("NOT_FOUND");
            }catch(OperationCanceledException)when(!cancel.IsCancellationRequested){return new("TIMEOUT");}
            catch(HttpRequestException){return new("OFFLINE");}
            catch(JsonException){return new("INVALID");}
            catch(InvalidOperationException){return new("INVALID");}
        }finally{_serial.Release();}
    }
    public void Dispose(){_http.Dispose();}
}
internal sealed class LyricsResolver
{
    private readonly ILyricsProvider[] _providers;private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<string,(DateTimeOffset Until,ProviderOutcome Outcome)> _cache=new();
    private readonly object _gate=new();
    internal LyricsResolver(ILyricsProvider[] providers,Func<DateTimeOffset>? now=null){_providers=providers;_now=now??(()=>DateTimeOffset.UtcNow);}
    internal async Task<ProviderOutcome> Resolve(AuthorizedTrack track,CancellationToken token,bool force=false){
        if(!track.Valid)return new("DISALLOWED_OR_UNKNOWN");
        if(!force){lock(_gate){if(_cache.TryGetValue(track.Key,out var hit)&&hit.Until>_now())return hit.Outcome;}}
        ProviderOutcome last=new("NOT_FOUND");bool allNotFound=true;
        foreach(var provider in _providers){
            token.ThrowIfCancellationRequested();last=await provider.Fetch(track,token);token.ThrowIfCancellationRequested();
            allNotFound&=last.Status=="NOT_FOUND";
            if(last.Lyrics!=null)break;
        }
        // In-memory only; no copyrighted lyric persistence or private metadata logging.
        if(last.Lyrics!=null||allNotFound){lock(_gate){if(_cache.Count>=64)_cache.Clear();_cache[track.Key]=(_now()+TimeSpan.FromMinutes(last.Lyrics!=null?15:2),last);}}
        return last;
    }
}
