using System;

namespace CharliVision;

internal static class LyricsRecoveryPolicy
{
	public static TimeSpan Delay(int attempt, string? status)
	{
		return TimeSpan.FromSeconds(Math.Min((double)(((status ?? "").Contains("nicht erreichbar", StringComparison.OrdinalIgnoreCase) || (status ?? "").Contains("Rate", StringComparison.OrdinalIgnoreCase) || (status ?? "").Contains("Provider", StringComparison.OrdinalIgnoreCase)) ? 65 : 120) * Math.Pow(2.0, Math.Clamp(attempt - 1, 0, 3)), 300.0));
	}
}
