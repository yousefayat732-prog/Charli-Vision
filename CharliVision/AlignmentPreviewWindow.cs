using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CharliVision;

public sealed class AlignmentPreviewWindow : Window
{
	private readonly LocalAlignmentService.Preview _result;

	private readonly MediaPlayer _player = new MediaPlayer();

	private readonly DispatcherTimer _tick = new DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(33L)
	};

	private readonly KaraokeWords _karaoke;

	private readonly WrapPanel _words = new WrapPanel
	{
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center
	};

	private readonly TextBlock _status = new TextBlock();

	private readonly TextBlock _fallback = new TextBlock();

	private readonly Slider _seek = new Slider
	{
		Minimum = 0.0,
		Height = 22.0,
		Margin = new Thickness(18.0, 0.0, 18.0, 0.0)
	};

	private readonly Button _play = new Button
	{
		Content = "▶ Start",
		MinWidth = 95.0,
		Height = 33.0
	};

	private readonly IReadOnlyList<LyricLine> _lines;

	private bool _open;

	private bool _dragging;

	private bool _playback;

	private int _lastLine = int.MinValue;

	internal int CurrentWordIndex => _karaoke.CurrentWordIndex;

	public AlignmentPreviewWindow(LocalAlignmentService.Preview result, AlbumPalette palette)
	{
		AlignmentPreviewWindow alignmentPreviewWindow = this;
		_result = result;
		_lines = result.ToLyricLines();
		Width = 780.0;
		Height = 370.0;
		Title = "CHARLI VISION — Lokale Karaoke-Vorschau";
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		Background = new SolidColorBrush(Color.FromRgb(10, 22, 29));
		Foreground = Brushes.White;
		MinWidth = 580.0;
		MinHeight = 320.0;
		_karaoke = new KaraokeWords(_words)
		{
			GlowStrength = 0.77,
			SizeScale = 0.84
		};
		_karaoke.ApplyTheme(palette);
		_status.FontSize = 12.0;
		_status.Foreground = Brushes.LightSkyBlue;
		_status.TextAlignment = TextAlignment.Center;
		_status.Margin = new Thickness(12.0, 8.0, 12.0, 5.0);
		_status.Text = $"Echte Audioausrichtung · {result.MatchedWords}/{result.SourceWords} zugeordnet · {result.UncertainLines.Count} unsichere Zeilen";
		_fallback.FontSize = 26.0;
		_fallback.FontWeight = FontWeights.SemiBold;
		_fallback.Foreground = Brushes.WhiteSmoke;
		_fallback.TextAlignment = TextAlignment.Center;
		_fallback.TextWrapping = TextWrapping.Wrap;
		_fallback.Visibility = Visibility.Collapsed;
		Grid grid = new Grid
		{
			Margin = new Thickness(18.0, 8.0, 18.0, 10.0)
		};
		grid.Children.Add(_words);
		grid.Children.Add(_fallback);
		StackPanel stackPanel = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			HorizontalAlignment = HorizontalAlignment.Center,
			Margin = new Thickness(12.0, 0.0, 12.0, 15.0)
		};
		_play.Click += (object _, RoutedEventArgs _) =>
		{
			if (!alignmentPreviewWindow._open)
			{
				alignmentPreviewWindow._status.Text = "Audio konnte nicht geöffnet werden. Mit dem Regler prüfen.";
			}
			else
			{
				if (alignmentPreviewWindow._playback)
				{
					alignmentPreviewWindow._player.Pause();
					alignmentPreviewWindow._playback = false;
				}
				else
				{
					alignmentPreviewWindow._player.Play();
					alignmentPreviewWindow._playback = true;
				}
				alignmentPreviewWindow._play.Content = (alignmentPreviewWindow._playback ? "Ⅱ Pause" : "▶ Start");
			}
		};
		_play.Background = new SolidColorBrush(Color.FromRgb(31, 94, 107));
		_play.Foreground = Brushes.White;
		stackPanel.Children.Add(_play);
		TextBlock element = new TextBlock
		{
			Text = "   Position verschieben = wortgenaue Vorschau",
			Foreground = Brushes.LightGray,
			VerticalAlignment = VerticalAlignment.Center,
			FontSize = 11.0
		};
		stackPanel.Children.Add(element);
		Grid grid2 = new Grid
		{
			RowDefinitions = 
			{
				new RowDefinition
				{
					Height = GridLength.Auto
				},
				new RowDefinition
				{
					Height = new GridLength(1.0, GridUnitType.Star)
				},
				new RowDefinition
				{
					Height = GridLength.Auto
				},
				new RowDefinition
				{
					Height = GridLength.Auto
				}
			}
		};
		Grid.SetRow(_status, 0);
		grid2.Children.Add(_status);
		Grid.SetRow(grid, 1);
		grid2.Children.Add(grid);
		Grid.SetRow(_seek, 2);
		grid2.Children.Add(_seek);
		Grid.SetRow(stackPanel, 3);
		grid2.Children.Add(stackPanel);
		Content = grid2;
		_seek.Maximum = Math.Max(500L, result.DurationMs);
		_seek.PreviewMouseDown += (object _, MouseButtonEventArgs _) =>
		{
			alignmentPreviewWindow._dragging = true;
		};
		_seek.PreviewMouseUp += (object _, MouseButtonEventArgs _) =>
		{
			alignmentPreviewWindow._dragging = false;
			if (alignmentPreviewWindow._open)
			{
				alignmentPreviewWindow._player.Position = TimeSpan.FromMilliseconds(alignmentPreviewWindow._seek.Value);
			}
			alignmentPreviewWindow.RenderAt(TimeSpan.FromMilliseconds(alignmentPreviewWindow._seek.Value));
		};
		_seek.ValueChanged += (object _, RoutedPropertyChangedEventArgs<double> _) =>
		{
			if (alignmentPreviewWindow._dragging || !alignmentPreviewWindow._playback)
			{
				alignmentPreviewWindow.RenderAt(TimeSpan.FromMilliseconds(alignmentPreviewWindow._seek.Value));
			}
		};
		_player.MediaOpened += (object? _, EventArgs _) =>
		{
			alignmentPreviewWindow._open = true;
			alignmentPreviewWindow._seek.Maximum = Math.Max(result.DurationMs, alignmentPreviewWindow._player.NaturalDuration.HasTimeSpan ? alignmentPreviewWindow._player.NaturalDuration.TimeSpan.TotalMilliseconds : 0.0);
			alignmentPreviewWindow._status.Text = $"Vorschau bereit · Wortzeiten aus CPU-Alignment · {result.UncertainLines.Count} Zeilen zur Prüfung";
		};
		_player.MediaFailed += (object? _, ExceptionEventArgs e) =>
		{
			alignmentPreviewWindow._open = false;
			alignmentPreviewWindow._status.Text = "Audio-Vorschau fehlgeschlagen: " + (e.ErrorException?.Message ?? "Unbekannt");
		};
		_tick.Tick += (object? _, EventArgs _) =>
		{
			if (alignmentPreviewWindow._playback && alignmentPreviewWindow._open)
			{
				TimeSpan position = alignmentPreviewWindow._player.Position;
				if (!alignmentPreviewWindow._dragging)
				{
					alignmentPreviewWindow._seek.Value = position.TotalMilliseconds;
				}
				alignmentPreviewWindow.RenderAt(position);
				if (position.TotalMilliseconds >= alignmentPreviewWindow._seek.Maximum - 70.0)
				{
					alignmentPreviewWindow._player.Pause();
					alignmentPreviewWindow._playback = false;
					alignmentPreviewWindow._play.Content = "▶ Start";
				}
			}
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			try
			{
				alignmentPreviewWindow._player.Open(new Uri(result.AudioPath, UriKind.Absolute));
			}
			catch (Exception ex)
			{
				alignmentPreviewWindow._status.Text = "Audio-Vorschau nicht verfügbar: " + ex.Message;
			}
			alignmentPreviewWindow._tick.Start();
			alignmentPreviewWindow.RenderAt(TimeSpan.FromMilliseconds(0L));
		};
		Closed += (object? _, EventArgs _) =>
		{
			alignmentPreviewWindow._tick.Stop();
			alignmentPreviewWindow._player.Close();
		};
	}

	internal void RenderAt(TimeSpan position)
	{
		int num = LyricsService.ActiveAt(_lines, position);
		if (num < 0)
		{
			_words.Children.Clear();
			_fallback.Visibility = Visibility.Collapsed;
			_lastLine = int.MinValue;
			return;
		}
		IReadOnlyList<LyricWord> words;
		if (num != _lastLine)
		{
			_lastLine = num;
			_karaoke.Clear();
			LyricLine lyricLine = _lines[num];
			words = lyricLine.Words;
			if (words != null && words.Count > 0 && _karaoke.Setup(lyricLine))
			{
				_fallback.Visibility = Visibility.Collapsed;
				_words.Visibility = Visibility.Visible;
			}
			else
			{
				_words.Visibility = Visibility.Collapsed;
				_fallback.Text = lyricLine.Text;
				_fallback.Visibility = Visibility.Visible;
			}
		}
		words = _lines[num].Words;
		if (words != null && words.Count > 0)
		{
			_words.Visibility = Visibility.Visible;
			_karaoke.Update(position);
		}
	}
}
