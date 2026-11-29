using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CharliVision;

public sealed class SmoothScrollController : IDisposable
{
	private readonly ScrollViewer _viewer;

	private readonly Func<bool> _reducedMotion;

	private readonly Stopwatch _clock = Stopwatch.StartNew();

	private double _target;

	private double _motionStart;
    private double _motionFrom;

	private double _lastIssuedOffset;

	private bool _active;

	private bool _disposed;

	private bool _internalScroll;

	public SmoothScrollController(ScrollViewer viewer, Func<bool> reducedMotion)
	{
		_viewer = viewer;
		_reducedMotion = reducedMotion;
		_target = viewer.VerticalOffset;
		_viewer.PreviewMouseWheel += OnWheel;
		_viewer.ScrollChanged += OnScrollChanged;
		_viewer.Unloaded += OnUnloaded;
	}

	private static bool InteractiveChild(DependencyObject? current, DependencyObject limit)
	{
		while (current != null && current != limit)
		{
			if ((current is Slider || current is ScrollBar || current is ComboBox || current is TextBoxBase || current is ListBox) ? true : false)
			{
				return true;
			}
			current = ((current is Visual) ? VisualTreeHelper.GetParent(current) : null);
		}
		return false;
	}

	private void SetOffset(double pixels)
	{
		_lastIssuedOffset = Math.Clamp(pixels, 0.0, Math.Max(0.0, _viewer.ScrollableHeight));
		_internalScroll = true;
		try
		{
			_viewer.ScrollToVerticalOffset(_lastIssuedOffset);
		}
		finally
		{
			_internalScroll = false;
		}
	}

	private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
	{
		if (!_disposed)
		{
			if (!_internalScroll && Math.Abs(e.VerticalChange) > 0.001 && (!_active || !(Math.Abs(_viewer.VerticalOffset - _lastIssuedOffset) < 1.5)))
			{
				Stop();
				_target = _viewer.VerticalOffset;
			}
			_target = Math.Clamp(_target, 0.0, Math.Max(0.0, _viewer.ScrollableHeight));
		}
	}

	private void OnWheel(object sender, MouseWheelEventArgs e)
	{
		if (!_disposed && !(_viewer.ScrollableHeight < 0.5) && e.Delta != 0 && !InteractiveChild(e.OriginalSource as DependencyObject, _viewer))
		{
			double num = Math.Clamp((_active ? _target : _viewer.VerticalOffset) - (double)e.Delta * 0.72, 0.0, _viewer.ScrollableHeight);
			e.Handled = true;
			_target = num;
			if (_reducedMotion())
			{
				Stop();
				SetOffset(num);
			}
			else
            {
                _motionFrom = _viewer.VerticalOffset;
                _motionStart = _clock.Elapsed.TotalSeconds;
                if (!_active)
                {
                    _active = true;
                    CompositionTarget.Rendering += OnRender;
                }
            }
		}
	}

	private void OnRender(object? sender, EventArgs e)
	{
		if (!_active || _disposed)
		{
			return;
		}
		if (!_viewer.IsLoaded)
		{
			Stop();
			return;
		}
		double target = Math.Clamp(_target, 0.0, Math.Max(0.0, _viewer.ScrollableHeight));
        double progress = Math.Clamp((_clock.Elapsed.TotalSeconds - _motionStart) / .22, 0.0, 1.0);
        if (progress >= 1.0 || Math.Abs(target - _viewer.VerticalOffset) < .35)
        {
            SetOffset(target);
            Stop();
            return;
        }
        double eased = 1 - Math.Pow(1 - progress, 3);
        SetOffset(_motionFrom + (target - _motionFrom) * eased);
    }

    public void ResetToTop()
	{
		if (!_disposed)
		{
			Stop();
			_target = 0.0;
			SetOffset(0.0);
		}
	}

	private void OnUnloaded(object sender, RoutedEventArgs e)
	{
		Stop();
	}

	private void Stop()
	{
		if (_active)
		{
			_active = false;
			CompositionTarget.Rendering -= OnRender;
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			Stop();
			_viewer.PreviewMouseWheel -= OnWheel;
			_viewer.ScrollChanged -= OnScrollChanged;
			_viewer.Unloaded -= OnUnloaded;
		}
	}
}
