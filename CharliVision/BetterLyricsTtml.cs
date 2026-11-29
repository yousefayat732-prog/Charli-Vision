using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
			XDocument xDocument = XDocument.Load(reader, LoadOptions.None);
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
				string text = ((array.Length != 0) ? string.Concat(array.Select((XElement x) => x.Value)) : item.Value).Trim();
				if (text.Length == 0 || text.Length > 400)
				{
					continue;
				}
				List<LyricWord> list2 = new List<LyricWord>();
				bool flag = Stamp(Attr(item, "end"), out var time2);
				int num = array.Length;
				bool flag2 = ((num > 0 && num <= 70) & flag) && time2 > time;
				if (flag2)
				{
					XElement[] array2 = array;
					TimeSpan time3;
					TimeSpan time4;
					string value;
					for (num = 0; num < array2.Length; list2.Add(new LyricWord(time3, time4, value)), num++)
					{
						XElement xElement = array2[num];
						value = xElement.Value;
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
