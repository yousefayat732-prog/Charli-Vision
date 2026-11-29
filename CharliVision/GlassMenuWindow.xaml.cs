using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CharliVision;

public partial class GlassMenuWindow : Window, IComponentConnector
{
	private readonly MainWindow _host;

	private readonly AppSettings _settings;

	private readonly HotkeyManager _keys;

	private readonly SmoothScrollController _scroll;

	private ChromaticTokens _lastTokens;

	private bool _hasTokens;

	private byte _backdropTintAlpha = 89;

	private string _syncScope = "Song";

	private bool _closing;

	private bool _building;

	public GlassMenuWindow(MainWindow host, AppSettings settings, HotkeyManager hotkeys, System.Windows.Point screenAt)
	{
		InitializeComponent();
		_host = host;
		_settings = settings;
		_keys = hotkeys;
		_scroll = new SmoothScrollController(MenuScroller, () => _settings.ReducedMotion);
		System.Drawing.Rectangle workingArea = Screen.FromPoint(new System.Drawing.Point((int)screenAt.X, (int)screenAt.Y)).WorkingArea;
		DpiScale dpi = VisualTreeHelper.GetDpi(host);
		double num = Math.Max(0.5, dpi.DpiScaleX);
		double num2 = Math.Max(0.5, dpi.DpiScaleY);
		double value = screenAt.X / num - Width * 0.34;
		double value2 = screenAt.Y / num2 - Height * 0.43;
		Left = Math.Clamp(value, (double)workingArea.Left / num + 5.0, Math.Max((double)workingArea.Left / num + 5.0, (double)workingArea.Right / num - Width - 5.0));
		Top = Math.Clamp(value2, (double)workingArea.Top / num2 + 5.0, Math.Max((double)workingArea.Top / num2 + 5.0, (double)workingArea.Bottom / num2 - Height - 5.0));
		MaxHeight = Math.Min(786.0, Math.Max(260.0, (double)workingArea.Height / num2 - 16.0));
		Height = MaxHeight;
		Flyout.CustomPopupPlacementCallback = PlaceFlyout;
		OuterShell.SizeChanged += (object _, SizeChangedEventArgs e) =>
		{
			UpdateCornerClip(e.NewSize);
		};
		SourceInitialized += (object? _, EventArgs _) =>
		{
			GlassWindowMaterial.Apply(this, transient: true);
			CaptureBlurredBackdrop();
		};
		_host.ChromaticPaletteChanged += OnChromaticPaletteChanged;
		Loaded += (object _, RoutedEventArgs _) =>
		{
			Rebuild();
			UpdateColors(force: true);
		};
		Closing += (object? _, CancelEventArgs _) =>
		{
			_closing = true;
			Flyout.IsOpen = false;
		};
		Closed += (object? _, EventArgs _) =>
		{
			_closing = true;
			_host.ChromaticPaletteChanged -= OnChromaticPaletteChanged;
			_scroll.Dispose();
			Flyout.IsOpen = false;
		};
		Deactivated += (object? _, EventArgs _) =>
		{
			if (!_closing && !Flyout.IsOpen && IsLoaded)
			{
				Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
				{
					if (!_closing && IsLoaded && !IsActive && !Flyout.IsOpen)
					{
						RequestClose();
					}
				}));
			}
		};
		PreviewKeyDown += (object _, System.Windows.Input.KeyEventArgs e) =>
		{
			if (e.Key == Key.Escape)
			{
				RequestClose();
				e.Handled = true;
			}
			else if (e.Key == Key.Space && !(e.OriginalSource is System.Windows.Controls.Button))
			{
				_host.ExecuteAction(VisionAction.PlayPause);
				e.Handled = true;
			}
		};
	}

	public void ActivateMenu()
	{
		if (WindowState == WindowState.Minimized)
		{
			WindowState = WindowState.Normal;
		}
		Show();
		Activate();
	}

	private void OnChromaticPaletteChanged(ChromaticTokens _)
	{
		UpdateColors();
	}

	private void UpdateColors(bool force = false)
	{
		ChromaticTokens designTokens = _host.DesignTokens;
		System.Windows.Media.Color accent = designTokens.Accent;
		if (force || !_hasTokens || !_lastTokens.Equals(designTokens))
		{
			_lastTokens = designTokens;
			_hasTokens = true;
			Resources["GlassAccent"] = new SolidColorBrush(designTokens.TextActive);
			Resources["GlassAccentSoft"] = new SolidColorBrush(designTokens.HoverSurface);
			Resources["GlassLine"] = new SolidColorBrush(designTokens.GlassBorder);
			Resources["GlassIcon"] = new SolidColorBrush(designTokens.Icon);
			Resources["GlassIconSoft"] = new SolidColorBrush(designTokens.HoverSurface);
			Resources["GlassTextPrimary"] = new SolidColorBrush(designTokens.TextPrimary);
			Resources["GlassTextSecondary"] = new SolidColorBrush(designTokens.TextSecondary);
			Resources["GlassTintBrush"] = new SolidColorBrush(designTokens.GlassSurface);
			GlassTint.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(_backdropTintAlpha, designTokens.GlassSurface.R, designTokens.GlassSurface.G, designTokens.GlassSurface.B));
			if (OuterShell.Effect is DropShadowEffect dropShadowEffect)
			{
				dropShadowEffect.Color = accent;
			}
			if (FlyoutShell.Effect is DropShadowEffect dropShadowEffect2)
			{
				dropShadowEffect2.Color = accent;
			}
		}
	}

	internal void UpdateCornerClip(System.Windows.Size size)
	{
		if (!(size.Width <= 0.0) && !(size.Height <= 0.0))
		{
			RectangleGeometry rectangleGeometry = new RectangleGeometry(new Rect(0.0, 0.0, size.Width, size.Height), 27.0, 27.0);
			rectangleGeometry.Freeze();
			GlassContentGrid.Clip = rectangleGeometry;
		}
	}

	private void CaptureBlurredBackdrop()
	{
		try
		{
			DpiScale dpi = VisualTreeHelper.GetDpi(this);
			int num = (int)Math.Ceiling(Width * dpi.DpiScaleX);
			int num2 = (int)Math.Ceiling(Height * dpi.DpiScaleY);
			if (num > 1400 || num2 > 2000 || num < 200 || num2 < 300)
			{
				return;
			}
			System.Windows.Point point = PointToScreen(new System.Windows.Point(0.0, 0.0));
			using Bitmap bitmap = new Bitmap(num, num2, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
			using (Graphics graphics = Graphics.FromImage(bitmap))
			{
				graphics.CopyFromScreen((int)point.X, (int)point.Y, 0, 0, new System.Drawing.Size(num, num2), CopyPixelOperation.SourceCopy);
			}
			double num3 = 0.0;
			int num4 = 0;
			for (int i = 1; i <= 3; i++)
			{
				for (int j = 1; j <= 3; j++)
				{
					System.Drawing.Color pixel = bitmap.GetPixel(num * j / 4, num2 * i / 4);
					num3 += 0.2126 * (double)(int)pixel.R + 0.7152 * (double)(int)pixel.G + 0.0722 * (double)(int)pixel.B;
					num4++;
				}
			}
			_backdropTintAlpha = (byte)((num3 / (double)num4 > 145.0) ? 138u : 86u);
			UpdateColors(force: true);
			nint hbitmap = bitmap.GetHbitmap();
			try
			{
				BitmapSource bitmapSource = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
				bitmapSource.Freeze();
				Backdrop.Source = bitmapSource;
			}
			finally
			{
				DeleteObject(hbitmap);
			}
		}
		catch (Exception)
		{
			Backdrop.Source = null;
		}
	}

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(nint obj);

	private CustomPopupPlacement[] PlaceFlyout(System.Windows.Size popup, System.Windows.Size target, System.Windows.Point offset)
	{
		if (Flyout.PlacementTarget is FrameworkElement frameworkElement)
		{
			System.Windows.Point point = frameworkElement.PointToScreen(new System.Windows.Point(0.0, 0.0));
			Screen screen = Screen.FromPoint(new System.Drawing.Point((int)point.X, (int)point.Y));
			DpiScale dpi = VisualTreeHelper.GetDpi(frameworkElement);
			double x = ((((double)screen.WorkingArea.Right - point.X) / dpi.DpiScaleX > popup.Width + target.Width + 10.0) ? (target.Width + 5.0) : (0.0 - (popup.Width + 5.0)));
			double val = ((double)screen.WorkingArea.Top - point.Y) / dpi.DpiScaleY + 9.0;
			double val2 = ((double)screen.WorkingArea.Bottom - point.Y) / dpi.DpiScaleY - popup.Height - 9.0;
			double y = Math.Clamp((0.0 - (popup.Height - target.Height)) / 2.0, Math.Min(val, val2), Math.Max(val, val2));
			return new CustomPopupPlacement[1]
			{
				new CustomPopupPlacement(new System.Windows.Point(x, y), PopupPrimaryAxis.Horizontal)
			};
		}
		return new CustomPopupPlacement[1]
		{
			new CustomPopupPlacement(new System.Windows.Point(target.Width + 3.0, 0.0), PopupPrimaryAxis.Horizontal)
		};
	}

	private TextBlock Text(string content, int size = 13, bool bold = false)
	{
		TextBlock textBlock = new TextBlock();
		textBlock.Text = content;
		textBlock.FontSize = size;
		textBlock.FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text,Segoe UI");
		textBlock.FontWeight = (bold ? FontWeights.SemiBold : FontWeights.Normal);
		textBlock.VerticalAlignment = VerticalAlignment.Center;
		textBlock.TextTrimming = TextTrimming.CharacterEllipsis;
		textBlock.SetResourceReference(TextBlock.ForegroundProperty, (size <= 11) ? "GlassTextSecondary" : "GlassTextPrimary");
		return textBlock;
	}

	private void Section(string icon, string label)
	{
		Grid grid = new Grid
		{
			Margin = new Thickness(3.0, 3.0, 0.0, 1.0),
			Height = 19.0
		};
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(1.0, GridUnitType.Star)
		});
		TextBlock textBlock = Text(icon, 13, bold: true);
		textBlock.Foreground = (System.Windows.Media.Brush)Resources["GlassAccent"];
		textBlock.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccent");
		textBlock.Margin = new Thickness(0.0, 0.0, 12.0, 0.0);
		grid.Children.Add(textBlock);
		TextBlock textBlock2 = Text(label.ToUpperInvariant(), 11, bold: true);
		textBlock2.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccent");
		Grid.SetColumn(textBlock2, 1);
		grid.Children.Add(textBlock2);
		Border border = new Border
		{
			Height = 1.0,
			Margin = new Thickness(12.0, 0.0, 0.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center
		};
		border.SetResourceReference(Border.BackgroundProperty, "GlassLine");
		Grid.SetColumn(border, 2);
		grid.Children.Add(border);
		MenuItems.Children.Add(grid);
	}

	private System.Windows.Controls.Button Row(string glyph, string caption, string trailing, Action click, bool? on = null, string? hint = null)
	{
		System.Windows.Controls.Button button = new System.Windows.Controls.Button
		{
			Style = (Style)Resources["MenuRow"],
			ToolTip = hint
		};
		Grid grid = new Grid
		{
			VerticalAlignment = VerticalAlignment.Center
		};
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(36.0)
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(1.0, GridUnitType.Star)
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		Border border = new Border
		{
			Width = 27.0,
			Height = 23.0,
			CornerRadius = new CornerRadius(7.0)
		};
		border.SetResourceReference(Border.BackgroundProperty, "GlassIconSoft");
		TextBlock textBlock = new TextBlock
		{
			Text = glyph,
			FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets,Segoe UI Symbol"),
			FontSize = 16.0,
			TextAlignment = TextAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center
		};
		textBlock.SetResourceReference(TextBlock.ForegroundProperty, "GlassIcon");
		border.Child = textBlock;
		grid.Children.Add(border);
		TextBlock textBlock2 = Text(caption);
		textBlock2.Margin = new Thickness(4.0, 0.0, 7.0, 0.0);
		Grid.SetColumn(textBlock2, 1);
		grid.Children.Add(textBlock2);
		if (on.HasValue)
		{
			Border border2 = new Border
			{
				Width = 38.0,
				Height = 20.0,
				CornerRadius = new CornerRadius(10.0),
				Background = (on.Value ? ((System.Windows.Media.Brush)Resources["GlassAccent"]) : new SolidColorBrush(System.Windows.Media.Color.FromRgb(62, 81, 84))),
				Margin = new Thickness(2.0, 0.0, 4.0, 0.0)
			};
			if (on.Value)
			{
				border2.SetResourceReference(Border.BackgroundProperty, "GlassAccent");
			}
			border2.Child = new Ellipse
			{
				Width = 15.0,
				Height = 15.0,
				Fill = System.Windows.Media.Brushes.White,
				Margin = new Thickness(3.0),
				HorizontalAlignment = (on.Value ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left)
			};
			Grid.SetColumn(border2, 2);
			grid.Children.Add(border2);
		}
		else if (trailing.Length > 0)
		{
			Border border3 = new Border
			{
				CornerRadius = new CornerRadius(10.0),
				Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(75, 30, 58, 61)),
				Padding = new Thickness(7.0, 3.0, 7.0, 3.0),
				Margin = new Thickness(3.0, 0.0, 3.0, 0.0)
			};
			border3.Child = Text(trailing, 10);
			Grid.SetColumn(border3, 2);
			grid.Children.Add(border3);
		}
		button.Content = grid;
		button.Click += (object _, RoutedEventArgs _) =>
		{
			try
			{
				click();
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
			}
		};
		MenuItems.Children.Add(button);
		return button;
	}

	private void Toggle(string glyph, string label, bool selected, Action change, string? tooltip = null)
	{
		Row(glyph, label, "", () =>
		{
			change();
			ApplyAndSave();
			Rebuild();
			UpdateColors(force: true);
		}, selected, tooltip);
	}

	private void Act(string glyph, string label, string right, Action action, bool close = true)
	{
		Row(glyph, label, right, () =>
		{
			if (close)
			{
				RequestClose();
			}
			action();
		});
	}

	private void Sub(string glyph, string label, string right, Action<StackPanel> contents)
	{
		System.Windows.Controls.Button b = null;
		b = Row(glyph, label, right, () =>
		{
			if (b != null)
			{
				Flyout.IsOpen = false;
				Flyout.PlacementTarget = b;
				FlyoutItems.Children.Clear();
				contents(FlyoutItems);
				Flyout.IsOpen = true;
			}
		});
	}

	private void FlyoutHeader(StackPanel panel, string heading, string description)
	{
		TextBlock textBlock = Text(heading, 13, bold: true);
		textBlock.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccent");
		textBlock.Margin = new Thickness(5.0, 3.0, 4.0, 3.0);
		panel.Children.Add(textBlock);
		TextBlock textBlock2 = Text(description, 10);
		textBlock2.Opacity = 0.73;
		textBlock2.TextWrapping = TextWrapping.Wrap;
		textBlock2.Margin = new Thickness(5.0, 0.0, 4.0, 8.0);
		panel.Children.Add(textBlock2);
	}

	private void FlyoutAction(StackPanel panel, string caption, string right, Action doIt)
	{
		System.Windows.Controls.Button button = new System.Windows.Controls.Button
		{
			Style = (Style)Resources["MenuRow"],
			Height = 36.0,
			Margin = new Thickness(1.0, 2.0, 1.0, 2.0)
		};
		DockPanel dockPanel = new DockPanel
		{
			LastChildFill = true
		};
		TextBlock textBlock = Text(right, 11);
		textBlock.Opacity = 0.82;
		DockPanel.SetDock(textBlock, Dock.Right);
		dockPanel.Children.Add(textBlock);
		TextBlock textBlock2 = Text(caption, 12, bold: true);
		textBlock2.Margin = new Thickness(8.0, 0.0, 4.0, 0.0);
		dockPanel.Children.Add(textBlock2);
		button.Content = dockPanel;
		button.Click += (object _, RoutedEventArgs _) =>
		{
			try
			{
				doIt();
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
			}
		};
		panel.Children.Add(button);
	}

	private void FlyoutInfo(StackPanel panel, string title, string detail)
	{
		DockPanel dockPanel = new DockPanel
		{
			Margin = new Thickness(8.0, 5.0, 8.0, 5.0)
		};
		TextBlock textBlock = Text(detail, 10);
		textBlock.Opacity = 0.75;
		DockPanel.SetDock(textBlock, Dock.Right);
		dockPanel.Children.Add(textBlock);
		dockPanel.Children.Add(Text(title, 12));
		panel.Children.Add(dockPanel);
	}

	private void SyncFlyout(StackPanel panel)
	{
		FlyoutHeader(panel, "LYRICS · SYNCHRONISATION", "Echte Zeitstempel · sofortige Korrektur");
		string[] array = new string[3] { "Song", "Global", "Gerät" };
		foreach (string text in array)
		{
			string which = text;
			GlassMenuWindow glassMenuWindow = this;
			StackPanel panel2 = panel;
			string text2 = ((_syncScope == text) ? "● " : "○ ");
			string text3;
			if (text == "Song")
			{
				text3 = "Dieser Song";
			}
			else
			{
				text3 = ((text == "Gerät") ? "Audiogerät" : "Global");
			}
			glassMenuWindow.FlyoutAction(panel2, text2 + text3, $"{_host.SyncOffset(text):+0;-0;0} ms", () =>
			{
				_syncScope = which;
				FlyoutItems.Children.Clear();
				SyncFlyout(FlyoutItems);
			});
		}
		_host.SyncOffset(_syncScope);
		FlyoutAction(panel, "◷  Früher (+50 ms)", "", () =>
		{
			_host.AdjustLyrics(_syncScope, 50);
			FlyoutItems.Children.Clear();
			SyncFlyout(FlyoutItems);
		});
		FlyoutAction(panel, "◷  Später (−50 ms)", "", () =>
		{
			_host.AdjustLyrics(_syncScope, -50);
			FlyoutItems.Children.Clear();
			SyncFlyout(FlyoutItems);
		});
		FlyoutAction(panel, "↺  Zurücksetzen", "", () =>
		{
			_host.ResetLyrics(_syncScope);
			FlyoutItems.Children.Clear();
			SyncFlyout(FlyoutItems);
		});
		FlyoutAction(panel, "Sync-Diagnose kopieren", "›", _host.CopySyncDiagnostics);
		TextBlock textBlock = Text($"Aktiv: {_host.SyncOffset(_syncScope):+0;-0;0} ms", 11);
		textBlock.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccent");
		textBlock.Margin = new Thickness(8.0, 9.0, 2.0, 4.0);
		panel.Children.Add(textBlock);
	}

	private void Rebuild()
	{
		if (_building)
		{
			return;
		}
		_building = true;
		double previousScroll = MenuScroller.VerticalOffset;
		try
		{
			Flyout.IsOpen = false;
			MenuItems.Children.Clear();
			Section("▶", "Wiedergabe");
			Act("\ue768", "Wiedergabe / Pause", HotkeyManager.DisplayBinding(_keys.Binding(VisionAction.PlayPause)), () =>
			{
				_host.ExecuteAction(VisionAction.PlayPause);
			});
			Act("\ue893", "Nächster Titel", HotkeyManager.DisplayBinding(_keys.Binding(VisionAction.Next)), () =>
			{
				_host.ExecuteAction(VisionAction.Next);
			});
			Act("\ue892", "Vorheriger Titel", HotkeyManager.DisplayBinding(_keys.Binding(VisionAction.Previous)), () =>
			{
				_host.ExecuteAction(VisionAction.Previous);
			});
			Sub("\ue767", "Lautstärke", "›", (StackPanel p) =>
			{
				FlyoutHeader(p, "SPOTIFY · LAUTSTÄRKE", "Nur Spotify, keine globale Windows-Lautstärke");
				VisionAction[] array = new VisionAction[3]
				{
					VisionAction.VolumeUp,
					VisionAction.VolumeDown,
					VisionAction.Mute
				};
				foreach (VisionAction visionAction in array)
				{
					VisionAction current = visionAction;
					FlyoutAction(p, HotkeyManager.Label(current), HotkeyManager.DisplayBinding(_keys.Binding(current)), () =>
					{
						_host.ExecuteAction(current);
					});
				}
			});
			Section("♪", "Lyrics & Sync");
			Toggle("\ue753", "Lyrics automatisch suchen", _settings.AutoLyricsSearch, () =>
			{
				_host.SetLyricsAuto(!_settings.AutoLyricsSearch);
			});
			Sub("\ue774", "Automatische Quellenwahl", "›", (StackPanel p) =>
			{
				FlyoutHeader(p, "LYRICS · QUELLEN", "Automatisch, nur erlaubte Schnittstellen");
				FlyoutInfo(p, "LRCLIB", "Word / Line");
				FlyoutInfo(p, "lyrics.ovh", "Nur Lesetext");
				if (_host.HasPlainLyrics)
				{
					FlyoutInfo(p, "Lesetext", "Automatische ruhige Leseführung, keine Zeitmarken");
				}
				FlyoutAction(p, "Erneut suchen", "↻", () =>
				{
					Flyout.IsOpen = false;
					_host.RescanLyrics();
				});
				FlyoutAction(p, "Lyrics-Stil & manuelle Auswahl", "›", () =>
				{
					RequestClose();
					_host.OpenAdvancedSettings("Lyrics");
				});
				FlyoutAction(p, "Synchronisationsdiagnose", "Kopieren", () =>
				{
					_host.CopySyncDiagnostics();
					Flyout.IsOpen = false;
				});
				TextBlock textBlock = Text(_host.LyricsStatus, 10);
				textBlock.Opacity = 0.7;
				textBlock.TextWrapping = TextWrapping.Wrap;
				textBlock.Margin = new Thickness(7.0, 9.0, 4.0, 4.0);
				p.Children.Add(textBlock);
			});
			Sub("\ue823", "Lyrics-Synchronisation", "›", SyncFlyout);
			Section("▦", "Layout");
			Act("\ue7f3", "Position verschieben", "›", _host.PrepareMove);
			Sub("\ue78e", "Größe", "100 %  ›", (StackPanel p) =>
			{
				FlyoutHeader(p, "OVERLAY · GRÖSSE", "Größe sofort übernehmen");
				double[] array = new double[4] { 0.75, 1.0, 1.25, 1.5 };
				foreach (double num in array)
				{
					double selected = num;
					FlyoutAction(p, $"{selected * 100.0:0} %", (_settings.Scale == num) ? "●" : "", () =>
					{
						_settings.Scale = selected;
						ApplyAndSave();
					});
				}
				FlyoutAction(p, "Weitere Layout-Optionen", "›", () =>
				{
					RequestClose();
					_host.OpenAdvancedSettings("Layout");
				});
			});
			Sub("\ue8fd", "Animationsprofil", _settings.RenderProfile + "  ›", (StackPanel p) =>
			{
				FlyoutHeader(p, "ANIMATION", "Leistung und Bewegung");
				string[] array = new string[5] { "Ultra Light", "Balanced", "Smooth", "High Refresh", "Cinematic" };
				foreach (string text in array)
				{
					string chosen = text;
					FlyoutAction(p, text, (_settings.RenderProfile == chosen) ? "●" : "", () =>
					{
						_settings.RenderProfile = chosen;
						ApplyAndSave();
					});
				}
			});
			Section("◈", "Qualität");
			Sub("\ue753", "Vinyl-Qualität", _settings.VinylQuality + "  ›", (StackPanel p) =>
			{
				FlyoutHeader(p, "VINYL-MATERIAL", "Rillenqualität und Reflexion");
				string[] array = new string[3] { "UltraLight", "Balanced", "Cinematic" };
				foreach (string text in array)
				{
					string chosen = text;
					FlyoutAction(p, text, (_settings.VinylQuality == chosen) ? "●" : "", () =>
					{
						_settings.VinylQuality = chosen;
						ApplyAndSave();
					});
				}
			});
			Toggle("\ue722", "Albumcover dreht mit", _settings.CoverRotates, () =>
			{
				_settings.CoverRotates = !_settings.CoverRotates;
			});
			Sub("\ue9d9", "Visualizer-Empfindlichkeit", $"{_settings.AudioSensitivity * 100.0:0} %  ›", (StackPanel p) =>
			{
				FlyoutHeader(p, "FREQUENZRING", "Reale Audiodaten; begrenzte Verstärkung");
				double[] array = new double[5] { 0.5, 0.75, 1.0, 1.5, 2.0 };
				foreach (double num in array)
				{
					double selected = num;
					FlyoutAction(p, $"{selected * 100.0:0} %", (_settings.AudioSensitivity == selected) ? "●" : "", () =>
					{
						_settings.AudioSensitivity = selected;
						ApplyAndSave();
					});
				}
				FlyoutAction(p, "Weitere Visualizer-Optionen", "›", () =>
				{
					RequestClose();
					_host.OpenAdvancedSettings("Design");
				});
			});
			Section("⌨", "Tastenkombinationen");
			Act("\ue765", "Tastenkombinationen anpassen", "›", () =>
			{
				_host.OpenAdvancedSettings("Keys");
			});
			Section("⚙", "App");
			Toggle("\ue770", "Mit Windows starten", _settings.AutoStart, () =>
			{
				_host.SetAutoStart(!_settings.AutoStart);
			});
			Toggle("\ue7f4", "Klickdurchlässig", _settings.ClickThrough, () =>
			{
				_host.SetClickThrough(!_settings.ClickThrough);
			});
			Act("\ue8f2", "Overlay ausblenden", "", _host.HideOverlayFromSettings);
			Act("\ue7e8", "Charli Vision beenden", "", _host.ExitFromSettings);
		}
		finally
		{
			_building = false;
			Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
			{
				MenuScroller.ScrollToVerticalOffset(previousScroll);
			}));
		}
	}

	private void ApplyAndSave()
	{
		_host.ApplyControlSettings();
		SettingsStore.Save(_settings);
	}

	internal void SavePreview(string path)
	{
		if (!IsLoaded)
		{
			throw new InvalidOperationException("Glass menu is not loaded");
		}
		UpdateLayout();
		DpiScale dpi = VisualTreeHelper.GetDpi(this);
		int num = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
		int num2 = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
		if (num < 250 || num2 < 300 || num > 1600 || num2 > 2400)
		{
			throw new InvalidOperationException("Invalid preview dimensions");
		}
		RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(num, num2, 96.0 * dpi.DpiScaleX, 96.0 * dpi.DpiScaleY, PixelFormats.Pbgra32);
		renderTargetBitmap.Render(this);
		PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder();
		pngBitmapEncoder.Frames.Add(BitmapFrame.Create(renderTargetBitmap));
		Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
		using FileStream stream = File.Create(path);
		pngBitmapEncoder.Save(stream);
	}

	internal void CaptureSyncPreview(string path)
	{
		System.Windows.Controls.Button button = MenuItems.Children.OfType<System.Windows.Controls.Button>().FirstOrDefault((System.Windows.Controls.Button b) => b.Content is Grid grid && grid.Children.OfType<TextBlock>().Any((TextBlock t) => t.Text == "Lyrics-Synchronisation"));
		if (button == null)
		{
			throw new InvalidOperationException("Sync row not found");
		}
		button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
		Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, (Action)(() =>
		{
			try
			{
				FlyoutShell.Measure(new System.Windows.Size(300.0, 500.0));
				if (FlyoutShell.ActualWidth < 200.0)
				{
					FlyoutShell.Arrange(new Rect(0.0, 0.0, 270.0, Math.Max(280.0, FlyoutShell.DesiredSize.Height)));
				}
				FlyoutShell.UpdateLayout();
				int pixelWidth = (int)Math.Ceiling(Math.Max(250.0, FlyoutShell.RenderSize.Width));
				int pixelHeight = (int)Math.Ceiling(Math.Max(280.0, FlyoutShell.RenderSize.Height));
				RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96.0, 96.0, PixelFormats.Pbgra32);
				renderTargetBitmap.Render(FlyoutShell);
				PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder
				{
					Frames = { BitmapFrame.Create(renderTargetBitmap) }
				};
				using FileStream stream = File.Create(path);
				pngBitmapEncoder.Save(stream);
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
			}
		}));
	}

	private void RequestClose()
	{
		if (!_closing)
		{
			_closing = true;
			Flyout.IsOpen = false;
			Close();
		}
	}

	private void CloseClicked(object sender, RoutedEventArgs e)
	{
		RequestClose();
	}
}
