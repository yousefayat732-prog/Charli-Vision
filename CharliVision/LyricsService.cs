using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CharliVision;

public sealed class LyricsService : IDisposable
{
	private sealed record CacheEntry(LyricResult Value, DateTimeOffset Expires);

	private sealed class ProviderCooldownException : Exception
	{
	}

	private readonly HttpClient _http;

	private readonly SemaphoreSlim _requests = new SemaphoreSlim(1, 1);

	private readonly object _lock = new object();

	private readonly Dictionary<string, CacheEntry> _cache = new Dictionary<string, CacheEntry>();

	private readonly Queue<string> _order = new Queue<string>();

	private readonly Dictionary<string, IReadOnlyList<LyricAlternative>> _choices = new Dictionary<string, IReadOnlyList<LyricAlternative>>();

	private readonly HashSet<string> _alreadySearched = new HashSet<string>();

	private readonly HashSet<string> _wordUpgradeSearched = new HashSet<string>();

	private DateTimeOffset _lrclibRetryAfter;

	private DateTimeOffset _ovhRetryAfter;

	private DateTimeOffset _betterLyricsRetryAfter;
    private volatile bool _enableLrclib=true,_enableBetter=true,_enableOvh=true,_extraWords;
    internal void ConfigureOmni(AppSettings s)
    {
        _enableLrclib=s.OmniLrclib;_enableBetter=s.OmniBetter;_enableOvh=s.OmniOvh;
        _extraWords=s.OmniEnabled&&s.OmniOnlineWordUpgrade;
    }

	private readonly LyricsLibrary _library;

	private readonly PersistentLyricsCache? _diskCache;

