using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace CharliVision;

internal static class OmniResolver
{
    internal sealed record Options(string[] Roots,bool Refresh,bool Alignment,bool Transcription,string Language,GenesisOptions Genesis);
    internal static async Task<LyricResult?> UpgradeAsync(TrackState track,LyricResult current,Options options,IProgress<string>? progress,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(OmniQuality.Rank(current)>=5||current.Status=="Instrumentaltitel"||track.Duration is not TimeSpan duration||options.Roots.Length==0)return null;
        if(options.Genesis.Profile=="Gaming"||options.Genesis.GamingProtection&&DisplayProbe.FullscreenForeground())return null;
        options=options with {Genesis=options.Genesis.Resolve()}; var index=OmniMusicIndex.Read();
        var match=OmniMusicIndex.Match(index.Files.Where(e=>OmniMusicIndex.Authorized(e.Path,options.Roots)),track);
        if(match==null && options.Refresh && OmniMusicIndex.NeedsRefresh)
        {
            progress?.Report("Aktualisiere freigegebene Musikordner");
            index=await OmniMusicIndex.RefreshAsync(options.Roots,token);
            match=OmniMusicIndex.Match(index.Files,track);
        }
        if(match==null){progress?.Report("Keine eindeutig passende autorisierte Audiodatei");return null;}
        if(!await OmniMusicIndex.VerifyAsync(match,options.Roots,token)){progress?.Report("Audiodatei verändert oder nicht autorisiert");return null;}
        token.ThrowIfCancellationRequested();
        var watch=Stopwatch.StartNew();
        string? ownLyrics=null;
        if(options.Alignment && options.Language is "en" or "de" or "fr" or "es" or "it")
        {
            ownLyrics=new[]{Path.ChangeExtension(match.Path,".txt"),Path.ChangeExtension(match.Path,".lrc")}
                .FirstOrDefault(f=>OmniMusicIndex.Authorized(f,options.Roots)&&new FileInfo(f).Length is >0 and <=262144);
        }
        LocalAlignmentService.Preview? preview=null;
        if(ownLyrics!=null)
        {
            try
            {
                progress?.Report("Synchronisiere autorisierten lokalen Begleittext");
                preview=await GenesisJobs.Run(options.Genesis,ct=>LocalAlignmentService.AlignAsync(match.Path,ownLyrics,options.Language,progress,ct),token);
                var draft=OmniQuality.Draft(preview,duration);
                if(draft!=null&&OmniQuality.Prefer(current,draft)&&await OmniMusicIndex.VerifyAsync(match,options.Roots,token))
                {progress?.Report($"Forced Alignment · {watch.Elapsed.TotalSeconds:F1}s · ungeprüft");return draft;}
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex){SettingsStore.Log(ex);progress?.Report("Lokale Ausrichtung fehlgeschlagen");}
        }
        // Do not replace trusted line/word synced lyrics or send provider text to AI.
        if(!options.Transcription||OmniQuality.Rank(current)>=3)return null;
        progress?.Report("Lokale KI-Transkription");
        preview=await GenesisTranscription.RunAsync(match.Path,options.Language,progress,token,options.Genesis);
        var result=OmniQuality.Draft(preview,duration);
        if(result!=null&&OmniQuality.Prefer(current,result)&&await OmniMusicIndex.VerifyAsync(match,options.Roots,token))
        {progress?.Report($"KI-Entwurf · {watch.Elapsed.TotalSeconds:F1}s · ungeprüft");return result;}
        progress?.Report("KI-Ergebnis hat die Qualitätsprüfung nicht bestanden");
        return null;
    }
}
