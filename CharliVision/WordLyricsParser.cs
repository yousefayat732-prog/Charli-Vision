using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace CharliVision;

public static class WordLyricsParser
{
	public static IReadOnlyList<LyricLine> ParseLyricsfile(string yaml)
	{
		if (string.IsNullOrWhiteSpace(yaml) || yaml.Length > 250000)
		{
			return Array.Empty<LyricLine>();
		}
		try
		{
			YamlStream yamlStream = new YamlStream();
			yamlStream.Load(new StringReader(yaml));
			if (yamlStream.Documents.Count != 1 || !(yamlStream.Documents[0].RootNode is YamlMappingNode map) || Scalar(map, "version") != "1.0" || !(Field(map, "lines") is YamlSequenceNode yamlSequenceNode) || yamlSequenceNode.Children.Count > 500)
			{
				return Array.Empty<LyricLine>();
			}
			List<LyricLine> list = new List<LyricLine>();
			int num = 0;
			foreach (YamlNode child in yamlSequenceNode.Children)
			{
				if (!(child is YamlMappingNode map2))
				{
					continue;
				}
				TimeSpan? timeSpan = Milliseconds(map2, "start_ms");
				string text = Scalar(map2, "text");
				if (!timeSpan.HasValue || text == null || text.Length > 400)
				{
					continue;
				}
				List<LyricWord> list2 = new List<LyricWord>();
				if (Field(map2, "words") is YamlSequenceNode yamlSequenceNode2 && yamlSequenceNode2.Children.Count <= 80)
				{
					foreach (YamlNode child2 in yamlSequenceNode2.Children)
					{
						if (!(child2 is YamlMappingNode map3))
						{
							continue;
						}
						TimeSpan? timeSpan2 = Milliseconds(map3, "start_ms");
						TimeSpan? timeSpan3 = Milliseconds(map3, "end_ms");
						string text2 = Scalar(map3, "text");
						if (timeSpan2.HasValue && text2 != null && text2.Length <= 120 && (!timeSpan3.HasValue || !(timeSpan3 < timeSpan2)) && !(timeSpan2 < timeSpan))
						{
							list2.Add(new LyricWord(timeSpan2.Value, timeSpan3, text2));
							if (++num > 7000)
							{
								return Array.Empty<LyricLine>();
							}
						}
					}
				}
				if (list2.Count > 0)
				{
					bool flag = list2.Zip(list2.Skip(1), (LyricWord lyricWord, LyricWord lyricWord2) => lyricWord.Start <= lyricWord2.Start).All((bool x) => x);
					string a = Regex.Replace(string.Concat(list2.Select((LyricWord w) => w.Text)), "\\s+", " ").Trim();
					string b = Regex.Replace(text, "\\s+", " ").Trim();
					if (!flag || !string.Equals(a, b, StringComparison.Ordinal))
					{
						list2.Clear();
					}
				}
				list.Add(new LyricLine(timeSpan.Value, text, (list2.Count > 0) ? list2.AsReadOnly() : null));
			}
			return list.OrderBy((LyricLine x) => x.Time).ToArray();
		}
		catch
		{
			return Array.Empty<LyricLine>();
		}
	}

	private static YamlNode? Field(YamlMappingNode map, string key)
	{
		foreach (KeyValuePair<YamlNode, YamlNode> child in map.Children)
		{
			if (child.Key is YamlScalarNode yamlScalarNode && yamlScalarNode.Value == key)
			{
				return child.Value;
			}
		}
		return null;
	}

	private static string? Scalar(YamlMappingNode map, string field)
	{
		return (Field(map, field) as YamlScalarNode)?.Value;
	}

	private static TimeSpan? Milliseconds(YamlMappingNode map, string key)
	{
		if (!long.TryParse(Scalar(map, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) || result < 0 || result > 18000000)
		{
			return null;
		}
		return TimeSpan.FromMilliseconds(result);
	}
}
