using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace CharliVision.Renaissance;
internal static class ResolverQa
{
    private sealed class Handler:HttpMessageHandler{
        internal int Calls;internal Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>>? Reply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){Calls++;return Reply!(req,ct);}
    }
    private sealed class Provider:ILyricsProvider{
        internal int Calls;internal ProviderOutcome Outcome=new("NOT_FOUND");
        public Task<ProviderOutcome> Fetch(AuthorizedTrack track,CancellationToken cancel){Calls++;return Task.FromResult(Outcome);}
    }
    private static HttpResponseMessage Json(HttpStatusCode code,string? body=null){
        var r=new HttpResponseMessage(code);r.Content=new StringContent(body??"{}",Encoding.UTF8,"application/json");return r;
    }
    internal static async Task<int> Run(string output){
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"resolver-report.txt")){AutoFlush=true};
        int fails=0;void Check(string name,bool ok){log.WriteLine((ok?"PASS ":"FAIL ")+name);if(!ok)fails++;}
        try{
            DateTimeOffset now=DateTimeOffset.UtcNow;var handler=new Handler();using var client=new LrcLibProvider(handler,()=>now,TimeSpan.FromMilliseconds(150));
            var track=new AuthorizedTrack("Original test song","QA composer","QA album",8000,true);
            var resolver=new LyricsResolver(new ILyricsProvider[]{client},()=>now);
            var fallback=new Provider{Outcome=new("SUCCESS",LocalLyrics.Plain("Own QA text",8000))};
            string payload=JsonSerializer.Serialize(new{trackName=track.Title,artistName=track.Artist,albumName=track.Album,duration=8,syncedLyrics="[00:01.000]Eigener Test\n[00:04.000]Ende",plainLyrics="Eigener Test\nEnde"});
            handler.Reply=(_,_)=>Task.FromResult(Json(HttpStatusCode.NotFound));
            Check("Rights gate prevents any network request",(await resolver.Resolve(track with{RightsConfirmed=false},CancellationToken.None)).Status=="DISALLOWED_OR_UNKNOWN"&&handler.Calls==0);
            Check("404 classified",(await resolver.Resolve(track,CancellationToken.None)).Status=="NOT_FOUND");
            Check("Negative TTL cache",(await resolver.Resolve(track,CancellationToken.None)).Status=="NOT_FOUND"&&handler.Calls==1);
            now=now.AddMinutes(3);
            handler.Reply=(req,_)=>{Check("Exact HTTPS host and signature",req.RequestUri?.Scheme=="https"&&req.RequestUri.Host=="lrclib.net"&&req.RequestUri.AbsolutePath=="/api/get"&&req.RequestUri.Query.Contains("duration=8.000"));return Task.FromResult(Json(HttpStatusCode.OK,payload));};
            var recovered=await resolver.Resolve(track,CancellationToken.None);
            Check("Recovery after negative TTL",recovered.Lyrics?.Tier=="PROVIDER_LINE_TIMING");
            handler.Reply=(_,_)=>Task.FromResult(Json(HttpStatusCode.OK,payload.Replace("\"duration\":8","\"duration\":20")));
            Check("Wrong recording duration rejected",(await resolver.Resolve(track,CancellationToken.None,true)).Status=="AMBIGUOUS");
            handler.Reply=(_,_)=>Task.FromResult(Json(HttpStatusCode.OK,"{bad"));
            Check("Malformed payload classified",(await resolver.Resolve(track,CancellationToken.None,true)).Status=="INVALID");
            handler.Reply=(_,_)=>Task.FromException<HttpResponseMessage>(new HttpRequestException("offline QA"));
            Check("Offline classified",(await resolver.Resolve(track,CancellationToken.None,true)).Status=="OFFLINE");
            handler.Reply=async(_,ct)=>{await Task.Delay(1000,ct);return Json(HttpStatusCode.OK,payload);};
            Check("Bounded timeout",(await resolver.Resolve(track,CancellationToken.None,true)).Status=="TIMEOUT");
            handler.Reply=(_,_)=>{var response=Json((HttpStatusCode)429);response.Headers.RetryAfter=new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));return Task.FromResult(response);};
            Check("429 classified",(await resolver.Resolve(track,CancellationToken.None,true)).Status=="RATE_LIMITED");
            int calls=handler.Calls;now=now.AddSeconds(29);
            Check("Retry-After respected",(await resolver.Resolve(track,CancellationToken.None,true)).Status=="RATE_LIMITED"&&handler.Calls==calls);
            var multi=new LyricsResolver(new ILyricsProvider[]{client,fallback},()=>now);
            Check("Allowed fallback continues during backoff",(await multi.Resolve(track,CancellationToken.None)).Lyrics?.Tier=="PLAIN_LYRICS"&&fallback.Calls==1&&handler.Calls==calls);
            now=now.AddSeconds(2);handler.Reply=(_,_)=>Task.FromResult(Json(HttpStatusCode.OK,payload));
            Check("Retry recovery after deadline",(await resolver.Resolve(track,CancellationToken.None,true)).Lyrics!=null&&handler.Calls==calls+1);
            using var epochs=new EpochGate();int stale=0,accepted=0;
            var completions=new List<(long Epoch,TaskCompletionSource<ProviderOutcome> Pending)>();
            var continuations=new List<Task>();
            for(int i=0;i<101;i++){
                var epoch=epochs.Advance();var pending=new TaskCompletionSource<ProviderOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                completions.Add((epoch.Epoch,pending));
                continuations.Add(Apply(epoch.Epoch,pending.Task));
            }
            async Task Apply(long epoch,Task<ProviderOutcome> task){var result=await task;if(epochs.Accept(epoch)){if(result.Lyrics!=null)Interlocked.Increment(ref accepted);}else Interlocked.Increment(ref stale);}
            // Resolve every request out of order, deliberately ignoring cancellation.
            foreach(var item in completions.AsEnumerable().Reverse())item.Pending.SetResult(recovered);
            await Task.WhenAll(continuations);
            Check("100 delayed obsolete responses suppressed; latest accepted",stale==100&&accepted==1);
            log.WriteLine("Scope: actual resolver and HTTP client, deterministic injected HTTP replies, no external lyrics or private metadata fetched.");
        }catch(Exception e){log.WriteLine("FAIL "+e);fails++;}
        log.WriteLine("FAILURES="+fails);return fails==0?0:1;
    }
}
