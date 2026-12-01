using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using YamlDotNet.Serialization;

namespace CharliVision;

public static class LocalAlignmentService
{
	public sealed record Word(string Text, long StartMs, long EndMs, double Score);

	public sealed record Line(string Text, long StartMs, IReadOnlyList<Word> Words);

	public sealed record Preview(string AudioPath, string LyricsPath, string Language, long DurationMs, double Coverage, int MatchedWords, int SourceWords, IReadOnlyList<int> UncertainLines, IReadOnlyList<Line> Lines)
	{
		public double TextSimilarity { get; init; } = double.NaN;

		public bool FromCache { get; init; }
        public bool IsTranscription { get; init; }
        public string ModelName { get; init; } = "";
        public string InferenceDevice { get; init; } = "";

		public bool HasWordTiming => Lines.Any((Line l) => l.Words.Count > 0);

		public IReadOnlyList<LyricLine> ToLyricLines()
		{
			return Lines.Select((Line l) => new LyricLine(TimeSpan.FromMilliseconds(l.StartMs), l.Text, (l.Words.Count == 0) ? null : l.Words.Select((Word w) => new LyricWord(TimeSpan.FromMilliseconds(w.StartMs), TimeSpan.FromMilliseconds(w.EndMs), w.Text)).ToArray())).ToArray();
		}

		public string ToLyricsfile()
		{
			List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
			foreach (Line line in Lines)
			{
				Dictionary<string, object> dictionary = new Dictionary<string, object>
				{
					["text"] = line.Text,
					["start_ms"] = line.StartMs
				};
				if (line.Words.Count > 0)
				{
					dictionary["words"] = line.Words.Select((Word w) => new Dictionary<string, object>
					{
						["text"] = w.Text,
						["start_ms"] = w.StartMs,
						["end_ms"] = w.EndMs
					}).ToArray();
				}
				list.Add(dictionary);
			}
			string text = new SerializerBuilder().Build().Serialize(new Dictionary<string, object>
			{
				["version"] = "1.0",
				["metadata"] = new Dictionary<string, string>
				{
					["source"] = IsTranscription ? "Local AI transcription - requires review" : "Local AI alignment - requires review",
					["language"] = Language
				},
				["lines"] = list
			});
			IReadOnlyList<LyricLine> readOnlyList = WordLyricsParser.ParseLyricsfile(text);
			if (readOnlyList.Count != Lines.Count)
			{
				throw new InvalidDataException("Generated lyrics failed round-trip validation.");
			}
			if (HasWordTiming && !readOnlyList.Any((LyricLine x) =>
			{
				IReadOnlyList<LyricWord>? words = x.Words;
				return words != null && words.Count > 0;
			}))
			{
				throw new InvalidDataException("No word timestamps survived import validation.");
			}
			return text;
		}

		public string ToEnhancedLrc()
		{
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.AppendLine("[by:CHARLI VISION - unverified local AI draft]");
			foreach (Line line in Lines)
			{
				stringBuilder.Append(Stamp(line.StartMs, '[', ']'));
				if (line.Words.Count > 0)
				{
					foreach (Word word in line.Words)
					{
						stringBuilder.Append(Stamp(word.StartMs, '<', '>')).Append(word.Text);
					}
				}
				else
				{
					stringBuilder.Append(line.Text);
				}
				stringBuilder.AppendLine();
			}
			return stringBuilder.ToString();
			static string Stamp(long ms, char bracketLeft, char bracketRight)
			{
				ms = Math.Max(0L, ms);
				long value = ms / 60000;
				long value2 = ms % 60000 / 1000;
				long value3 = ms % 1000 / 10;
				return $"{bracketLeft}{value:00}:{value2:00}.{value3:00}{bracketRight}";
			}
		}
	}

	public sealed record EnvironmentConfig(string Python, string Worker, string Cache);

	private static readonly string ConfigPath = Path.Combine(SettingsStore.DirectoryPath, "alignment-engine.json");

