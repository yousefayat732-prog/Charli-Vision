using System;
using System.Diagnostics;

namespace CharliVision;

public sealed class FramePacingStats
{
	private const int Capacity = 1024;

	private readonly double[] _frameMs = new double[1024];

	private int _count;

	private int _next;

	private long _lastStamp;

	private long _estimatedMisses;

	public int Count => _count;

	public long EstimatedMisses => _estimatedMisses;

	public void Reset()
	{
		_count = 0;
		_next = 0;
		_lastStamp = 0L;
		_estimatedMisses = 0L;
	}

	public void AddFrame(long timestamp, double targetMs)
	{
		if (_lastStamp != 0L && timestamp > _lastStamp)
		{
			double num = (double)(timestamp - _lastStamp) * 1000.0 / (double)Stopwatch.Frequency;
			if (double.IsFinite(num) && num > 0.0 && num <= 5000.0)
			{
				_frameMs[_next] = num;
				_next = (_next + 1) % 1024;
				if (_count < 1024)
				{
					_count++;
				}
				if (targetMs > 0.0 && num > targetMs * 1.6)
				{
					_estimatedMisses += Math.Max(0L, (long)Math.Round(num / targetMs) - 1);
				}
			}
		}
		_lastStamp = timestamp;
	}

	public FramePacingSample GetSample()
	{
		if (_count == 0)
		{
			return new FramePacingSample(0, 0.0, 0.0, 0.0, 0.0, 0.0, _estimatedMisses);
		}
		double[] array = new double[_count];
		Array.Copy(_frameMs, array, _count);
		Array.Sort(array);
		double num = 0.0;
		double[] array2 = array;
		foreach (double num2 in array2)
		{
			num += num2;
		}
		return new FramePacingSample(_count, num / (double)_count, array[Percentile(0.5)], array[Percentile(0.95)], array[Percentile(0.99)], array[^1], _estimatedMisses);
		int Percentile(double fraction)
		{
			return Math.Clamp((int)Math.Ceiling(fraction * (double)_count) - 1, 0, _count - 1);
		}
	}
}
