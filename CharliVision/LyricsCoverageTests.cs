using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CharliVision;

public static class LyricsCoverageTests
{
	private sealed record Case(string Category, string Title, string Artist, string Album, double Seconds);

	private static readonly Case[] Songs = new Case[14]
	{
		new Case("International", "Yellow", "Coldplay", "Parachutes", 0.0),
		new Case("Deutsch", "Du hast", "Rammstein", "Sehnsucht", 0.0),
		new Case("Englisch", "Someone Like You", "Adele", "21", 0.0),
		new Case("Rap", "Lose Yourself", "Eminem", "8 Mile", 0.0),
		new Case("Unbekannter", "Wicked Game", "Chris Isaak", "Heart Shaped World", 0.0),
		new Case("Live", "Hotel California (Live)", "Eagles", "Hell Freezes Over", 0.0),
		new Case("Remix", "Summertime Sadness (Cedric Gervais Remix)", "Lana Del Rey", "", 0.0),
		new Case("Worttest", "I Want to Live", "Borislav Slavov", "Baldur's Gate 3 (Original Game Soundtrack)", 233.0),
		new Case("Zeilentest", "Take On Me", "a-ha", "Hunting High and Low", 0.0),
		new Case("Plain-only Kandidat", "Hello There", "The Freshmen", "", 229.0),
		new Case("Abweichende Laufzeit", "November", "JM7", "", 190.0),
		new Case("Ohne Treffer", "Definitely nonexistent original x8931", "No Such Artist x8931", "", 0.0),
		new Case("Mehrere Versionen", "Yellow", "Coldplay", "Parachutes", 0.0),
		new Case("Wiederholung", "Yellow", "Coldplay", "Parachutes", 0.0)
	};

	public static bool Run()
	{
		List<string> rows = new List<string>
		{
			"CHARLI VISION LYRICS COVERAGE: one-time provider smoke test " + DateTimeOffset.Now.ToString("u"),
			"Anzahl=14, Metadaten-Testauswahl; keine Songtexte protokolliert.",
			"Quellen benötigen Netzwerk und können Limits setzen.",
			"Kategorie | Quelle | Qualität | Treffer | Cache | Requests | ms | Status"
		};
		int word = 0;
		int line = 0;
		int plain = 0;
		int miss = 0;
		int cached = 0;
		try
		{
			Task.Run(async () =>
			{
				using LyricsService service = new LyricsService();
				for (int i = 0; i < Songs.Length; i++)
				{
					Case song = Songs[i];
					using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(12L));
					Stopwatch timer = Stopwatch.StartNew();
					try
					{
						TimeSpan? duration = ((song.Seconds > 1.0) ? new TimeSpan?(TimeSpan.FromSeconds(song.Seconds)) : ((TimeSpan?)null));
						LyricResult lyricResult = await service.GetAsync(song.Title, song.Artist, song.Album, duration, cts.Token);
						bool value = lyricResult.Quality != "Keine";
						if (lyricResult.Quality == "Word")
						{
							word++;
						}
						else if (lyricResult.Quality == "Line")
						{
							line++;
						}
						else if (lyricResult.Quality == "Plain")
						{
							plain++;
						}
						else
						{
							miss++;
						}
						if (service.LastCacheHit)
						{
							cached++;
						}
						rows.Add($"{song.Category} | {lyricResult.Source} | {lyricResult.Quality} | {value} | {service.LastCacheHit} | {((!service.LastCacheHit) ? service.LastProviderAttempts : 0)} | {timer.ElapsedMilliseconds} | {lyricResult.Status}");
					}
					catch (OperationCanceledException)
					{
						miss++;
						rows.Add($"{song.Category} | Timeout | Keine | False | False | - | {timer.ElapsedMilliseconds} | Zeitlimit");
					}
					catch (Exception ex3)
					{
						miss++;
						rows.Add($"{song.Category} | Fehler | Keine | False | False | - | {timer.ElapsedMilliseconds} | {ex3.GetType().Name}");
					}
					if (i < Songs.Length - 1)
					{
						await Task.Delay(220);
					}
				}
			}).GetAwaiter().GetResult();
		}
		catch (Exception ex)
		{
			rows.Add("Benchmark fatal: " + ex.GetType().Name);
		}
		rows.Add($"SUMMARY Word={word}; Line={line}; Plain={plain}; None={miss}; CacheHits={cached}; Cases={Songs.Length}");
		try
		{
			Directory.CreateDirectory(SettingsStore.DirectoryPath);
			File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "lyrics-coverage-test.txt"), rows);
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return false;
		}
		return word + line + plain + miss == Songs.Length;
	}
}