	public static bool TryGetConfig(out EnvironmentConfig? result)
	{
		result = null;
		try
		{
			if (!File.Exists(ConfigPath))
			{
				return false;
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(ConfigPath));
			JsonElement rootElement = jsonDocument.RootElement;
			string text = rootElement.GetProperty("python").GetString() ?? "";
			string text2 = rootElement.GetProperty("worker").GetString() ?? "";
			string text3 = rootElement.GetProperty("cache").GetString() ?? "";
			if (!Path.IsPathFullyQualified(text) || !Path.IsPathFullyQualified(text2) || !Path.IsPathFullyQualified(text3) || !File.Exists(text) || !File.Exists(text2))
			{
				return false;
			}
			result = new EnvironmentConfig(text, text2, text3);
			return true;
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return false;
		}
	}

	public static Preview Parse(string json, string audioPath, string lyricsPath)
	{
		if (json.Length > 1000000)
		{
			throw new InvalidDataException("Alignment output too large");
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(json);
		JsonElement rootElement = jsonDocument.RootElement;
		long @int = rootElement.GetProperty("duration_ms").GetInt64();
		double num = rootElement.GetProperty("coverage").GetDouble();
		double num2 = (rootElement.TryGetProperty("asr_text_consistency", out var value) ? value.GetDouble() : double.NaN);
		if (double.IsFinite(num2) && (num2 < 0.5 || num2 > 1.0))
		{
			throw new InvalidDataException("Audio and source lyrics do not match reliably");
		}
		if (@int <= 0 || @int > 480000 || !double.IsFinite(num) || num < 0.0 || num > 1.0)
		{
			throw new InvalidDataException("Invalid alignment duration/coverage");
		}
        bool isCtc = rootElement.TryGetProperty("engine", out var engineType) && engineType.GetString() == "torchaudio-ctc-forced-alignment";
        int matched = rootElement.GetProperty("matched_words").GetInt32();
        int sourceWords = rootElement.GetProperty("source_word_count").GetInt32();
        if (matched < 0 || sourceWords < 1 || matched > sourceWords)
            throw new InvalidDataException("Invalid alignment word counts");
        if (isCtc && (!double.IsFinite(num2) || Math.Abs(num - (double)matched / sourceWords) > 0.000051))
            throw new InvalidDataException("Inconsistent CTC coverage");
        long lastCtcEnd = 0;
		List<Line> list = new List<Line>();
		foreach (JsonElement item in rootElement.GetProperty("lines").EnumerateArray())
		{
			if (list.Count >= 500)
			{
				throw new InvalidDataException("Too many aligned lines");
			}
			string text = item.GetProperty("text").GetString() ?? "";
			long int2 = item.GetProperty("start_ms").GetInt64();
			if (text.Length > 400 || int2 < 0 || int2 > @int || (isCtc && int2 < lastCtcEnd))
			{
				throw new InvalidDataException("Invalid line");
			}
			List<Word> list2 = new List<Word>();
			using (JsonElement.ArrayEnumerator arrayEnumerator2 = item.GetProperty("words").EnumerateArray().GetEnumerator())
			{
				string text2;
				long int3;
				long int4;
				double num3;
				for (; arrayEnumerator2.MoveNext(); list2.Add(new Word(text2, int3, int4, num3)))
				{
					JsonElement current2 = arrayEnumerator2.Current;
					if (list2.Count >= 80)
					{
						throw new InvalidDataException("Too many words");
					}
					text2 = current2.GetProperty("text").GetString() ?? "";
					int3 = current2.GetProperty("start_ms").GetInt64();
					int4 = current2.GetProperty("end_ms").GetInt64();
					num3 = current2.GetProperty("score").GetDouble();
                    if (isCtc && (int3 < lastCtcEnd || int4 <= int3 || int4 > @int ||
                        (list2.Count == 0 && int3 != int2) || num3 < 0.20))
                        throw new InvalidDataException("Invalid CTC word span");
                    if (isCtc) lastCtcEnd = int4;
					if (text2.Length <= 120 && int3 >= int2 && int4 >= int3 && int4 <= @int + 100 && double.IsFinite(num3) && num3 >= 0.0 && num3 <= 1.0)
					{
						if (list2.Count <= 0)
						{
							continue;
						}
						if (int3 >= list2[list2.Count - 1].StartMs)
						{
							continue;
						}
					}
					throw new InvalidDataException("Unverified or out-of-order word");
				}
			}
			if (list2.Count > 0 && !string.Equals(Regex.Replace(string.Concat(list2.Select((Word w) => w.Text)), "\\s+", " ").Trim(), Regex.Replace(text, "\\s+", " ").Trim(), StringComparison.Ordinal))
			{
				throw new InvalidDataException("Alignment does not match source words");
			}
            if (isCtc && list2.Count == 0) lastCtcEnd = int2;
			list.Add(new Line(text, int2, list2));
		}
		if (list.Count == 0 || list.Zip(list.Skip(1), (Line a, Line b) => a.StartMs <= b.StartMs).Any((bool valid) => !valid))
		{
			throw new InvalidDataException("No ordered aligned lines");
		}
        if (isCtc && list.Sum(line => line.Words.Count) != matched)
            throw new InvalidDataException("CTC word count does not match exported timings");
		int[] uncertainLines = (from x in rootElement.GetProperty("uncertain_lines").EnumerateArray()
			select x.GetInt32()).Take(500).ToArray();
		return new Preview(audioPath, lyricsPath, rootElement.GetProperty("language").GetString() ?? "en", @int, num, matched, sourceWords, uncertainLines, list)
		{
			TextSimilarity = num2,
            IsTranscription = rootElement.TryGetProperty("engine", out var engine) && engine.GetString() == "genesis-faster-whisper-transcription-v1",
            ModelName = rootElement.TryGetProperty("model",out var model) ? model.GetString() ?? "" : "",
            InferenceDevice = rootElement.TryGetProperty("device",out var device) ? device.GetString() ?? "" : ""
		};
	}

	private static string CacheFileFor(string audio, string lyrics, string language)
	{
		string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.GetFileName(SettingsStore.DirectoryPath), "AlignmentResults");
		if (new FileInfo(audio).Length > 262144000 || new FileInfo(lyrics).Length > 200000)
		{
			throw new InvalidDataException("Alignment input too large");
		}
		using FileStream source = File.OpenRead(audio);
		using FileStream source2 = File.OpenRead(lyrics);
		string s = "cv-alignment-ctc-v5|" + Convert.ToHexString(SHA256.HashData(source)) + "|" + Convert.ToHexString(SHA256.HashData(source2)) + "|" + language;
		string text = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
		return Path.Combine(path, text + ".json");
	}

