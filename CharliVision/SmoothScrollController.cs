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

	private double _lastTime;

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
			else if (!_active)
			{
				_active = true;
				_lastTime = _clock.Elapsed.TotalSeconds;
				CompositionTarget.Rendering += OnRender;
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
		double totalSeconds = _clock.Elapsed.TotalSeconds;
		double num = Math.Clamp(totalSeconds - _lastTime, 0.0, 0.08);
		_lastTime = totalSeconds;
		double num2 = Math.Clamp(_target, 0.0, Math.Max(0.0, _viewer.ScrollableHeight));
		double num3 = num2 - _viewer.VerticalOffset;
		if (Math.Abs(num3) < 0.35 || _viewer.ScrollableHeight < 0.5)
		{
			SetOffset(num2);
			Stop();
		}
		else
		{
			double num4 = 1.0 - Math.Exp((0.0 - num) / 0.065);
			SetOffset(_viewer.VerticalOffset + num3 * num4);
		}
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
