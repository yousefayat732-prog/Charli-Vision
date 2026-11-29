using System;

namespace CharliVision;

internal static class PlainLyricsNavigator
{
	internal static double Target(double scrollablePixels, TimeSpan? position, TimeSpan duration, double elapsedFallbackSeconds)
	{
		double num = Math.Max(0.0, scrollablePixels);
		if (num < 0.5)
		{
			return 0.0;
		}
		if (position.HasValue)
		{
			TimeSpan valueOrDefault = position.GetValueOrDefault();
			if (duration.TotalSeconds > 20.0)
			{
				double totalSeconds = duration.TotalSeconds;
				double num2 = Math.Min(8.0, totalSeconds * 0.04);
				double num3 = Math.Min(10.0, totalSeconds * 0.05);
				double value = (Math.Max(0.0, valueOrDefault.TotalSeconds) - num2) / Math.Max(1.0, totalSeconds - num2 - num3);
				return num * Math.Clamp(value, 0.0, 1.0);
			}
		}
		return Math.Clamp(Math.Max(0.0, elapsedFallbackSeconds) * 12.0, 0.0, num);
	}

	internal static double Smooth(double current, double target, double max, double elapsedSeconds)
	{
		double num = Math.Max(0.0, max);
		target = Math.Clamp(target, 0.0, num);
		double num2 = target - current;
		if (Math.Abs(num2) > Math.Max(110.0, num * 0.28))
		{
			return target;
		}
		double num3 = Math.Clamp(elapsedSeconds, 0.0, 0.12);
		double num4 = 1.0 - Math.Exp((0.0 - num3) / 0.24);
		return Math.Clamp(current + num2 * num4, 0.0, num);
	}
}
