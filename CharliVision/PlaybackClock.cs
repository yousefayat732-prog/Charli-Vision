using System;

namespace CharliVision;

public sealed record PlaybackClock(TimeSpan Position, TimeSpan Duration, DateTimeOffset LastUpdated, bool Playing, bool Valid)
{
	public TimeSpan? Estimated()
	{
		if (!Valid || Duration <= TimeSpan.Zero)
		{
			return null;
		}
		TimeSpan timeSpan = DateTimeOffset.UtcNow - LastUpdated;
		if (Playing && (timeSpan < TimeSpan.FromSeconds(-3L) || timeSpan > TimeSpan.FromMinutes(2L)))
		{
			return null;
		}
		return TimeSpan.FromTicks(Math.Clamp((Position + (Playing ? TimeSpan.FromSeconds(Math.Max(0.0, timeSpan.TotalSeconds)) : TimeSpan.Zero)).Ticks, 0L, Duration.Ticks));
	}
}
