using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace CharliVision;

public sealed class KaraokeWords
{
	private sealed record WordItem(LyricWord Timing, TextBlock Text, ScaleTransform Scale);

	private readonly WrapPanel _panel;

	private readonly List<WordItem> _items = new List<WordItem>();

	private readonly DropShadowEffect _glow = new DropShadowEffect
	{
		BlurRadius = 3.6,
		Opacity = 0.18,
		ShadowDepth = 0.0
	};

	private readonly GradientStop _sweepFilled = new GradientStop(Colors.White, 0.1);

	private readonly GradientStop _sweepPending = new GradientStop(Colors.Gray, 0.15);

	private readonly GradientStop _sweepStart = new GradientStop(Colors.White, 0.0);

	private readonly GradientStop _sweepEnd = new GradientStop(Colors.Gray, 1.0);

	private readonly LinearGradientBrush _sweep;

	private int _active = -999;

	private int _lastStarted = -999;

	private double _lastScale = 1.0;

	private double _lastProgress = -1.0;

	private SolidColorBrush _pending = Brush(Color.FromRgb(181, 184, 194));

	private SolidColorBrush _past = Brush(Color.FromRgb(236, 240, 247));

	private bool _reducedMotion;

	private AlbumPalette? _lastAppliedTheme;

	private bool _lastAppliedHighContrast;

	private double _glowStrength = 0.54;

	public double SizeScale { get; set; } = 1.0;

	public bool HighContrast { get; set; }

	public double GlowStrength
	{
		get
		{
			return _glowStrength;
		}
		set
		{
			double num = Math.Clamp(value, 0.0, 1.0);
			if (!(Math.Abs(num - _glowStrength) < 0.0001))
			{
				_glowStrength = num;
				_glow.Opacity = VisualGlowOpacity(_glowStrength);
			}
		}
	}

	public int CurrentWordIndex
	{
		get
		{
			if (_active < 0)
			{
				return -1;
			}
			return _active;
		}
	}

	public bool ReducedMotion
	{
		get
		{
			return _reducedMotion;
		}
		set
		{
			_reducedMotion = value;
		}
	}

	internal static double VisualGlowOpacity(double strength)
	{
		return Math.Clamp(strength, 0.0, 1.0) * 0.28;
	}

	public KaraokeWords(WrapPanel panel)
	{
		_panel = panel;
		_sweep = new LinearGradientBrush
		{
			StartPoint = new Point(0.0, 0.0),
			EndPoint = new Point(1.0, 0.0),
			GradientStops = new GradientStopCollection { _sweepStart, _sweepFilled, _sweepPending, _sweepEnd }
		};
	}

	private static SolidColorBrush Brush(Color color)
	{
		SolidColorBrush solidColorBrush = new SolidColorBrush(color);
		solidColorBrush.Freeze();
		return solidColorBrush;
	}

	public bool Setup(LyricLine line)
	{
		Clear();
		IReadOnlyList<LyricWord> words = line.Words;
		if (words == null || words.Count <= 0 || words.Count > 70 || line.Text.Length > 170)
		{
			return false;
		}
		int length = line.Text.Length;
		int num;
		if (length < 70)
		{
			if (length < 25)
			{
				num = 49;
			}
			else
			{
				num = ((length >= 45) ? 34 : 41);
			}
		}
		else
		{
			num = ((length >= 105) ? 25 : 29);
		}
		double num2 = num;
		foreach (LyricWord item in words)
		{
			if (!string.IsNullOrWhiteSpace(item.Text))
			{
				string text = item.Text.Trim();
				if (text.Length != 0)
				{
					double right = (item.Text.EndsWith(" ", StringComparison.Ordinal) ? Math.Max(7.0, num2 * 0.2) : 1.5);
					ScaleTransform scaleTransform = new ScaleTransform(1.0, 1.0);
					TextBlock textBlock = new TextBlock
					{
						Text = text,
						Foreground = _pending,
						Opacity = (HighContrast ? 0.9 : 0.8),
						FontFamily = new FontFamily("Segoe UI Variable Display,Segoe UI"),
						FontWeight = FontWeights.SemiBold,
						FontSize = num2 * Math.Clamp(SizeScale, 0.7, 1.4),
						TextWrapping = TextWrapping.NoWrap,
						Margin = new Thickness(0.0, 0.0, right, 3.0),
						RenderTransform = scaleTransform,
						RenderTransformOrigin = new Point(0.5, 0.5)
					};
					_panel.Children.Add(textBlock);
					_items.Add(new WordItem(item, textBlock, scaleTransform));
				}
			}
		}
		if (_items.Count == 0)
		{
			return false;
		}
		_panel.Visibility = Visibility.Visible;
		_active = -999;
		_lastStarted = -999;
		_lastProgress = -1.0;
		return true;
	}