	private static readonly Regex Stamp = new Regex("\\[(\\d{1,3}):(\\d{2})(?:[\\.,](\\d{1,3}))?\\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex EnhancedStamp = new Regex("<(\\d{1,3}):(\\d{2})(?:[\\.,](\\d{1,3}))?>", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex StripPunctuation = new Regex("[^\\p{L}\\p{N}]", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex Version = new Regex("\\b(live|remix|acoustic|instrumental|radio[ -]?edit|extended|sped[ -]?up|slowed|nightcore|demo|karaoke|remaster(?:ed)?|re[ -]?recorded|clean|explicit|mono|stereo|cover[ -]?version|edit[ -]?version)\\b", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex Features = new Regex("\\s*[\\[(]?(?:feat\\.?|ft\\.?|featuring)\\s+[^\\]\\)]*[\\])]?", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

	public LyricsLibrary Library => _library;

	public double LastLookupMs { get; private set; }

	public double LastUpgradeMs { get; private set; }

	public bool LastCacheHit { get; private set; }

	public string LastSource { get; private set; } = "Keine";

	public string LastQuality { get; private set; } = "Keine";

	public string LastSearchStatus { get; private set; } = "Noch keine Suche";

	public DateTimeOffset LastSearchAt { get; private set; } = DateTimeOffset.MinValue;

	public int LastProviderAttempts { get; private set; }

	public LyricsService(HttpMessageHandler? transport = null, LyricsLibrary? library = null)
		: this(transport, library, null)
	{
	}

	internal LyricsService(HttpMessageHandler? transport, LyricsLibrary? library, PersistentLyricsCache? diskCache)
	{
		_library = library ?? new LyricsLibrary();
		_diskCache = diskCache ?? ((transport == null && library == null) ? new PersistentLyricsCache(Path.Combine(SettingsStore.DirectoryPath, "LyricsCacheV10")) : null);
		_http = ((transport == null) ? new HttpClient() : new HttpClient(transport));
		_http.Timeout = TimeSpan.FromSeconds(8L);
		_http.DefaultRequestHeaders.UserAgent.ParseAdd("CharliVision/1.5");
		_http.DefaultRequestHeaders.TryAddWithoutValidation("Lrclib-Client", "CharliVision/1.5 (free native Windows desktop overlay)");
		_http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
	}

	public static string SongKey(string title, string artist, string album, TimeSpan? duration)
	{
		return LyricsSyncSettings.SongKey(title, artist, album, duration);
	}

	public IReadOnlyList<LyricAlternative> Alternatives(string songKey)
	{
		lock (_lock)
		{
			IReadOnlyList<LyricAlternative> result;
			if (!_choices.TryGetValue(songKey, out IReadOnlyList<LyricAlternative>? value))
			{
				IReadOnlyList<LyricAlternative> readOnlyList = Array.Empty<LyricAlternative>();
				result = readOnlyList;
			}
			else
			{
				result = value;
			}
			return result;
		}
	}

	internal void ConfigureDiskCache(int megabytes, int days) => _diskCache?.Configure(megabytes, days);

    public void Invalidate(string songKey)
	{
		lock (_lock)
		{
			_cache.Remove(songKey);
			_alreadySearched.Remove(songKey);
			_wordUpgradeSearched.Remove(songKey);
		}
	}

	private void Remember(string key, LyricResult result)
	{
		TimeSpan timeSpan;
		if (result.Synchronized || result.Quality == "Plain")
		{
			timeSpan = TimeSpan.FromHours(6);
		}
		else
		{
			timeSpan = ((result.Status.Contains("nicht erreichbar", StringComparison.OrdinalIgnoreCase) || result.Status.Contains("Rate", StringComparison.OrdinalIgnoreCase)) ? TimeSpan.FromSeconds(45L) : TimeSpan.FromMinutes(7L));
		}
		lock (_lock)
		{
			if (!_cache.ContainsKey(key))
			{
				_order.Enqueue(key);
			}
			_cache[key] = new CacheEntry(result, DateTimeOffset.UtcNow + timeSpan);
			while (_cache.Count > 40 && _order.Count > 0)
			{
				_cache.Remove(_order.Dequeue());
			}
		}
		_diskCache?.Write(key, result);
	}

	private void RememberChoices(string key, IReadOnlyList<LyricAlternative> candidates)
	{
		lock (_lock)
		{
			if (_choices.Count >= 40 && !_choices.ContainsKey(key))
			{
				_choices.Remove(_choices.Keys.First());
			}
			_choices[key] = candidates;
		}
	}

	private void MarkSearched(string key)
	{
		lock (_lock)
		{
			if (_alreadySearched.Count >= 45)
			{
				_alreadySearched.Clear();
			}
			_alreadySearched.Add(key);
		}
	}

	private void SetStatus(LyricResult result)
	{
		LastSource = result.Source;
		LastQuality = result.Quality;
		LastSearchStatus = ((result.Status.Length == 0) ? "Gefunden" : result.Status);
	}

	public async Task<LyricResult> GetAsync(string title, string artist, string album, TimeSpan? duration, CancellationToken token, bool force = false)
	{
		if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist) || title.Equals("CHARLI VISION", StringComparison.OrdinalIgnoreCase))
		{
			return LyricResult.Unavailable("Spotify-Titel fehlt");
		}
		string key = SongKey(title, artist, album, duration);
		string? importWords = _library.GetImportWords(key);
		if (!string.IsNullOrWhiteSpace(importWords))
		{
			IReadOnlyList<LyricLine> readOnlyList = WordLyricsParser.ParseLyricsfile(importWords);
			if (readOnlyList.Count > 0 && readOnlyList.Any((LyricLine l) =>
			{
				IReadOnlyList<LyricWord>? words = l.Words;
				return words != null && words.Count > 0;
			}))
			{
				LyricResult lyricResult = new LyricResult(readOnlyList, "Lokal gespeicherte Wortzeitstempel; nicht unabhängig verifiziert", Synchronized: true, "Lokale Audioausrichtung", "Word");
				SetStatus(lyricResult);
				LastCacheHit = true;
				LastLookupMs = 0.0;
				return lyricResult;
			}
		}
		string? import = _library.GetImport(key);
		if (!string.IsNullOrWhiteSpace(import))
		{
			IReadOnlyList<LyricLine> readOnlyList2 = ParseLrc(import);
			LyricResult lyricResult2 = ((readOnlyList2.Count > 0) ? new LyricResult(readOnlyList2, "Lokale LRC-Datei", Synchronized: true, "Eigene Datei", readOnlyList2.Any((LyricLine x) =>
			{
				IReadOnlyList<LyricWord>? words = x.Words;
				return words != null && words.Count > 0;
			}) ? "Word" : "Line") : new LyricResult(Array.Empty<LyricLine>(), "Lokaler Lesetext", Synchronized: false, "Eigene Datei", "Plain", import));
			SetStatus(lyricResult2);
			LastCacheHit = true;
			LastLookupMs = 0.0;
			return lyricResult2;
		}
		if (!force)
		{
			lock (_lock)
			{
				if (_cache.TryGetValue(key, out CacheEntry? value) && value.Expires > DateTimeOffset.UtcNow)
				{
					LastCacheHit = true;
					LastLookupMs = 0.0;
					SetStatus(value.Value);
					return value.Value;
				}
			}
		}
		LyricResult? persisted = _diskCache?.Read(key);
		if (!force && persisted is not null)
		{
			LastCacheHit = true;
			LastLookupMs = 0.0;
			LastProviderAttempts = 0;
			SetStatus(persisted);
			return persisted;
		}
		LastCacheHit = false;
		Stopwatch watch = Stopwatch.StartNew();
		await _requests.WaitAsync(token);
		try
		{
			token.ThrowIfCancellationRequested();
			if (!force)
			{
				lock (_lock)
				{
					if (_cache.TryGetValue(key, out CacheEntry? value2) && value2.Expires > DateTimeOffset.UtcNow)
					{
						LastCacheHit = true;
						LastLookupMs = 0.0;
						SetStatus(value2.Value);
						return value2.Value;
					}
				}
			}
			LastProviderAttempts = 0;
			LastSearchAt = DateTimeOffset.UtcNow;
			LyricResult lyricResult3 = await SearchAsync(title, artist, album, duration, key, token);
			token.ThrowIfCancellationRequested();
			LastLookupMs = watch.Elapsed.TotalMilliseconds;
			lock (_lock)
			{
				if (_cache.TryGetValue(key, out CacheEntry? previous) && previous.Expires > DateTimeOffset.UtcNow &&
					(persisted is null || QualityScore(previous.Value.Quality) > QualityScore(persisted.Quality)))
				{
					persisted = previous.Value;
				}
			}
			if (persisted is not null && QualityScore(persisted.Quality) > QualityScore(lyricResult3.Quality))
			{
				LastCacheHit = true;
				SetStatus(persisted);
				return persisted;
			}
			Remember(key, lyricResult3);
			SetStatus(lyricResult3);
			return lyricResult3;
		}
		finally
		{
			_requests.Release();
		}
	}

	private async Task<LyricResult> SearchAsync(string title, string artist, string album, TimeSpan? duration, string key, CancellationToken token)
	{
		LyricResult? best = null;
		bool lrclibError = false;
		bool providerError = (_enableBetter && BetterEligible(title, duration) && DateTimeOffset.UtcNow < _betterLyricsRetryAfter) ||
			(_enableOvh && VersionKey(title).Length == 0 && DateTimeOffset.UtcNow < _ovhRetryAfter);
		if (_enableLrclib && DateTimeOffset.UtcNow >= _lrclibRetryAfter)
		{
			int num = _library.SelectedId(key);
			if (num > 0)
			{
				try
				{
					LastProviderAttempts++;
					using JsonDocument? jsonDocument = await FetchJson("https://lrclib.net/api/get/" + num, "LRCLIB", token);
					if (jsonDocument == null)
					{
						_library.RemoveSelection(key);
					}
					else if (MetadataMatches(jsonDocument.RootElement, title, artist, album, duration))
					{
						best = Decode(jsonDocument.RootElement, "LRCLIB (gewählt)");
						if (best.Synchronized)
						{
							return best;
						}
					}
					else
					{
						_library.RemoveSelection(key);
					}
				}
				catch (OperationCanceledException) when (token.IsCancellationRequested)
				{
					throw;
				}
				catch (ProviderCooldownException)
				{
					lrclibError = true;
				}
				catch (HttpRequestException)
				{
					lrclibError = true;
				}
				catch (Exception)
				{
					lrclibError = true;
				}
			}
			if (_enableLrclib && DateTimeOffset.UtcNow >= _lrclibRetryAfter)
			{
				try
				{
					string text = "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(artist);
					if (!string.IsNullOrWhiteSpace(album))
					{
						text = text + "&album_name=" + Uri.EscapeDataString(album);
					}
					if (duration.HasValue)
					{
						double totalSeconds = duration.GetValueOrDefault().TotalSeconds;
						if (totalSeconds > 1.0 && totalSeconds < 3600.0)
						{
							text = text + "&duration=" + Math.Round(duration.Value.TotalSeconds).ToString(CultureInfo.InvariantCulture);
						}
					}
					LastProviderAttempts++;
					using JsonDocument? document = await FetchJson(text, "LRCLIB", token);
					if (document != null && MetadataMatches(document.RootElement, title, artist, album, duration))
					{
						best = Decode(document.RootElement, "LRCLIB");
						if (best.Status == "Instrumentaltitel")
						{
							return best;
						}
						if (best.Quality == "Word")
						{
							return best;
						}
						if (best.Synchronized)
						{
							return best;
						}
					}
					string url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(PrimaryArtist(artist));
					LastProviderAttempts++;
					using JsonDocument? jsonDocument2 = await FetchJson(url, "LRCLIB", token);
					MarkSearched(key);
					if (jsonDocument2 != null && jsonDocument2.RootElement.ValueKind == JsonValueKind.Array)
					{
						IReadOnlyList<LyricAlternative> readOnlyList = RankAlternatives(jsonDocument2.RootElement, title, artist, album, duration);
						RememberChoices(key, readOnlyList);

                        LyricAlternative[] array = (from x in readOnlyList
							orderby QualityScore(x.Quality) descending, x.Score descending
							select x).ToArray();
						foreach (LyricAlternative lyricAlternative in array)
						{
							if (QualityScore(lyricAlternative.Quality) <= QualityScore(best?.Quality ?? "Keine"))
							{
								break;
							}
							foreach (JsonElement item in jsonDocument2.RootElement.EnumerateArray())
							{
								if (GetInt(item, "id") == lyricAlternative.Id)
								{
									LyricResult lyricResult = Decode(item, "LRCLIB");
									if (QualityScore(lyricResult.Quality) > QualityScore(best?.Quality ?? "Keine"))
									{
										best = lyricResult;
									}
									break;
								}
							}
							if (best?.Quality == "Word")
							{
								break;
							}
						}
					}
					if (best?.Synchronized ?? false)
					{
						return best;
					}
				}
				catch (OperationCanceledException) when (token.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception ex6)
				{
					lrclibError = true;
					if (!(ex6 is ProviderCooldownException))
					{
						_lrclibRetryAfter = DateTimeOffset.UtcNow.AddSeconds(25.0);
					}
				}
			}
		}
		else
		{
			lrclibError = _enableLrclib;
		}
		LyricResult? lyricResult2 = best;
		if (_enableLrclib && (lyricResult2 is null || !lyricResult2.Synchronized) && DateTimeOffset.UtcNow >= _lrclibRetryAfter)
		{
			try
			{
				LyricResult? lyricResult3 = await SearchBroadLrclibAsync(title, artist, album, duration, key, token, best?.Quality ?? "Keine");
				if (lyricResult3 is not null)
				{
					best = lyricResult3;
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				throw;
			}
			catch (ProviderCooldownException)
			{
				lrclibError = true;
			}
			catch (HttpRequestException)
			{
				lrclibError = true;
			}
			catch (Exception exception)
			{
				lrclibError = true;
				SettingsStore.Log(exception);
			}
		}
		if (best?.Synchronized ?? false)
		{
			return best;
		}
		if(_enableLrclib && DateTimeOffset.UtcNow>=_lrclibRetryAfter && (best==null||QualityScore(best.Quality)<200))
        {
            string cleanTitle=Features.Replace(title,"").Trim();
            string queryArtist=artist.Trim();
            if(!string.Equals(cleanTitle,title.Trim(),StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(queryArtist,PrimaryArtist(artist),StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string url="https://lrclib.net/api/search?track_name="+Uri.EscapeDataString(cleanTitle)+"&artist_name="+Uri.EscapeDataString(queryArtist);
                    LastProviderAttempts++;
                    using var doc=await FetchJson(url,"LRCLIB",token);
                    if(doc?.RootElement.ValueKind==JsonValueKind.Array)
                    {
                        var alternatives=RankAlternatives(doc.RootElement,title,artist,album,duration);
                        RememberChoices(key,Alternatives(key).Concat(alternatives).DistinctBy(a=>a.Id).OrderByDescending(a=>QualityScore(a.Quality)).ThenByDescending(a=>a.Score).Take(12).ToArray());
                        foreach(var candidate in alternatives)
                        {
                            if(QualityScore(candidate.Quality)<=QualityScore(best?.Quality??"Keine"))break;
                            foreach(var entry in doc.RootElement.EnumerateArray())
                            {
                                if(GetInt(entry,"id")!=candidate.Id)continue;
                                var decoded=Decode(entry,"LRCLIB (alternative Metadaten)");
                                if(QualityScore(decoded.Quality)>QualityScore(best?.Quality??"Keine"))best=decoded;
                                break;
                            }
                            if(best?.Quality=="Word")break;
                        }
                    }
                    if(best?.Synchronized==true)return best;
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
                catch(ProviderCooldownException){lrclibError=true;}
                catch(Exception){lrclibError=true;}
            }
        }
        if (_enableBetter && DateTimeOffset.UtcNow >= _betterLyricsRetryAfter)
		{
			try
			{
				LyricResult? lyricResult4 = await SearchBetterLyricsCacheAsync(title, artist, album, duration, token);
				if (lyricResult4 is not null && lyricResult4.Synchronized)
				{
					return lyricResult4;
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex11)
			{
				providerError = true;
				if (!(ex11 is HttpRequestException) && !(ex11 is ProviderCooldownException))
				{
					SettingsStore.Log(ex11);
				}
				if(ex11 is not ProviderCooldownException)_betterLyricsRetryAfter = DateTimeOffset.UtcNow.AddSeconds(30.0);
			}
		}
		if (best?.Quality == "Plain")
		{
			return best;
		}
		if (_enableOvh && DateTimeOffset.UtcNow >= _ovhRetryAfter && VersionKey(title).Length == 0)
		{
			try
			{
				LastProviderAttempts++;
				string url2 = "https://api.lyrics.ovh/v1/" + Uri.EscapeDataString(PrimaryArtist(artist)) + "/" + Uri.EscapeDataString(title);
				using JsonDocument? jsonDocument3 = await FetchJson(url2, "lyrics.ovh", token);
				string? text2 = ((jsonDocument3 == null) ? null : StringField(jsonDocument3.RootElement, "lyrics"));
				if (!string.IsNullOrWhiteSpace(text2) && text2.Length <= 70000)
				{
					return new LyricResult(Array.Empty<LyricLine>(), "Lesetext ohne verifizierte Version und Zeitmarken", Synchronized: false, "lyrics.ovh", "Plain", text2.Trim());
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex13)
			{
				providerError = true;
				if (!(ex13 is ProviderCooldownException))
				{
					_ovhRetryAfter = DateTimeOffset.UtcNow.AddSeconds(25.0);
				}
			}
		}
		if (best is not null)
		{
			return best;
		}
		if (_enableOvh && DateTimeOffset.UtcNow >= _ovhRetryAfter && VersionKey(title).Length == 0)
		{
			try
			{
				LyricResult? lyricResult5 = await SearchSuggestedPlainAsync(title, artist, duration, token);
				if (lyricResult5 is not null)
				{
					return lyricResult5;
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex15)
			{
				providerError = true;
				if (!(ex15 is ProviderCooldownException))
				{
					_ovhRetryAfter = DateTimeOffset.UtcNow.AddSeconds(25.0);
				}
			}
		}
		return LyricResult.Unavailable(lrclibError || providerError ? "Lyrics-Anbieter derzeit nicht erreichbar / Rate-Limit" : "Kein ausreichend passender Liedtext gefunden");
	}

	private static bool BetterEligible(string title, TimeSpan? duration) =>
		duration.HasValue && duration.Value.TotalSeconds > 10.0 && duration.Value.TotalSeconds < 3600.0 && VersionKey(title).Length == 0;

	private async Task<LyricResult?> SearchBetterLyricsCacheAsync(string title, string artist, string album, TimeSpan? duration, CancellationToken token)
	{
		if (duration.HasValue)
		{
			if (BetterEligible(title, duration))
			{
				string url = "https://api.betterlyrics.org/getLyrics?s=" + Uri.EscapeDataString(title) + "&a=" + Uri.EscapeDataString(PrimaryArtist(artist)) + "&al=" + Uri.EscapeDataString(album ?? "") + "&d=" + Math.Round(duration.Value.TotalSeconds).ToString(CultureInfo.InvariantCulture);
				LastProviderAttempts++;
				using JsonDocument? jsonDocument = await FetchJson(url, "Better Lyrics", token);
				if (jsonDocument == null || jsonDocument.RootElement.ValueKind != JsonValueKind.Object)
				{
					return null;
				}
				double? num = DoubleField(jsonDocument.RootElement, "score");
				if (num.HasValue)
				{
					double valueOrDefault = num.GetValueOrDefault();
					if (valueOrDefault < 0.88)
					{
						return null;
					}
				}
				IReadOnlyList<LyricLine> readOnlyList = BetterLyricsTtml.Parse(StringField(jsonDocument.RootElement, "ttml"), duration);
				if (readOnlyList.Count == 0)
				{
					return null;
				}
				bool flag = readOnlyList.Any((LyricLine x) =>
				{
					IReadOnlyList<LyricWord>? words = x.Words;
					return words != null && words.Count > 0;
				});
				return new LyricResult(readOnlyList, flag ? "Wortzeitstempel vom Anbieter; Songzuordnung nicht unabhängig geprüft" : "Zeilenzeitstempel vom Anbieter; Songzuordnung nicht unabhängig geprüft", Synchronized: true, "Better Lyrics", flag ? "Word" : "Line");
			}
		}
		return null;
	}

	private async Task<LyricResult?> SearchSuggestedPlainAsync(string title, string artist, TimeSpan? duration, CancellationToken token)
	{
		LastProviderAttempts++;
		using JsonDocument? doc = await FetchJson("https://api.lyrics.ovh/suggest/" + Uri.EscapeDataString(title + " " + PrimaryArtist(artist)), "lyrics.ovh", token);
		if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out var value) || value.ValueKind != JsonValueKind.Array)
		{
			return null;
		}
		int attempts = 0;
		foreach (JsonElement item in value.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object)
			{
				continue;
			}
			string text = StringField(item, "title") ?? "";
			if (TitleKey(text) != TitleKey(title) || VersionKey(text) != VersionKey(title) || !item.TryGetProperty("artist", out var value2))
			{
				continue;
			}
			string text2 = StringField(value2, "name") ?? "";
			if (!CompatibleArtists(artist, text2))
			{
				continue;
			}
			if (duration.HasValue && duration.GetValueOrDefault().TotalSeconds > 1.0)
			{
				double? num = DoubleField(item, "duration");
				if (!num.HasValue)
				{
					continue;
				}
				double valueOrDefault = num.GetValueOrDefault();
				if (Math.Abs(valueOrDefault - duration.Value.TotalSeconds) > 4.5)
				{
					continue;
				}
			}
			if (string.Equals(text, title, StringComparison.OrdinalIgnoreCase) && string.Equals(text2, PrimaryArtist(artist), StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			int num2 = attempts + 1;
			attempts = num2;
			if (num2 > 2)
			{
				break;
			}
			LastProviderAttempts++;
			using JsonDocument? jsonDocument = await FetchJson("https://api.lyrics.ovh/v1/" + Uri.EscapeDataString(text2) + "/" + Uri.EscapeDataString(text), "lyrics.ovh", token);
			string? text3 = ((jsonDocument == null) ? null : StringField(jsonDocument.RootElement, "lyrics"));
			if (!string.IsNullOrWhiteSpace(text3) && text3.Length <= 70000)
			{
				return new LyricResult(Array.Empty<LyricLine>(), "Lesetext zur passenden Schreibweise, ohne Zeitmarken; Text nicht unabhängig geprüft", Synchronized: false, "lyrics.ovh (alternative Schreibweise)", "Plain", text3.Trim());
			}
		}
		return null;
	}

	private async Task<LyricResult?> SearchBroadLrclibAsync(string title, string artist, string album, TimeSpan? duration, string key, CancellationToken token, string minimumQuality)
	{
		if (DateTimeOffset.UtcNow < _lrclibRetryAfter)
		{
			return null;
		}
		string stringToEscape = title + " " + PrimaryArtist(artist);
		string url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(stringToEscape);
		LastProviderAttempts++;
		using JsonDocument? jsonDocument = await FetchJson(url, "LRCLIB", token);
		if (jsonDocument == null || jsonDocument.RootElement.ValueKind != JsonValueKind.Array)
		{
			return null;
		}
		IReadOnlyList<LyricAlternative> readOnlyList = RankAlternatives(jsonDocument.RootElement, title, artist, album, duration);
		IReadOnlyList<LyricAlternative> first = Alternatives(key);
		RememberChoices(key, (from x in first.Concat(readOnlyList).DistinctBy((LyricAlternative x) => x.Id)
			orderby QualityScore(x.Quality) descending, x.Score descending
			select x).Take(12).ToArray());
		foreach (LyricAlternative item in readOnlyList)
		{
			if (QualityScore(item.Quality) <= QualityScore(minimumQuality))
			{
				break;
			}
			foreach (JsonElement item2 in jsonDocument.RootElement.EnumerateArray())
			{
				if (GetInt(item2, "id") == item.Id)
				{
					LyricResult lyricResult = Decode(item2, "LRCLIB (erweiterte Suche)");
					if (QualityScore(lyricResult.Quality) > QualityScore(minimumQuality))
					{
						return lyricResult;
					}
					break;
				}
			}
		}
		return null;
    }

    internal static DateTimeOffset RateLimitDeadline(System.Net.Http.Headers.RetryConditionHeaderValue? retryAfter, DateTimeOffset now)
    {
        DateTimeOffset deadline = retryAfter?.Date ?? (now + (retryAfter?.Delta ?? TimeSpan.FromSeconds(60)));
        return deadline > now ? deadline : now.AddSeconds(60);
    }

    private async Task<JsonDocument?> FetchJson(string url, string provider, CancellationToken token)
	{
		if(provider=="LRCLIB"&&!_enableLrclib || provider=="Better Lyrics"&&!_enableBetter || provider=="lyrics.ovh"&&!_enableOvh)
            throw new ProviderCooldownException();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));token=deadline.Token;
        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url);
		using HttpResponseMessage response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}
		// Better Lyrics returns 401 for a cache miss when uncached queries require a key.
		// This is specific to the requested song, not a provider-wide outage.
		if (provider == "Better Lyrics" && response.StatusCode == HttpStatusCode.Unauthorized &&
			response.Headers.TryGetValues("x-auth-mode", out var authModes) && authModes.Any(x => x.Equals("cache", StringComparison.OrdinalIgnoreCase)) &&
			response.Headers.TryGetValues("x-cache-status", out var cacheStates) && cacheStates.Any(x => x.Equals("MISS", StringComparison.OrdinalIgnoreCase)))
			return null;
		if (response.StatusCode == HttpStatusCode.TooManyRequests)
		{
			DateTimeOffset dateTimeOffset = RateLimitDeadline(response.Headers.RetryAfter, DateTimeOffset.UtcNow);
			if (provider == "LRCLIB")
			{
				_lrclibRetryAfter = dateTimeOffset;
			}
			else if (provider == "Better Lyrics")
			{
				_betterLyricsRetryAfter = dateTimeOffset;
			}
			else
			{
				_ovhRetryAfter = dateTimeOffset;
			}
			throw new ProviderCooldownException();
		}
		if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            if (provider == "Better Lyrics") _betterLyricsRetryAfter = DateTimeOffset.UtcNow.AddHours(1);
            else if (provider == "LRCLIB") _lrclibRetryAfter = DateTimeOffset.UtcNow.AddHours(1);
            else if (provider == "lyrics.ovh") _ovhRetryAfter = DateTimeOffset.UtcNow.AddHours(1);
            throw new ProviderCooldownException();
        }
        response.EnsureSuccessStatusCode();
		if (response.Content.Headers.ContentLength > 750000)
		{
			throw new InvalidDataException("Oversized lyrics response");
		}
		string? text = response.Content.Headers.ContentType?.MediaType;
		if (text == null || !text.Contains("json", StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidDataException("Lyrics provider did not return JSON");
		}
		JsonDocument result;
		await using (Stream stream = await response.Content.ReadAsStreamAsync(token))
		{
			using MemoryStream ms = new MemoryStream();
			byte[] buffer = new byte[16384];
			int num;
			while ((num = await stream.ReadAsync(buffer, token)) > 0)
			{
				if (ms.Length + num > 750000)
				{
					throw new InvalidDataException("Lyrics too large");
				}
				ms.Write(buffer, 0, num);
			}
			ms.Position = 0L;
			result = await JsonDocument.ParseAsync(ms, new JsonDocumentOptions
			{
				MaxDepth = 32
			}, token);
		}
		return result;
	}

	private static string? StringField(JsonElement value, string name)
	{
		if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var value2) || value2.ValueKind != JsonValueKind.String)
		{
			return null;
		}
		return value2.GetString();
	}

	private static double? DoubleField(JsonElement value, string name)
	{
		if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var value2) || value2.ValueKind != JsonValueKind.Number || !value2.TryGetDouble(out var value3))
		{
			return null;
		}
		return value3;
	}

	private static int GetInt(JsonElement value, string name)
	{
		if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var value2) || value2.ValueKind != JsonValueKind.Number || !value2.TryGetInt32(out var value3))
		{
			return 0;
		}
		return value3;
	}

	private static string Normalize(string? text)
	{
		return StripPunctuation.Replace((text ?? "").Normalize(NormalizationForm.FormKC), "").ToLowerInvariant();
	}

	private static string PrimaryArtist(string artist)
	{
		return Regex.Split(artist, "\\s+(?:feat\\.?|ft\\.?|with|x)\\s+|,|\\s+&\\s+", RegexOptions.IgnoreCase)[0].Trim();
	}

	private static bool CompatibleArtists(string requested, string candidate)
	{
		string[] Parts(string value) => Regex.Split(value, "\\s+(?:feat\\.?|ft\\.?|with|x)\\s+|,|\\s+&\\s+", RegexOptions.IgnoreCase)
			.Select(Normalize).Where(part => part.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
		string[] expected = Parts(requested), actual = Parts(candidate);
		if (expected.Length == 0 || actual.Length == 0 || expected[0].Length < 2 || expected[0] != actual[0]) return false;
		return expected.Length < 2 || actual.Length < 2 || expected.Skip(1).ToHashSet(StringComparer.Ordinal).SetEquals(actual.Skip(1));
	}

	private static string VersionKey(string value)
	{
		string[] value2 = (from m in Version.Matches(value.ToLowerInvariant())
			select m.Value.Replace(" ", "").Replace("-", "")).Distinct().Order().ToArray();
		return string.Join("/", value2);
	}

	private static string TitleKey(string title)
	{
		return Normalize(Features.Replace(title, ""));
	}

	private static LyricResult? SimilarVersionAsPlain(JsonElement entries, string title, string artist, TimeSpan? duration)
	{
		if (entries.ValueKind == JsonValueKind.Array && duration.HasValue)
		{
			double totalSeconds = duration.GetValueOrDefault().TotalSeconds;
			if (totalSeconds > 5.0 && totalSeconds < 3600.0)
			{
				double num = Math.Min(18.0, Math.Max(8.0, duration.Value.TotalSeconds * 0.08));
				JsonElement? jsonElement = null;
				double num2 = double.MaxValue;
				foreach (JsonElement item in entries.EnumerateArray())
				{
					if (item.ValueKind != JsonValueKind.Object || TitleKey(title) != TitleKey(StringField(item, "trackName") ?? "") || VersionKey(title) != VersionKey(StringField(item, "trackName") ?? "") || !CompatibleArtists(artist, StringField(item, "artistName") ?? ""))
					{
						continue;
					}
					double? num3 = DoubleField(item, "duration");
					if (!num3.HasValue)
					{
						continue;
					}
					double valueOrDefault = num3.GetValueOrDefault();
					double num4 = Math.Abs(valueOrDefault - duration.Value.TotalSeconds);
					if (!(num4 <= 4.5) && !(num4 > num) && !(num4 >= num2))
					{
						string? text = StringField(item, "plainLyrics");
						if (!string.IsNullOrWhiteSpace(text) && text.Length <= 70000)
						{
							jsonElement = item;
							num2 = num4;
						}
					}
				}
				if (jsonElement.HasValue)
				{
					JsonElement valueOrDefault2 = jsonElement.GetValueOrDefault();
					return new LyricResult(Array.Empty<LyricLine>(), "Lesetext einer ähnlichen Aufnahme – Laufzeit abweichend, nicht synchronisiert", Synchronized: false, "LRCLIB (ähnliche Version)", "Plain", (StringField(valueOrDefault2, "plainLyrics") ?? "").Trim());
				}
				return null;
			}
		}
		return null;
	}

	public static bool MetadataMatches(JsonElement entry, string title, string artist, string album, TimeSpan? duration)
	{
		if (entry.ValueKind != JsonValueKind.Object)
		{
			return false;
		}
		string text = StringField(entry, "trackName") ?? StringField(entry, "name") ?? "";
		string artist2 = StringField(entry, "artistName") ?? "";
		if (TitleKey(title) != TitleKey(text) || VersionKey(title) != VersionKey(text))
		{
			return false;
		}
		if (!CompatibleArtists(artist, artist2))
		{
			return false;
		}
		if (duration.HasValue && duration.GetValueOrDefault().TotalSeconds > 1.0)
		{
			double? num = DoubleField(entry, "duration");
			if (num.HasValue)
			{
				double valueOrDefault = num.GetValueOrDefault();
				if (Math.Abs(valueOrDefault - duration.Value.TotalSeconds) > 4.5)
				{
					return false;
				}
			}
		}
		string text4 = StringField(entry, "albumName") ?? "";
		if ((!duration.HasValue || !(duration.GetValueOrDefault().TotalSeconds > 1.0)) && !string.IsNullOrWhiteSpace(album) && !string.IsNullOrWhiteSpace(text4) && Normalize(album) != Normalize(text4))
		{
			return false;
		}
		return true;
	}

	private static int Score(JsonElement value, string album, TimeSpan? duration)
	{
		int num = 30;
		string text = StringField(value, "albumName") ?? "";
		if (!string.IsNullOrWhiteSpace(album) && Normalize(text) == Normalize(album))
		{
			num += 38;
		}
		if (duration.HasValue && duration.GetValueOrDefault().TotalSeconds > 1.0)
		{
			double? num2 = DoubleField(value, "duration");
			if (num2.HasValue)
			{
				double valueOrDefault = num2.GetValueOrDefault();
				return num + Math.Max(0, 32 - (int)(Math.Abs(valueOrDefault - duration.Value.TotalSeconds) * 7.0));
			}
		}
		return num + 4;
	}

	private static int QualityScore(string quality)
	{
		return quality switch
		{
			"Word" => 300, 
			"Line" => 200, 
			"Plain" => 100, 
			_ => 0, 
		};
	}

	public static IReadOnlyList<LyricAlternative> RankAlternatives(JsonElement array, string title, string artist, string album, TimeSpan? duration)
	{
		if (array.ValueKind != JsonValueKind.Array)
		{
			return Array.Empty<LyricAlternative>();
		}
		List<LyricAlternative> list = new List<LyricAlternative>();
		foreach (JsonElement item in array.EnumerateArray())
		{
			if (list.Count >= 40)
			{
				break;
			}
			if (!MetadataMatches(item, title, artist, album, duration))
			{
				continue;
			}
			int num = GetInt(item, "id");
			if (num > 0)
			{
				string quality = GetQuality(item);
				if (!(quality == "Keine"))
				{
					list.Add(new LyricAlternative(num, StringField(item, "trackName") ?? title, StringField(item, "artistName") ?? artist, StringField(item, "albumName") ?? "", DoubleField(item, "duration").GetValueOrDefault(), quality, Score(item, album, duration)));
				}
			}
		}
		return (from x in list
			orderby QualityScore(x.Quality) descending, x.Score descending
			select x).DistinctBy((LyricAlternative x) => x.Id).Take(12).ToArray();
	}

	private static string GetQuality(JsonElement entry)
	{
		if (entry.TryGetProperty("instrumental", out var value) && value.ValueKind == JsonValueKind.True)
		{
			return "Keine";
		}
		if (entry.TryGetProperty("hasWordSync", out var value2) && value2.ValueKind == JsonValueKind.True && !string.IsNullOrWhiteSpace(StringField(entry, "lyricsfile")))
		{
			return "Word";
		}
		if (!string.IsNullOrWhiteSpace(StringField(entry, "syncedLyrics")))
		{
			return "Line";
		}
		if (!string.IsNullOrWhiteSpace(StringField(entry, "plainLyrics")))
		{
			return "Plain";
		}
		return "Keine";
	}

	private static LyricResult Decode(JsonElement obj, string source)
	{
		if (obj.TryGetProperty("instrumental", out var value) && value.ValueKind == JsonValueKind.True)
		{
			return LyricResult.Unavailable("Instrumentaltitel");
		}
		if (obj.TryGetProperty("hasWordSync", out var value2) && value2.ValueKind == JsonValueKind.True)
		{
			string? text = StringField(obj, "lyricsfile");
			if (!string.IsNullOrWhiteSpace(text))
			{
				IReadOnlyList<LyricLine> readOnlyList = WordLyricsParser.ParseLyricsfile(text);
				if (readOnlyList.Any((LyricLine line) =>
				{
					IReadOnlyList<LyricWord>? words = line.Words;
					return words != null && words.Count > 0;
				}))
				{
					return new LyricResult(readOnlyList, "Wortgenaue Lyrics", Synchronized: true, source, "Word");
				}
			}
		}
		string? text2 = StringField(obj, "syncedLyrics");
		if (!string.IsNullOrWhiteSpace(text2))
		{
			IReadOnlyList<LyricLine> readOnlyList2 = ParseLrc(text2);
			if (readOnlyList2.Count > 0)
			{
				return new LyricResult(readOnlyList2, "Zeilensynchronisierte Lyrics", Synchronized: true, source, "Line");
			}
		}
		string? text3 = StringField(obj, "plainLyrics");
		if (!string.IsNullOrWhiteSpace(text3) && text3.Length <= 70000)
		{
			return new LyricResult(Array.Empty<LyricLine>(), "Nur Lesetext", Synchronized: false, source, "Plain", text3.Trim());
		}
		return LyricResult.Unavailable("Keine passende Synchronisation");
	}

	public async Task<IReadOnlyList<LyricAlternative>> FindAlternativesAsync(string title, string artist, string album, TimeSpan? duration, CancellationToken token)
	{
		string key = SongKey(title, artist, album, duration);
		lock (_lock)
		{
			if (_choices.TryGetValue(key, out IReadOnlyList<LyricAlternative>? value))
			{
				return value;
			}
		}
		if (DateTimeOffset.UtcNow < _lrclibRetryAfter)
		{
			return Array.Empty<LyricAlternative>();
		}
		await _requests.WaitAsync(token);
		try
		{
			string url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(PrimaryArtist(artist));
			using JsonDocument? jsonDocument = await FetchJson(url, "LRCLIB", token);
			if (jsonDocument == null || jsonDocument.RootElement.ValueKind != JsonValueKind.Array)
			{
				return Array.Empty<LyricAlternative>();
			}
			IReadOnlyList<LyricAlternative> readOnlyList = RankAlternatives(jsonDocument.RootElement, title, artist, album, duration);
			token.ThrowIfCancellationRequested();
			RememberChoices(key, readOnlyList);
			MarkSearched(key);
			return readOnlyList;
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
			throw;
		}
		catch
		{
			return Array.Empty<LyricAlternative>();
		}
		finally
		{
			_requests.Release();
		}
	}

	public async Task<LyricResult?> ChooseAlternativeAsync(int id, string title, string artist, string album, TimeSpan? duration, CancellationToken token)
	{
		string key = SongKey(title, artist, album, duration);
		if (!Alternatives(key).Any((LyricAlternative x) => x.Id == id))
		{
			return null;
		}
		await _requests.WaitAsync(token);
		try
		{
			using JsonDocument? jsonDocument = await FetchJson("https://lrclib.net/api/get/" + id, "LRCLIB", token);
			if (jsonDocument == null || !MetadataMatches(jsonDocument.RootElement, title, artist, album, duration))
			{
				return null;
			}
			LyricResult lyricResult = Decode(jsonDocument.RootElement, "LRCLIB (manuell)");
			if (lyricResult.Quality == "Keine")
			{
				return null;
			}
			token.ThrowIfCancellationRequested();
			_library.Select(key, id);
			Remember(key, lyricResult);
			SetStatus(lyricResult);
			return lyricResult;
		}
		finally
		{
			_requests.Release();
		}
	}

	public async Task<LyricResult?> TryUpgradeWordsAsync(string title,string artist,string album,TimeSpan? duration,CancellationToken token)
    {
        var result=_enableLrclib?await TryLrclibWordUpgradeAsync(title,artist,album,duration,token):null;
        if(result!=null||!_extraWords||!_enableBetter||DateTimeOffset.UtcNow<_betterLyricsRetryAfter||_library.HasImport(SongKey(title,artist,album,duration))||_library.SelectedId(SongKey(title,artist,album,duration))>0)return result;
        await _requests.WaitAsync(token);
        try
        {
            var better=await SearchBetterLyricsCacheAsync(title,artist,album,duration,token);
            if(better?.Quality=="Word"){Remember(SongKey(title,artist,album,duration),better);return better;}
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(ProviderCooldownException){} catch(Exception ex){_betterLyricsRetryAfter=DateTimeOffset.UtcNow.AddSeconds(60);SettingsStore.Log(ex);}
        finally{_requests.Release();}
        return null;
    }
    private async Task<LyricResult?> TryLrclibWordUpgradeAsync(string title, string artist, string album, TimeSpan? duration, CancellationToken token)
	{
		string key = SongKey(title, artist, album, duration);
		if (_library.SelectedId(key) > 0)
		{
			return null;
		}
		bool metadataAlreadySearched;
		lock (_lock)
		{
			if (_wordUpgradeSearched.Contains(key))
			{
				return null;
			}
			if (_wordUpgradeSearched.Count > 45)
			{
				_wordUpgradeSearched.Clear();
			}
			_wordUpgradeSearched.Add(key);
			metadataAlreadySearched = _alreadySearched.Contains(key);
			if (_alreadySearched.Count > 45)
			{
				_alreadySearched.Clear();
			}
			_alreadySearched.Add(key);
		}
		Stopwatch timer = Stopwatch.StartNew();
		try
		{
			if (DateTimeOffset.UtcNow < _lrclibRetryAfter)
			{
				return null;
			}
			await _requests.WaitAsync(token);
			try
			{
				if (!metadataAlreadySearched)
				{
					string url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(PrimaryArtist(artist));
					LastProviderAttempts++;
					using JsonDocument? jsonDocument = await FetchJson(url, "LRCLIB", token);
					if (jsonDocument != null && jsonDocument.RootElement.ValueKind == JsonValueKind.Array)
					{
						IReadOnlyList<LyricAlternative> readOnlyList = RankAlternatives(jsonDocument.RootElement, title, artist, album, duration);
						RememberChoices(key, readOnlyList);
						foreach (LyricAlternative item in readOnlyList.Where((LyricAlternative x) => x.Quality == "Word"))
						{
							foreach (JsonElement item2 in jsonDocument.RootElement.EnumerateArray())
							{
								if (GetInt(item2, "id") == item.Id)
								{
									LyricResult lyricResult = Decode(item2, "LRCLIB");
									if (!(lyricResult.Quality != "Word"))
									{
										token.ThrowIfCancellationRequested();
										Remember(key, lyricResult);
										SetStatus(lyricResult);
										return lyricResult;
									}
								}
							}
						}
					}
				}
				LyricResult? lyricResult2 = await SearchBroadLrclibAsync(title, artist, album, duration, key, token, "Line");
				if (lyricResult2?.Quality == "Word")
				{
					token.ThrowIfCancellationRequested();
					Remember(key, lyricResult2);
					SetStatus(lyricResult2);
					return lyricResult2;
				}
				return null;
			}
			finally
			{
				_requests.Release();
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
			throw;
		}
		catch
		{
			return null;
		}
		finally
		{
			LastUpgradeMs = timer.Elapsed.TotalMilliseconds;
		}
	}

	private static TimeSpan? CueTime(Match tag, int offsetMs)
	{
		if (!int.TryParse(tag.Groups[1].Value, out var result) || !int.TryParse(tag.Groups[2].Value, out var result2) || result > 200 || result2 >= 60)
		{
			return null;
		}
		string value = tag.Groups[3].Value;
		int num = value.Length switch
		{
			1 => int.Parse(value, CultureInfo.InvariantCulture) * 100, 
			2 => int.Parse(value, CultureInfo.InvariantCulture) * 10, 
			3 => int.Parse(value, CultureInfo.InvariantCulture), 
			_ => 0, 
		};
		return TimeSpan.FromMilliseconds(Math.Max(0, (result * 60 + result2) * 1000 + num + offsetMs));
	}

	public static IReadOnlyList<LyricLine> ParseLrc(string raw)
	{
		if (raw.Length > 200000)
		{
			return Array.Empty<LyricLine>();
		}
		List<LyricLine> list = new List<LyricLine>();
		int offsetMs = 0;
		string[] array = raw.Replace("\r", "").Split('\n');
		foreach (string text in array)
		{
			if (text.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase))
			{
				int num = text.IndexOf(']');
				if (num > 8 && int.TryParse(text.AsSpan(8, num - 8), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					offsetMs = Math.Clamp(result, -15000, 15000);
				}
			}
			MatchCollection matchCollection = Stamp.Matches(text);
			if (matchCollection.Count == 0)
			{
				continue;
			}
			string text2 = text.Substring(matchCollection[matchCollection.Count - 1].Index + matchCollection[matchCollection.Count - 1].Length).Trim();
			MatchCollection matchCollection2 = EnhancedStamp.Matches(text2);
			string text3 = ((matchCollection2.Count == 0) ? text2 : EnhancedStamp.Replace(text2, "").Trim());
			if (text3.Length > 400)
			{
				text3 = text3.Substring(0, 400);
			}
			foreach (Match item in matchCollection)
			{
				TimeSpan? timeSpan = CueTime(item, offsetMs);
				if (!timeSpan.HasValue)
				{
					continue;
				}
				IReadOnlyList<LyricWord>? words = null;
				if (matchCollection2 != null)
				{
					int count = matchCollection2.Count;
					if (count > 0 && count <= 70 && string.IsNullOrWhiteSpace(text2.Substring(0, matchCollection2[0].Index)))
					{
						List<LyricWord> list2 = new List<LyricWord>();
						bool flag = true;
						int num2 = 0;
						while (num2 < matchCollection2.Count)
						{
							Match match = matchCollection2[num2];
							TimeSpan? timeSpan2 = CueTime(match, offsetMs);
							int num3 = match.Index + match.Length;
							int num4 = ((num2 + 1 < matchCollection2.Count) ? matchCollection2[num2 + 1].Index : text2.Length);
							count = num3;
							string text4 = text2.Substring(count, num4 - count);
							if (timeSpan2.HasValue && !(timeSpan2 < timeSpan))
							{
								if (list2.Count > 0)
								{
									if (timeSpan2 < list2[list2.Count - 1].Start)
									{
										goto IL_0295;
									}
								}
								if (!string.IsNullOrWhiteSpace(text4))
								{
									list2.Add(new LyricWord(timeSpan2.Value, null, text4));
									num2++;
									continue;
								}
							}
							goto IL_0295;
							IL_0295:
							flag = false;
							break;
						}
						if (flag && list2.Count > 0 && string.Equals(string.Concat(list2.Select((LyricWord x) => x.Text)).Trim(), text3, StringComparison.Ordinal))
						{
							words = list2;
						}
					}
				}
				list.Add(new LyricLine(timeSpan.Value, text3, words));
				if (list.Count > 1500)
				{
					return Array.Empty<LyricLine>();
				}
			}
		}
		return list.OrderBy((LyricLine x) => x.Time).DistinctBy((LyricLine x) => x.Time).ToArray();
	}

	public static int ActiveAt(IReadOnlyList<LyricLine> lines, TimeSpan current)
	{
		int num = 0;
		int num2 = lines.Count - 1;
		int result = -1;
		while (num <= num2)
		{
			int num3 = num + (num2 - num) / 2;
			if (lines[num3].Time <= current)
			{
				result = num3;
				num = num3 + 1;
			}
			else
			{
				num2 = num3 - 1;
			}
		}
		return result;
	}

	public void Dispose()
	{
		_http.Dispose();
		_requests.Dispose();
	}
}