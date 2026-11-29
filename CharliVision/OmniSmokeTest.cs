using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
namespace CharliVision;
internal static class OmniSmokeTest
{
    internal static async Task<bool> RunAsync(string folder,string report)
    {
        var log=new List<string>();
        void Check(string name,bool pass){log.Add((pass?"PASS: ":"FAIL: ")+name);}
        try
        {
            using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct=cts.Token;
            var index=await OmniMusicIndex.RefreshAsync(new[]{folder},ct);
            Check("real tagged FLAC indexed",index.Files.Length==1 && index.Scanned>=1);
            var entry=index.Files.Single();
            var state=new TrackState("Omni Test Cue","QA Artist","QA Album",true,null,TimeSpan.FromSeconds(entry.Duration));
            Check("exact metadata match",OmniMusicIndex.Match(index.Files,state)!=null);
            Check("different version rejected",OmniMusicIndex.Match(index.Files,state with {Title=state.Title+" (Live)"})==null);
            Check("duration mismatch rejected",OmniMusicIndex.Match(index.Files,state with {Duration=TimeSpan.FromSeconds(entry.Duration+4)})==null);
            Check("missing album rejected",OmniMusicIndex.Match(index.Files,state with {Album=""})==null);
            Check("different file same metadata rejected",OmniMusicIndex.Match(new[]{entry,entry with {Sha256=new string('A',64)}},state)==null);
            Check("authorized and SHA256 verified",await OmniMusicIndex.VerifyAsync(entry,new[]{folder},ct));
            Check("unauthorized root rejected",!await OmniMusicIndex.VerifyAsync(entry,Array.Empty<string>(),ct));
            Check("tampered fingerprint rejected",!await OmniMusicIndex.VerifyAsync(entry with {Sha256=new string('0',64)},new[]{folder},ct));
            var again=await OmniMusicIndex.RefreshAsync(new[]{folder},ct);
            Check("incremental index persisted",again.Files.Single()==entry && OmniMusicIndex.Read().Files.Single()==entry);
            var options=new OmniResolver.Options(new[]{folder},false,false,true,"en",new GenesisOptions(GamingProtection:false,Separation:"off"));
            var none=LyricResult.Unavailable("QA");
            var result=await OmniResolver.UpgradeAsync(state,none,options,null,ct);
            Check("real resolver to local AI and timed draft",result is not null && result.Synchronized && result.Source=="OMNISYNC KI-Transkription" && OmniQuality.Valid(result.Lines,state.Duration!.Value));
            var existing=new LyricResult(Array.Empty<LyricLine>(),"verified",true,"Eigene Datei","Word");
            Check("user lyrics protected",!OmniQuality.Prefer(existing,result??none));
            Check("verified result prevents AI",await OmniResolver.UpgradeAsync(state,existing,options,null,ct)==null);
            Check("gaming profile prevents AI",await OmniResolver.UpgradeAsync(state,none,options with {Genesis=options.Genesis with {Profile="Gaming"}},null,ct)==null);
            Check("instrumental avoids AI",await OmniResolver.UpgradeAsync(state,LyricResult.Unavailable("Instrumentaltitel"),options,null,ct)==null);
            Check("no roots prevents AI",await OmniResolver.UpgradeAsync(state,none,options with {Roots=Array.Empty<string>()},null,ct)==null);
            using var stopped=new CancellationTokenSource();stopped.Cancel();
            try{await OmniResolver.UpgradeAsync(state,none,options,null,stopped.Token);Check("cancel respected",false);}
            catch(OperationCanceledException){Check("cancel respected",true);}
            var malformed=new[]{new LyricLine(TimeSpan.Zero,"a",new[]{new LyricWord(TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(1),"a")})};
            Check("invalid timestamps rejected",!OmniQuality.Valid(malformed,state.Duration!.Value));
            Check("normal line sync outranks transcript",!OmniQuality.Prefer(new LyricResult(Array.Empty<LyricLine>(),"",true,"LRCLIB","Line"),result??none));
            var aligned=await OmniResolver.UpgradeAsync(state,none,options with {Alignment=true,Transcription=false},null,ct);
            Check("real automatic forced alignment with authorized sidecar",aligned!=null && aligned.Source=="OMNISYNC Forced Alignment" && OmniQuality.Valid(aligned.Lines,state.Duration!.Value));
            Check("valid alignment upgrades ordinary line sync",aligned!=null && OmniQuality.Prefer(new LyricResult(Array.Empty<LyricLine>(),"",true,"LRCLIB","Line"),aligned));
            var automatic=new GenesisOptions(Profile:"Automatic").Resolve();
            Check("automatic profile resolves to supported worker profile",automatic.Profile is "Eco" or "Balanced" && automatic.Threads>=1 && automatic.Threads<=4);
            Check("automatic preference survives normalization",GenesisOptions.From(new AppSettings{GenesisProfile="Automatic"}).Profile=="Automatic");
            var mixed=Enumerable.Range(0,50).Select(i=>entry with {Title="Track "+i,Album="Album "+i,Sha256=i.ToString("X64")}).ToArray();
            Check("50 synthetic metadata identity cases",mixed.Select((e,i)=>OmniMusicIndex.Match(mixed,state with {Title=e.Title,Album=e.Album})==e).All(x=>x));
            Check("50 synthetic wrong-version cases",mixed.All(e=>OmniMusicIndex.Match(mixed,state with {Title=e.Title+" (Remix)",Album=e.Album})==null));
            string temp=Path.Combine(Path.GetTempPath(),"omni-cache-qa-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string stale=Path.Combine(temp,new string('A',64)+".json");
                string fresh=Path.Combine(temp,new string('B',64)+".json");
                string user=Path.Combine(temp,"own-lyrics.json");
                File.WriteAllText(stale,"{}");File.WriteAllText(fresh,"{}");File.WriteAllText(user,"{}");
                File.SetLastWriteTimeUtc(stale,DateTime.UtcNow.AddDays(-31));
                OmniDraftCache.Trim(temp);
                Check("expired AI draft removed",!File.Exists(stale)&&File.Exists(fresh));
                Check("cache cleanup never removes unrelated files",File.Exists(user));
                string staged=Path.Combine(temp,"candidate.json"), config=Path.Combine(temp,"engine.json");
                if(!LocalAlignmentService.TryGetConfig(out var cfg)||cfg==null)throw new InvalidOperationException("No engine");
                File.WriteAllText(config,"old");File.WriteAllText(staged,System.Text.Json.JsonSerializer.Serialize(new{python=cfg.Python,worker=cfg.Worker,cache=cfg.Cache}));
                GenesisRuntimeInstaller.ActivateConfig(staged,config);
                Check("runtime activation retains previous config",File.Exists(config)&&!File.Exists(staged)&&Directory.GetFiles(temp,"engine.json.rollback-*").Any(f=>File.ReadAllText(f)=="old"));
                string backupRoot=Path.Combine(temp,"backup-source"),targetRoot=Path.Combine(temp,"restore-target");
                Directory.CreateDirectory(backupRoot);Directory.CreateDirectory(targetRoot);
                SettingsStore.SaveTo(Path.Combine(backupRoot,"settings.json"),new AppSettings{OmniAutomaticAi=true,OmniMusicFolders=new(){folder},GenesisProfile="Eco"});
                File.WriteAllText(Path.Combine(backupRoot,"alignment-engine.json"),"untrusted");
                SettingsStore.SaveTo(Path.Combine(targetRoot,"settings.json"),new AppSettings{GenesisProfile="Balanced"});
                File.WriteAllText(Path.Combine(targetRoot,"alignment-engine.json"),"original");
                string backup=VisionDataBackup.Create(backupRoot);
                OmniRestore.Stage(backup,targetRoot);
                string? rollback=OmniRestore.ApplyPending(targetRoot);
                var restored=SettingsStore.LoadFrom(Path.Combine(targetRoot,"settings.json"));
                Check("active restore applies backed up settings",restored.GenesisProfile=="Eco" && rollback!=null && File.Exists(rollback));
                Check("restoration preserves runtime and revokes automatic audio permissions",!restored.OmniAutomaticAi && restored.OmniMusicFolders.Count==0 && File.ReadAllText(Path.Combine(targetRoot,"alignment-engine.json"))=="original");
                Check("restore transaction consumed once",OmniRestore.ApplyPending(targetRoot)==null);
            }
            finally{Directory.Delete(temp,true);}
        }
        catch(Exception ex){log.Add("FAIL: "+ex.GetType().Name+" "+ex.Message);}
        File.WriteAllLines(report,log);
        return log.Count>=31 && !log.Any(s=>s.StartsWith("FAIL:"));
    }
}