	public void ApplyTheme(AlbumPalette palette)
	{
		AlbumPalette? lastAppliedTheme = _lastAppliedTheme;
		if (lastAppliedTheme.HasValue)
		{
			AlbumPalette valueOrDefault = lastAppliedTheme.GetValueOrDefault();
			if (valueOrDefault == palette && _lastAppliedHighContrast == HighContrast)
			{
				return;
			}
		}
		_lastAppliedTheme = palette;
		_lastAppliedHighContrast = HighContrast;
		_pending = (HighContrast ? Brush(Color.FromRgb(226, 231, 239)) : Brush(AlbumPalette.Mix(Color.FromRgb(185, 187, 194), palette.Secondary, 0.11)));
		_past = (HighContrast ? Brush(Color.FromRgb(253, 252, 252)) : Brush(AlbumPalette.Mix(Color.FromRgb(247, 246, 246), palette.Highlight, 0.2)));
		Color color = AlbumPalette.Mix(Color.FromRgb(byte.MaxValue, 250, 250), palette.Accent, 0.18);
		Color color2 = AlbumPalette.Mix(Color.FromRgb(byte.MaxValue, byte.MaxValue, byte.MaxValue), palette.Highlight, 0.12);
		_sweepStart.Color = color2;
		_sweepFilled.Color = color;
		_sweepPending.Color = _pending.Color;
		_sweepEnd.Color = _pending.Color;
		_glow.Color = palette.Accent;
		for (int i = 0; i < _items.Count; i++)
		{
			if (i != _active)
			{
				_items[i].Text.Foreground = ((i <= _lastStarted) ? _past : _pending);
			}
		}
	}

	public void Update(TimeSpan position)
	{
		if (_items.Count == 0)
		{
			return;
		}
		int num = -1;
		for (int i = 0; i < _items.Count && _items[i].Timing.Start <= position; i++)
		{
			num = i;
		}
		int num2 = num;
		if (num2 >= 0)
		{
			TimeSpan? end = _items[num2].Timing.End;
			if (end.HasValue)
			{
				TimeSpan valueOrDefault = end.GetValueOrDefault();
				if (position >= valueOrDefault)
				{
					num2 = -1;
				}
			}
		}
		if (num2 != _active || num != _lastStarted)
		{
			_active = num2;
			_lastStarted = num;
			_lastProgress = -1.0;
			for (int j = 0; j < _items.Count; j++)
			{
				WordItem wordItem = _items[j];
				TextBlock text = wordItem.Text;
				Brush foreground;
				if (j == num2)
				{
					foreground = _sweep;
				}
				else
				{
					foreground = ((j <= num) ? _past : _pending);
				}
				text.Foreground = foreground;
				wordItem.Text.Effect = ((j == num2) ? _glow : null);
				double num3;
				if (j == num2)
				{
					num3 = 1.0;
				}
				else if (HighContrast)
				{
					num3 = ((j <= num) ? 0.97 : 0.9);
				}
				else
				{
					num3 = ((j <= num) ? 0.93 : 0.8);
				}
				if (_reducedMotion)
				{
					wordItem.Text.BeginAnimation(UIElement.OpacityProperty, null);
					wordItem.Text.Opacity = num3;
				}
				else if (Math.Abs(wordItem.Text.Opacity - num3) > 0.015)
				{
					DoubleAnimation animation = new DoubleAnimation(num3, TimeSpan.FromMilliseconds((j == num2) ? 55 : 75))
					{
						EasingFunction = new QuadraticEase
						{
							EasingMode = EasingMode.EaseOut
						}
					};
					wordItem.Text.BeginAnimation(UIElement.OpacityProperty, animation);
				}
				if (j != num2)
				{
					wordItem.Scale.ScaleX = 1.0;
					wordItem.Scale.ScaleY = 1.0;
				}
			}
			_lastScale = 1.0;
		}
		if (num2 >= 0)
		{
			WordItem wordItem2 = _items[num2];
			TimeSpan? end = wordItem2.Timing.End;
			int num4;
			if (end.HasValue)
			{
				TimeSpan valueOrDefault2 = end.GetValueOrDefault();
				num4 = ((valueOrDefault2 > wordItem2.Timing.Start) ? 1 : 0);
			}
			else
			{
				num4 = 0;
			}
			bool flag = (byte)num4 != 0;
			double num5;
			if (flag)
			{
				double totalMilliseconds = (wordItem2.Timing.End.Value - wordItem2.Timing.Start).TotalMilliseconds;
				num5 = Math.Clamp((position - wordItem2.Timing.Start).TotalMilliseconds / totalMilliseconds, 0.0, 1.0);
			}
			else
			{
				num5 = 0.5;
			}
			if (!flag || Math.Abs(num5 - _lastProgress) > 0.012)
			{
				_lastProgress = num5;
				double num6 = (flag ? Math.Clamp(0.06 + num5 * 0.91, 0.0, 1.0) : 0.8);
				_sweepFilled.Offset = Math.Clamp(num6 - 0.09, 0.0, 1.0);
				_sweepPending.Offset = Math.Clamp(num6 + 0.09, 0.0, 1.0);
			}
			_glow.Opacity = VisualGlowOpacity(_glowStrength) * (0.75 + 0.25 * Math.Sin(Math.PI * num5));
			double num7;
			if (_reducedMotion)
			{
				num7 = 1.0;
			}
			else
			{
				num7 = (flag ? (1.012 + 0.025 * Math.Sin(Math.PI * Math.Pow(num5, 0.75))) : 1.025);
			}
			if (Math.Abs(num7 - _lastScale) > 0.003)
			{
				_lastScale = num7;
				wordItem2.Scale.ScaleX = num7;
				wordItem2.Scale.ScaleY = num7;
			}
		}
	}

	public void Clear()
	{
		foreach (WordItem item in _items)
		{
			item.Text.Effect = null;
		}
		_items.Clear();
		_panel.Children.Clear();
		_panel.Visibility = Visibility.Collapsed;
		_active = -999;
		_lastStarted = -999;
		_lastProgress = -1.0;
		_lastScale = 1.0;
	}
}
