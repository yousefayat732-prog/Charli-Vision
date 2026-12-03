using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CharliVision;

internal static class BetterLyricsTtml
{
	private static bool Stamp(string? value, out TimeSpan time)
	{
		time = default;
		if (string.IsNullOrWhiteSpace(value))
		{
			return false;
		}
		string[] array = value.Split(':');
		if (array.Length < 1 || array.Length > 3)
		{
			return false;
		}
		if (!double.TryParse(array[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var result) || !double.IsFinite(result) || result < 0.0 || (array.Length > 1 && result >= 60.0))
		{
			return false;
		}
		long result2 = 0L;
		long result3 = 0L;
		if (array.Length >= 2 && (!long.TryParse(array[^2], NumberStyles.None, CultureInfo.InvariantCulture, out result2) || result2 < 0 || (array.Length == 3 && result2 >= 60)))
		{
			return false;
		}
		if (array.Length == 3 && (!long.TryParse(array[0], NumberStyles.None, CultureInfo.InvariantCulture, out result3) || result3 < 0))
		{
			return false;
		}
		double num = (double)result3 * 3600.0 + (double)result2 * 60.0 + result;
		if (num > 10800.0)
		{
			return false;
		}
		time = TimeSpan.FromMilliseconds(Math.Round(num * 1000.0));
		return true;
	}

	private static string? Attr(XElement item, string name)
	{
		return item.Attributes().FirstOrDefault((XAttribute x) => x.Name.LocalName == name)?.Value;
	}

	private static string NormalizeLineText(string value) => Regex.Replace(value, @"\s+", " ").Trim();

	// TTML uses text nodes between timed spans for separators. Preserve them
	// without inventing timestamps or adding spaces between CJK characters.
	private static string[]? TimedTextParts(XElement line, XElement[] leaves)
	{
		var indices = leaves.Select((span, i) => (span, i)).ToDictionary(x => x.span, x => x.i);
		var parts = leaves.Select(_ => new StringBuilder()).ToArray();
		int last = -1;
		foreach (XNode node in line.DescendantNodes())
		{
			if (node is XElement element && indices.TryGetValue(element, out int index))
				last = index;
			else if (node is XText fragment)
			{
				var owner = fragment.Ancestors().FirstOrDefault(indices.ContainsKey);
				if (owner != null) parts[indices[owner]].Append(fragment.Value);
				else
				{
					// Lexical material without time bounds must stay line-only.
					if (!string.IsNullOrWhiteSpace(fragment.Value)) return null;
					if (last >= 0) parts[last].Append(fragment.Value);
				}
			}
		}
		bool previousSpace = true;
		var result = new string[parts.Length];
		for (int i = 0; i < parts.Length; i++)
		{
			var value = new StringBuilder();
			foreach (char c in parts[i].ToString())
			{
				if (char.IsWhiteSpace(c))
				{
					if (!previousSpace) value.Append(' ');
					previousSpace = true;
				}
				else { value.Append(c); previousSpace = false; }
			}
			result[i] = value.ToString();
		}
		return result;
	}

	public static IReadOnlyList<LyricLine> Parse(string? raw, TimeSpan? duration = null)
	{
		if (string.IsNullOrWhiteSpace(raw) || raw.Length > 200000)
		{
			return Array.Empty<LyricLine>();
		}
		try
		{
			using XmlReader reader = XmlReader.Create(new StringReader(raw), new XmlReaderSettings
			{
				DtdProcessing = DtdProcessing.Prohibit,
				XmlResolver = null,
				MaxCharactersInDocument = 220000L,
				IgnoreComments = true
			});
			XDocument xDocument = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
			if (xDocument.Root?.Name.LocalName != "tt")
			{
				return Array.Empty<LyricLine>();
			}
			List<LyricLine> list = new List<LyricLine>();
			foreach (XElement item in from e in xDocument.Descendants()
				where e.Name.LocalName == "p"
				select e)
			{
				if (list.Count >= 1500)
				{
					return Array.Empty<LyricLine>();
				}
				if (!Stamp(Attr(item, "begin"), out var time) || (duration.HasValue && duration.GetValueOrDefault().TotalSeconds > 1.0 && time > duration.Value + TimeSpan.FromSeconds(4L)))
				{
					continue;
				}
				XElement[] array = (from e in item.Descendants()
					where e.Name.LocalName == "span" && !e.Elements().Any((XElement child) => child.Name.LocalName == "span")
					select e).ToArray();
				string text = NormalizeLineText(item.Value);
				string[]? timedText = array.Length > 0 && array.Length <= 70 ? TimedTextParts(item, array) : null;
				if (text.Length == 0 || text.Length > 400)
				{
					continue;
				}
				List<LyricWord> list2 = new List<LyricWord>();
				bool flag = Stamp(Attr(item, "end"), out var time2);
				int num = array.Length;
				bool flag2 = timedText != null && flag && time2 > time;
				if (flag2)
				{
					XElement[] array2 = array;
					TimeSpan time3;
					TimeSpan time4;
					string value;
					for (num = 0; num < array2.Length; list2.Add(new LyricWord(time3, time4, value)), num++)
					{
						XElement xElement = array2[num];
						value = timedText![num];
						if (!string.IsNullOrWhiteSpace(value) && Stamp(Attr(xElement, "begin"), out time3) && Stamp(Attr(xElement, "end"), out time4) && !(time3 < time) && !(time4 <= time3) && !(time4 > time2))
						{
							if (list2.Count <= 0)
							{
								continue;
							}
							if (!(time3 < list2[list2.Count - 1].Start))
							{
								continue;
							}
						}
						flag2 = false;
						break;
					}
					if (flag2 && !string.Equals(string.Concat(list2.Select((LyricWord w) => w.Text)).Trim(), text, StringComparison.Ordinal))
					{
						flag2 = false;
					}
				}
				list.Add(new LyricLine(time, text, flag2 ? list2 : null));
			}
			return list.OrderBy((LyricLine l) => l.Time).DistinctBy((LyricLine l) => l.Time).ToArray();
		}
		catch (XmlException)
		{
			return Array.Empty<LyricLine>();
		}
		catch (InvalidOperationException)
		{
			return Array.Empty<LyricLine>();
		}
	}
}