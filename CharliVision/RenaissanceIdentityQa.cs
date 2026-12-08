using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
namespace CharliVision.Renaissance;
internal static class RecordingIdentityQa
{
    private sealed record Recording(string Id,string Title,string Artist,long Duration,string Disambiguation,string[] Albums);
    internal static int Run(string corpus,string output){
        Directory.CreateDirectory(output);using var log=new StreamWriter(Path.Combine(output,"identity-report.txt")){AutoFlush=true};
        using var details=new StreamWriter(Path.Combine(output,"identity-cases.jsonl")){AutoFlush=true};
        int total=0,strongAccepted=0,strongFalse=0,negativeFalse=0,metadataAccepted=0,metadataFalse=0,metadataUnknown=0,crossRelease=0,versioned=0,families=0;
        try{
            using var doc=JsonDocument.Parse(File.ReadAllText(corpus));
            var used=new HashSet<string>();
            foreach(var family in doc.RootElement.GetProperty("families").EnumerateArray()){
                var recordings=family.GetProperty("recordings").EnumerateArray().Select(x=>new Recording(x.GetProperty("recordingId").GetString()!,x.GetProperty("title").GetString()!,x.GetProperty("artist").GetString()!,x.GetProperty("durationMs").GetInt64(),x.GetProperty("disambiguation").GetString()??"",x.GetProperty("releases").EnumerateArray().Select(y=>y.GetProperty("title").GetString()??"").Where(y=>y.Length>0).Distinct().ToArray())).Where(x=>x.Albums.Length>0&&x.Duration>0&&x.Title.Length>0&&x.Artist.Length>0).GroupBy(x=>x.Id).Select(x=>x.First()).ToArray();
                if(recordings.Length<2)continue;families++;
                foreach(var q in recordings){
                    if(!used.Add(q.Id))continue;total++;
                    if(q.Albums.Length>1)crossRelease++;
                    if(!string.IsNullOrWhiteSpace(q.Disambiguation)||new[]{"live","acoustic","remix","edit","instrumental","karaoke","remaster"}.Any(v=>q.Title.Contains(v,StringComparison.OrdinalIgnoreCase)))versioned++;
                    object Candidate(Recording x,bool alternative)=>new{id=x.Id,recordingId=x.Id,title=x.Title,artist=x.Artist,durationMs=x.Duration,album=alternative?x.Albums[^1]:x.Albums[0],disambiguation=x.Disambiguation};
                    var strongQuery=JsonSerializer.SerializeToElement(Candidate(q,false));
                    var strongCandidates=JsonSerializer.SerializeToElement(recordings.Select(x=>Candidate(x,true)).ToArray());
                    string strong=Identity.Resolve(strongQuery,strongCandidates);
                    if(strong==q.Id)strongAccepted++;else if(IsMatch(strong))strongFalse++;
                    string absent=Identity.Resolve(strongQuery,JsonSerializer.SerializeToElement(recordings.Where(x=>x.Id!=q.Id).Select(x=>Candidate(x,true)).ToArray()));
                    if(IsMatch(absent))negativeFalse++;
                    // Metadata-only closed-set: all real competing recordings are supplied,
                    // including the actual recording, with a matching release occurrence.
                    var weakQuery=JsonSerializer.SerializeToElement(new{title=q.Title,artist=q.Artist,durationMs=q.Duration,album=q.Albums[0],disambiguation=q.Disambiguation});
                    string weak=Identity.Resolve(weakQuery,JsonSerializer.SerializeToElement(recordings.Select(x=>Candidate(x,false)).ToArray()));
                    if(weak==q.Id)metadataAccepted++;else if(IsMatch(weak))metadataFalse++;else metadataUnknown++;
                    details.WriteLine(JsonSerializer.Serialize(new{family=family.GetProperty("query").GetString(),expected=q.Id,query=q,strong,absent,metadata=weak}));
                }
            }
            log.WriteLine($"Actual unique catalog recording cases={total}; selected families={families}; cross-release positives={crossRelease}; explicit version/disambiguation cases={versioned}");
            log.WriteLine($"Strong identifier accepted={strongAccepted}/{total}; wrong={strongFalse}; absent-target wrong={negativeFalse}");
            log.WriteLine($"Metadata-only closed-set accepted={metadataAccepted}/{total}; wrong={metadataFalse}; unknown/ambiguous={metadataUnknown}");
            log.WriteLine("Ground truth is MusicBrainz recording MBID and catalog metadata, not acoustic equality. Selected multilingual song families, all valid release-bearing records included. No lyrics or audio queried. Coverage includes rejected/ambiguous cases.");
            bool ok=total>=100&&strongFalse==0&&negativeFalse==0&&metadataFalse==0&&families>=5&&versioned>0;
            log.WriteLine("RESULT="+(ok?"PASS":"FAIL"));return ok?0:1;
        }catch(Exception e){log.WriteLine("FAIL "+e.GetType().Name+": "+e.Message);return 1;}
    }
    private static bool IsMatch(string value)=>value is not ("UNKNOWN" or "REVIEW" or "AMBIGUOUS");
}
