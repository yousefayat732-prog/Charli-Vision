using System;
using System.Collections.Generic;

namespace CharliVision;

public sealed record LyricResult(IReadOnlyList<LyricLine> Lines, string Status, bool Synchronized, string Source = "Keine", string Quality = "Keine", string? PlainText = null)
{
	public static LyricResult Unavailable(string why)
	{
		return new LyricResult(Array.Empty<LyricLine>(), why, Synchronized: false);
	}
}