	public static async Task<Preview> AlignAsync(string audioPath, string lyricsPath, string language, IProgress<string>? progress, CancellationToken cancellation)
	{
		if (!TryGetConfig(out EnvironmentConfig? env) || env is null)
		{
			throw new InvalidOperationException("Lokale KI-Umgebung nicht eingerichtet. Spotify und Lyrics funktionieren ohne sie.");
		}
		if (!File.Exists(audioPath) || !File.Exists(lyricsPath))
		{
			throw new FileNotFoundException("Audio or own lyrics file does not exist");
		}
		cancellation.ThrowIfCancellationRequested();
		string cacheFile = CacheFileFor(audioPath, lyricsPath, language);
		if (File.Exists(cacheFile))
		{
			try
			{
				Preview preview = Parse(await File.ReadAllTextAsync(cacheFile, cancellation), audioPath, lyricsPath);
				if (double.IsFinite(preview.TextSimilarity) && preview.TextSimilarity >= 0.5)
				{
					progress?.Report("100 Wiederverwendete lokale Wortzeitstempel");
					return preview with
					{
						FromCache = true
					};
				}
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch
			{
				try
				{
					File.Delete(cacheFile);
				}
				catch
				{
				}
			}
		}
		string output = Path.Combine(Path.GetTempPath(), "charlivision-align-" + Guid.NewGuid().ToString("N") + ".json");
		Process process = new Process();
		try
		{
			ProcessStartInfo processStartInfo = new ProcessStartInfo(env.Python)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8
			};
			string[] array = new string[14]
			{
				"-I", "-B", "-u", Path.Combine(AppContext.BaseDirectory, "LocalAlignment", "align_audio.py"), "--audio", audioPath, "--lyrics", lyricsPath, "--language", language, "--output", output,
				"--cache", env.Cache
			};
			foreach (string item in array)
			{
				processStartInfo.ArgumentList.Add(item);
			}
			processStartInfo.Environment["CUDA_VISIBLE_DEVICES"] = "";
			processStartInfo.Environment["HF_HOME"] = Path.Combine(env.Cache, "huggingface");
			processStartInfo.Environment["OMP_NUM_THREADS"] = "4";
			process.StartInfo = processStartInfo;
			StringBuilder stderr = new StringBuilder();
			try
			{
				if (!process.Start())
				{
					throw new InvalidOperationException("AI worker did not start");
				}
				using (cancellation.Register(() =>
				{
					try
					{
						if (!process.HasExited)
						{
							process.Kill(entireProcessTree: true);
						}
					}
					catch
					{
					}
				}))
				{
					Task errorTask = Task.Run(async () =>
					{
						while (true)
						{
							string? text4 = await process.StandardError.ReadLineAsync();
							if (text4 == null)
							{
								break;
							}
							if (stderr.Length < 2400)
							{
								stderr.AppendLine(text4);
							}
						}
					});
					while (true)
					{
						string? text = await process.StandardOutput.ReadLineAsync(cancellation);
						if (text == null)
						{
							break;
						}
						if (text.StartsWith("PROGRESS\t", StringComparison.Ordinal))
						{
							progress?.Report(text.Replace('\t', ' '));
						}
					}
					await process.WaitForExitAsync(cancellation);
					await errorTask;
					if (process.ExitCode != 0 || !File.Exists(output))
					{
						throw new InvalidOperationException("Lokale Audioausrichtung fehlgeschlagen: " + ((stderr.Length > 0) ? stderr.ToString().Substring(0, Math.Min(1100, stderr.Length)) : "Unbekannter Worker-Fehler"));
					}
					string text2 = await File.ReadAllTextAsync(output, cancellation);
					Preview preview2 = Parse(text2, audioPath, lyricsPath);
					if (double.IsFinite(preview2.TextSimilarity) && preview2.TextSimilarity >= 0.5)
					{
						try
						{
							Directory.CreateDirectory((Path.GetDirectoryName(cacheFile) ?? throw new IOException("Missing cache directory")));
							string text3 = cacheFile + ".tmp." + Guid.NewGuid().ToString("N");
							File.WriteAllText(text3, text2, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
							File.Move(text3, cacheFile, overwrite: true);
							foreach (FileInfo item2 in (from x in Directory.GetFiles((Path.GetDirectoryName(cacheFile) ?? throw new IOException("Missing cache directory")), "*.json")
								select new FileInfo(x) into x
								orderby x.LastWriteTimeUtc descending
								select x).Skip(40))
							{
								try
								{
									item2.Delete();
								}
								catch
								{
								}
							}
						}
						catch (Exception exception)
						{
							SettingsStore.Log(exception);
						}
					}
					return preview2;
				}
			}
			finally
			{
				try
				{
					if (!process.HasExited)
					{
						process.Kill(entireProcessTree: true);
					}
				}
				catch
				{
				}
				try
				{
					File.Delete(output);
				}
				catch
				{
				}
			}
		}
		finally
		{
			if (process != null)
			{
				((IDisposable)process).Dispose();
			}
		}
	}
}