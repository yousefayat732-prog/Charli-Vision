using System;
using System.Collections.Generic;
using System.Linq;

namespace CharliVision;

public sealed class MusicTempoEstimator
{
	private readonly Queue<double> _onsets = new Queue<double>();

	private double _lastSample = double.NaN;

	private double _lastOnset = double.NegativeInfinity;

	private double _lastBass;

	private double _baseline;

	public double? EstimatedBpm { get; private set; }

	public double Confidence { get; private set; }

	public void Reset()
	{
		_onsets.Clear();
		_lastSample = double.NaN;
		_lastOnset = double.NegativeInfinity;
		_lastBass = 0.0;
		_baseline = 0.0;
		EstimatedBpm = null;
		Confidence = 0.0;
	}

	public void Observe(double seconds, ReadOnlySpan<float> bands)
	{
		if (!double.IsFinite(seconds) || bands.Length < 12)
		{
			return;
		}
		double num = 0.0;
		for (int i = 0; i < 12; i++)
		{
			float num2 = bands[i];
			if (float.IsFinite(num2))
			{
				num += (double)Math.Clamp(num2, 0f, 1f);
			}
		}
		num /= 12.0;
		double num3 = (double.IsFinite(_lastSample) ? Math.Clamp(seconds - _lastSample, 0.0, 0.25) : 0.016);
		_lastSample = seconds;
		_baseline += (num - _baseline) * (1.0 - Math.Exp((0.0 - num3) / 0.72));
		bool num4 = num > Math.Max(0.12, _baseline * 1.48) && num - _lastBass > Math.Max(0.038, _baseline * 0.23) && seconds - _lastOnset > 0.29;
		_lastBass = num;
		if (num4)
		{
			_lastOnset = seconds;
			_onsets.Enqueue(seconds);
			while (_onsets.Count > 19)
			{
				_onsets.Dequeue();
			}
			Assess();
		}
		if (seconds - _lastOnset > 5.0 && EstimatedBpm.HasValue)
		{
			EstimatedBpm = null;
			Confidence = 0.0;
		}
	}

	private void Assess()
	{
		if (_onsets.Count < 9)
		{
			return;
		}
		double[] array = _onsets.ToArray();
		double[] array2 = new double[array.Length - 1];
		for (int i = 1; i < array.Length; i++)
		{
			double num = array[i] - array[i - 1];
			if (num < 0.31 || num > 1.2)
			{
				EstimatedBpm = null;
				Confidence = 0.0;
				return;
			}
			array2[i - 1] = num;
		}
		Array.Sort(array2);
		double median = (array2[(array2.Length - 1) / 2] + array2[array2.Length / 2]) * 0.5;
		double[] array3 = array2.Select((double x) => Math.Abs(x - median)).ToArray();
		Array.Sort(array3);
		double num2 = (array3[(array3.Length - 1) / 2] + array3[array3.Length / 2]) * 0.5;
		double num3 = 60.0 / median;
		Confidence = Math.Clamp(1.0 - num2 / Math.Max(0.1, median), 0.0, 1.0);
		EstimatedBpm = ((num3 >= 50.0 && num3 <= 185.0 && Confidence >= 0.86 && array2.Max() - array2.Min() < median * 0.46) ? new double?(Math.Round(num3, 1)) : ((double?)null));
	}

	public static double TargetRpm(double? bpm)
	{
		if (bpm.HasValue)
		{
			double valueOrDefault = bpm.GetValueOrDefault();
			if (double.IsFinite(valueOrDefault))
			{
				return Math.Clamp(33.333 + (valueOrDefault - 110.0) * 0.24, 24.0, 52.0);
			}
		}
		return 33.333;
	}
}
