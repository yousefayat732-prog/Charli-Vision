using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace CharliVision;
internal static class OmniCoverage50
{
    private static readonly (string Title,string Artist,string Album)[] Songs={
        ("Yellow","Coldplay","Parachutes"),
        ("Du hast","Rammstein","Sehnsucht"),
        ("Someone Like You","Adele","21"),
        ("Lose Yourself","Eminem","8 Mile"),
        ("Wicked Game","Chris Isaak","Heart Shaped World"),
        ("Hotel California (Live)","Eagles","Hell Freezes Over"),
        ("Summertime Sadness (Cedric Gervais Remix)","Lana Del Rey",""),
        ("I Want to Live","Borislav Slavov","Baldur's Gate 3 (Original Game Soundtrack)"),
        ("Take On Me","a-ha","Hunting High and Low"),
        ("Hello There","The Freshmen",""),
        ("Bohemian Rhapsody","Queen","A Night at the Opera"),
        ("Imagine","John Lennon","Imagine"),
        ("Billie Jean","Michael Jackson","Thriller"),
        ("Smooth Criminal","Michael Jackson","Bad"),
        ("Rolling in the Deep","Adele","21"),
        ("Halo","Beyoncé","I Am... Sasha Fierce"),
        ("Blinding Lights","The Weeknd","After Hours"),
        ("Shape of You","Ed Sheeran","÷"),
        ("Photograph","Ed Sheeran","x"),
        ("Counting Stars","OneRepublic","Native"),
        ("Viva la Vida","Coldplay","Viva la Vida or Death and All His Friends"),
        ("Numb","Linkin Park","Meteora"),
        ("In the End","Linkin Park","Hybrid Theory"),
        ("Smells Like Teen Spirit","Nirvana","Nevermind"),
        ("Wonderwall","Oasis","(What's the Story) Morning Glory?"),
        ("Don't Look Back in Anger","Oasis","(What's the Story) Morning Glory?"),
        ("Creep","Radiohead","Pablo Honey"),
        ("Karma Police","Radiohead","OK Computer"),
        ("Stairway to Heaven","Led Zeppelin","Led Zeppelin IV"),
        ("Dream On","Aerosmith","Aerosmith"),
        ("Africa","Toto","Toto IV"),
        ("September","Earth, Wind & Fire","The Best of Earth, Wind & Fire, Vol. 1"),
        ("Dancing Queen","ABBA","Arrival"),
        ("The Winner Takes It All","ABBA","Super Trouper"),
        ("Like a Prayer","Madonna","Like a Prayer"),
        ("Purple Rain","Prince","Purple Rain"),
        ("Hallelujah","Jeff Buckley","Grace"),
        ("Fast Car","Tracy Chapman","Tracy Chapman"),
        ("Über sieben Brücken musst du gehn","Karat",""),
        ("99 Luftballons","Nena","Nena"),
        ("Mensch","Herbert Grönemeyer","Mensch"),
        ("Major Tom (völlig losgelöst)","Peter Schilling","Fehler im System"),
        ("Alors on danse","Stromae","Cheese"),
        ("Papaoutai","Stromae","Racine carrée"),
        ("Dernière danse","Indila","Mini World"),
        ("Despacito","Luis Fonsi",""),
        ("Bamboléo","Gipsy Kings","Gipsy Kings"),
        ("Volare","Domenico Modugno",""),
        ("Azzurro","Adriano Celentano",""),
        ("Nessun dorma","Luciano Pavarotti",""),
    };
    internal static async Task<bool> RunAsync()
    {
        string report=Path.Combine(SettingsStore.DirectoryPath,"omni-coverage50.txt");
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        using var writer=new StreamWriter(report,false){AutoFlush=true};
        writer.WriteLine("50 real track metadata lookups; no audio processing or lyrics written. Missing results do not count as coverage.");
        using var service=new LyricsService();
        int word=0,line=0,plain=0,none=0,errors=0;
        foreach(var s in Songs)
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var watch=Stopwatch.StartNew();
            try
            {
                var r=await service.GetAsync(s.Title,s.Artist,s.Album,null,timeout.Token);
                switch(r.Quality){case "Word":word++;break;case "Line":line++;break;case "Plain":plain++;break;default:none++;break;}
                writer.WriteLine($"{s.Artist} | {s.Title} | {r.Quality} | {r.Source} | {watch.ElapsedMilliseconds}ms | cache={service.LastCacheHit}");
            }
            catch(OperationCanceledException){errors++;writer.WriteLine($"{s.Artist} | {s.Title} | timeout");}
            catch(Exception ex){errors++;writer.WriteLine($"{s.Artist} | {s.Title} | {ex.GetType().Name}");}
            // Sequential, throttled. Providers' existing cooldown remains respected.
            await Task.Delay(1200);
        }
        writer.WriteLine($"SUMMARY CASES={Songs.Length}; WORD={word}; LINE={line}; PLAIN={plain}; NONE={none}; ERRORS={errors}");
        return Songs.Length==50&&word+line+plain+none+errors==50;
    }
}
