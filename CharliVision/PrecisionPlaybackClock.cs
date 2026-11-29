using System;
using System.Diagnostics;

namespace CharliVision;

public sealed class PrecisionPlaybackClock
{
	private long _anchorTicks;

	private double _anchorSeconds;

	private double _durationSeconds;

	private double _rate = 1.0;

	private double _correctionSeconds;

	private double _correctionWindow;

	private bool _playing;

	private bool _valid;

	private double _lastErrorMs;

	private double _sampleAgeMs;

	private DateTimeOffset _lastUpdated;

	public bool Valid => _valid;

	public bool Playing => _playing;

	public TimeSpan Duration => TimeSpan.FromSeconds(_durationSeconds);

	public double Rate => _rate;

	public double LastErrorMs => _lastErrorMs;

	public double SampleAgeMs => _sampleAgeMs;

	internal long PositionRevision { get; private set; }

	public DateTimeOffset LastUpdatedTime => _lastUpdated;

	public static long Stamp()
	{
		return Stopwatch.GetTimestamp();
	}

	public void Reset()
	{
		if (_valid)
		{
			PositionRevision++;
		}
		_valid = false;
		_playing = false;
		_anchorTicks = 0L;
		_anchorSeconds = 0.0;
		_durationSeconds = 0.0;
		_lastErrorMs = 0.0;
		_sampleAgeMs = 0.0;
		_correctionSeconds = 0.0;
		_correctionWindow = 0.0;
		_lastUpdated = DateTimeOffset.MinValue;
	}

	public void Update(PlaybackClock raw, double playbackRate, long observationTicks, DateTimeOffset observationUtc, bool newTrack = false)
	{
		if (!raw.Valid || raw.Duration <= TimeSpan.Zero || double.IsNaN(playbackRate) || double.IsInfinity(playbackRate))
		{
			Reset();
			return;
		}
		bool playing = raw.Playing;
		double num = Math.Clamp(playbackRate, 0.1, 4.0);
		double num2 = raw.Position.TotalSeconds;
		double totalSeconds = (observationUtc - raw.LastUpdated).TotalSeconds;
		_sampleAgeMs = totalSeconds * 1000.0;
		_lastUpdated = raw.LastUpdated;
		bool flag = totalSeconds >= -1.0 && totalSeconds <= 120.0;
		if (playing & flag)
		{
			num2 += Math.Max(0.0, totalSeconds) * num;
		}
		if (playing && !flag && _valid && !newTrack && _playing)
		{
			num2 = EstimateSeconds(observationTicks);
		}
		num2 = Math.Clamp(num2, 0.0, raw.Duration.TotalSeconds);
		double num3 = (_valid ? EstimateSeconds(observationTicks) : num2);
		double num4 = num2 - num3;
		_lastErrorMs = num4 * 1000.0;
		bool num5 = newTrack || !_valid || playing != _playing || Math.Abs(_durationSeconds - raw.Duration.TotalSeconds) > 2.0 || Math.Abs(num4) > 0.34;
		if (newTrack || !_valid || Math.Abs(_durationSeconds - raw.Duration.TotalSeconds) > 2.0 || (playing == _playing && Math.Abs(num4) > 0.34))
		{
			PositionRevision++;
		}
		_correctionSeconds = 0.0;
		_correctionWindow = 0.0;
		if (!num5 & playing)
		{
			_correctionSeconds = num4;
			_correctionWindow = Math.Max(0.18, Math.Abs(num4) / (0.4 * num));
			num2 = num3;
		}
		_anchorTicks = observationTicks;
		_anchorSeconds = num2;
		_durationSeconds = raw.Duration.TotalSeconds;
		_rate = num;
		_playing = playing;
		_valid = true;
	}

	private double EstimateSeconds(long ticks)
	{
		if (!_valid)
		{
			return 0.0;
		}
		double num = Math.Max(0.0, (double)(ticks - _anchorTicks) / (double)Stopwatch.Frequency);
		double num2 = ((_correctionWindow > 0.0) ? (_correctionSeconds * Math.Min(1.0, num / _correctionWindow)) : 0.0);
		return Math.Clamp(_anchorSeconds + (_playing ? (num * _rate + num2) : 0.0), 0.0, _durationSeconds);
	}

	public TimeSpan? Estimated()
	{
		return Estimated(Stamp());
	}

	public TimeSpan? Estimated(long ticks)
	{
		if (!_valid)
		{
			return null;
		}
		return TimeSpan.FromSeconds(EstimateSeconds(ticks));
	}
}
