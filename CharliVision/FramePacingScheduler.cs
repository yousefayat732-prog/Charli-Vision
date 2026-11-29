using System;

namespace CharliVision;

public sealed class FramePacingScheduler
{
	private double _nextDue;

	private double _budgetMs;

	public void Reset()
	{
		_nextDue = 0.0;
		_budgetMs = 0.0;
	}

	public bool ShouldUpdate(double monotonicSeconds, double requestedFrameMs)
	{
		if (!double.IsFinite(monotonicSeconds) || !double.IsFinite(requestedFrameMs) || requestedFrameMs <= 0.0)
		{
			return false;
		}
		double num = Math.Clamp(requestedFrameMs, 5.0, 1000.0);
		double num2 = num / 1000.0;
		if (_nextDue <= 0.0 || Math.Abs(_budgetMs - num) > 0.1)
		{
			_nextDue = monotonicSeconds;
			_budgetMs = num;
		}
		double num3 = Math.Min(0.002, num2 * 0.12);
		if (monotonicSeconds + num3 < _nextDue)
		{
			return false;
		}
		_nextDue += num2;
		if (_nextDue < monotonicSeconds)
		{
			_nextDue = monotonicSeconds + Math.Max(0.005, num2 * 0.25);
		}
		return true;
	}
}
