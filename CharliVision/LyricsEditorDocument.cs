using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace CharliVision;

public static class LyricsEditorDocument
{
	public const string Word = "Word";

	public const string Line = "Line";

	public const string Plain = "Plain";

	public static string Export(LyricResult result)
	{
		if (result.Quality == "Plain")
		{
			return result.PlainText ?? string.Empty;
		}
		if (result.Lines.Count == 0)
		{
			return string.Empty;
		}
		if (result.Lines.Any((LyricLine l) =>
		{
			IReadOnlyList<LyricWord> words2 = l.Words;
			return words2 != null && words2.Count > 0;
		}))
		{
			List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
			foreach (LyricLine line in result.Lines)
			{
				Dictionary<string, object> dictionary = new Dictionary<string, object>
				{
					["text"] = line.Text,
					["start_ms"] = (long)Math.Round(line.Time.TotalMilliseconds)
				};
				IReadOnlyList<LyricWord> words = line.Words;
				if (words != null && words.Count > 0)
				{
					List<Dictionary<string, object>> list2 = new List<Dictionary<string, object>>();
					foreach (LyricWord item in words)
					{
						Dictionary<string, object> dictionary2 = new Dictionary<string, object>
						{
							["text"] = item.Text,
							["start_ms"] = (long)Math.Round(item.Start.TotalMilliseconds)
						};
						TimeSpan? end = item.End;
						if (end.HasValue)
						{
							dictionary2["end_ms"] = (long)Math.Round(end.GetValueOrDefault().TotalMilliseconds);
						}
						list2.Add(dictionary2);
					}
					dictionary["words"] = list2;
				}
				list.Add(dictionary);
			}
			return new SerializerBuilder().Build().Serialize(new Dictionary<string, object>
			{
				["version"] = "1.0",
				["metadata"] = new Dictionary<string, string> { ["editor"] = "CHARLI VISION local" },
				["lines"] = list
			});
		}
		return string.Join(Environment.NewLine, result.Lines.Select((LyricLine l) => "[" + Stamp(l.Time) + "]" + l.Text)) + Environment.NewLine;
	}

	private static string Stamp(TimeSpan time)
	{
		long num = (long)Math.Round(Math.Max(0.0, time.TotalMilliseconds));
		return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}.{2:00}", num / 60000, num / 1000 % 60, num % 1000 / 10);
	}

	public static LyricResult Validate(string raw, string mode)
	{
		if (string.IsNullOrWhiteSpace(raw) || raw.Length > 250000)
		{
			throw new ArgumentException("Text fehlt oder ist größer als 250 KB");
		}
		switch (mode)
		{
		case "Plain":
			return new LyricResult(Array.Empty<LyricLine>(), "Eigener Lesetext", Synchronized: false, "Eigener Editor", "Plain", raw);
		case "Line":
		{
			IReadOnlyList<LyricLine> readOnlyList2 = LyricsService.ParseLrc(raw);
			if (readOnlyList2.Count == 0 || readOnlyList2.Count > 500)
			{
				throw new ArgumentException("Keine gültigen Zeitmarken gefunden");
			}
			return new LyricResult(readOnlyList2, "Eigene Zeitkorrektur", Synchronized: true, "Eigener Editor", readOnlyList2.Any((LyricLine l) =>
			{
				IReadOnlyList<LyricWord> words = l.Words;
				return words != null && words.Count > 0;
			}) ? "Word" : "Line");
		}
		case "Word":
		{
			IReadOnlyList<LyricLine> readOnlyList = WordLyricsParser.ParseLyricsfile(raw);
			if (readOnlyList.Count == 0 || !readOnlyList.Any((LyricLine l) =>
			{
				IReadOnlyList<LyricWord> words = l.Words;
				return words != null && words.Count > 0;
			}))
			{
				throw new ArgumentException("Ungültige Lyricsfile-Wortzeitstempel");
			}
			return new LyricResult(readOnlyList, "Eigene Wortzeitkorrektur", Synchronized: true, "Eigener Editor", "Word");
		}
		default:
			throw new ArgumentException("Unbekanntes Editor-Format");
		}
	}

	public static string ShiftCurrentTimestamp(string content, int selection, int deltaMs)
	{
		if (content.Length == 0)
		{
			return content;
		}
		int num = Math.Clamp(selection, 0, content.Length);
		int num2 = content.LastIndexOf('\n', Math.Max(0, num - 1)) + 1;
		int num3 = content.IndexOf('\n', num);
		if (num3 < 0)
		{
			num3 = content.Length;
		}
		int num4 = num2;
		string input = content.Substring(num4, num3 - num4);
		Match match = Regex.Match(input, "\\b(?:start_ms|end_ms):\\s*(\\d{1,9})");
		if (match.Success)
		{
			Group obj = match.Groups[1];
			if (!long.TryParse(obj.Value, out var result))
			{
				return content;
			}
			long num5 = Math.Clamp(result + deltaMs, 0L, 18000000L);
			int num6 = num2 + obj.Index;
			return content.Substring(0, num6) + num5.ToString(CultureInfo.InvariantCulture) + content.Substring(num6 + obj.Length);
		}
		Match match2 = Regex.Match(input, "\\[(\\d{1,3}):(\\d{2})[.,](\\d{2,3})\\]");
		if (!match2.Success)
		{
			return content;
		}
		Match match3 = match2;
		long num7 = long.Parse(match3.Groups[1].Value, CultureInfo.InvariantCulture);
		long num8 = long.Parse(match3.Groups[2].Value, CultureInfo.InvariantCulture);
		string value = match3.Groups[3].Value;
		long milliseconds = Math.Clamp(num7 * 60000 + num8 * 1000 + long.Parse(value, CultureInfo.InvariantCulture) * ((value.Length != 2) ? 1 : 10) + deltaMs, 0L, 12000000L);
		string text = "[" + Stamp(TimeSpan.FromMilliseconds(milliseconds)) + "]";
		return content.Substring(0, num2 + match3.Index) + text + content.Substring(num2 + match3.Index + match3.Length);
	}
}
