using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CharliVision;

public partial class SettingsWindow : Window, IComponentConnector
{
	private readonly MainWindow _host;

	private readonly AppSettings _settings;

	private readonly HotkeyManager _hotkeys;

	private readonly DispatcherTimer _saveTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(330L)
	};

	private readonly SmoothScrollController _scroll;

	private readonly bool _suppressPersistenceForQa;

	private VisionAction? _recording;

	private CancellationTokenSource? _alignmentCancel;

	private LocalAlignmentService.Preview? _alignmentPreview;

	private string _alignmentStatus = "Bereit – nur eigene, lokal ausgewählte Dateien";

	private string _alignmentLanguage = "en";
    private string _alignmentTargetKey = "";
    private string _genesisModelStatus = "Modellbestand prüfen, um installierte Modelle und Speicherplatz zu sehen.";

	private TextBlock? _alignmentStatusText;

	private bool _alignmentBusy;

	private string _section = "Playback";

	private ChromaticTokens _lastTokens;

	private bool _hasTokens;

	private byte _glassTintAlpha = 210;

	public SettingsWindow(MainWindow host, AppSettings settings, HotkeyManager hotkeys, bool suppressPersistenceForQa = false)
	{
		InitializeComponent();
		_host = host;
		_settings = settings;
		_hotkeys = hotkeys;
		_suppressPersistenceForQa = suppressPersistenceForQa;
		_scroll = new SmoothScrollController(SettingsScroller, () => _settings.ReducedMotion);
		SourceInitialized += (object? _, EventArgs _) =>
		{
			FitScreenBounds();
			CaptureBackdrop();
		};
		SettingsGlassContent.SizeChanged += (object _, SizeChangedEventArgs e) =>
		{
			if (!(e.NewSize.Width <= 0.0) && !(e.NewSize.Height <= 0.0))
			{
				RectangleGeometry rectangleGeometry = new RectangleGeometry(new Rect(0.0, 0.0, e.NewSize.Width, e.NewSize.Height), 22.0, 22.0);
				rectangleGeometry.Freeze();
				SettingsGlassContent.Clip = rectangleGeometry;
			}
		};
		_host.ChromaticPaletteChanged += OnPaletteChanged;
		_saveTimer.Tick += (object? _, EventArgs _) =>
		{
			_saveTimer.Stop();
			if (!_suppressPersistenceForQa)
			{
				SettingsStore.Save(_settings);
			}
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			ApplyPalette();
			Select("Playback");
			Keyboard.Focus(this);
		};
		Closed += (object? _, EventArgs _) =>
		{
			_alignmentCancel?.Cancel();
			_host.ChromaticPaletteChanged -= OnPaletteChanged;
			_scroll.Dispose();
			_saveTimer.Stop();
			if (!_suppressPersistenceForQa)
			{
				SettingsStore.Save(_settings);
			}
		};
		PreviewKeyDown += KeyPreview;
	}

	internal void SavePreview(string path)
	{
		if (!IsLoaded)
		{
			throw new InvalidOperationException("Settings not loaded");
		}
		UpdateLayout();
		DpiScale dpi = VisualTreeHelper.GetDpi(this);
		int num = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
		int num2 = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
		if (num < 700 || num2 < 500 || num > 1800 || num2 > 1300)
		{
			throw new InvalidOperationException("Invalid preview dimensions");
		}
		RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(num, num2, 96.0 * dpi.DpiScaleX, 96.0 * dpi.DpiScaleY, PixelFormats.Pbgra32);
		renderTargetBitmap.Render(this);
		PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder();
		pngBitmapEncoder.Frames.Add(BitmapFrame.Create(renderTargetBitmap));
		Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new IOException("Missing directory"));
		using FileStream stream = File.Create(path);
		pngBitmapEncoder.Save(stream);
	}

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(nint bitmap);

	private void FitScreenBounds()
	{
		Rectangle workingArea = Screen.FromHandle(new WindowInteropHelper(this).Handle).WorkingArea;
		DpiScale dpi = VisualTreeHelper.GetDpi(this);
		MaxWidth = Math.Max(540.0, (double)(workingArea.Width - 20) / Math.Max(0.5, dpi.DpiScaleX));
		MaxHeight = Math.Max(390.0, (double)(workingArea.Height - 20) / Math.Max(0.5, dpi.DpiScaleY));
		MinWidth = Math.Min(750.0, MaxWidth);
		MinHeight = Math.Min(470.0, MaxHeight);
		Width = Math.Min(1120.0, MaxWidth);
		Height = Math.Min(760.0, MaxHeight);
		Left = (double)workingArea.Left / dpi.DpiScaleX + ((double)workingArea.Width / dpi.DpiScaleX - Width) / 2.0;
		Top = (double)workingArea.Top / dpi.DpiScaleY + ((double)workingArea.Height / dpi.DpiScaleY - Height) / 2.0;
	}

	private void CaptureBackdrop()
	{
		try
		{
			DpiScale dpi = VisualTreeHelper.GetDpi(this);
			int num = (int)Math.Ceiling(Width * dpi.DpiScaleX);
			int num2 = (int)Math.Ceiling(Height * dpi.DpiScaleY);
			if (num < 500 || num2 < 400 || num > 2000 || num2 > 1600)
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
			for (int i = 1; i <= 3; i++)
			{
				for (int j = 1; j <= 3; j++)
				{
					System.Drawing.Color pixel = bitmap.GetPixel(num * j / 4, num2 * i / 4);
					num3 += 0.2126 * (double)(int)pixel.R + 0.7152 * (double)(int)pixel.G + 0.0722 * (double)(int)pixel.B;
				}
			}
			_glassTintAlpha = (byte)((num3 / 9.0 > 145.0) ? 147u : 99u);
			nint hbitmap = bitmap.GetHbitmap();
			try
			{
				BitmapSource bitmapSource = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
				bitmapSource.Freeze();
				GlassBackdrop.Source = bitmapSource;
			}
			finally
			{
				DeleteObject(hbitmap);
			}
		}
		catch (Exception)
		{
			GlassBackdrop.Source = null;
			_glassTintAlpha = 166;
		}
	}

	private void SaveSoon()
	{
		if (!_suppressPersistenceForQa)
		{
			_saveTimer.Stop();
			_saveTimer.Start();
		}
		_host.ApplyControlSettings();
	}

	private void Status(string value, bool warning = false)
	{
		StatusText.Text = value;
		StatusText.Foreground = (warning ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(byte.MaxValue, 194, 134)) : ((System.Windows.Media.Brush)Resources["TextMuted"]));
	}

	private void OnPaletteChanged(ChromaticTokens _)
	{
		ApplyPalette();
	}

	private void ApplyPalette()
	{
		ChromaticTokens designTokens = _host.DesignTokens;
		_ = designTokens.Accent;
		if (!_hasTokens || !_lastTokens.Equals(designTokens))
		{
			_lastTokens = designTokens;
			_hasTokens = true;
			Resources["AccentBrush"] = new SolidColorBrush(designTokens.TextActive);
			Resources["AccentSoft"] = new SolidColorBrush(designTokens.HoverSurface);
			Resources["BorderBrushCustom"] = new SolidColorBrush(designTokens.GlassBorder);
			Resources["TextPrimary"] = new SolidColorBrush(designTokens.TextPrimary);
			Resources["TextSecondary"] = new SolidColorBrush(designTokens.TextSecondary);
			Resources["TextMuted"] = new SolidColorBrush(designTokens.MicroText);
			Resources["IconBrush"] = new SolidColorBrush(designTokens.Icon);
			Resources["GlassSurfaceTint"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(_glassTintAlpha, designTokens.GlassSurface.R, designTokens.GlassSurface.G, designTokens.GlassSurface.B));
			Resources["GlassHeaderSurface"] = GlassWindowMaterial.Header(designTokens);
			Resources["GlassSidebarSurface"] = GlassWindowMaterial.Sidebar(designTokens);
			Resources["GlassFooterSurface"] = GlassWindowMaterial.Footer(designTokens);
			Resources["GlassCardSurface"] = GlassWindowMaterial.Card(designTokens);
			Resources["GlassButtonSurface"] = GlassWindowMaterial.Button(designTokens);
			Resources["GlassIconTile"] = GlassWindowMaterial.IconTile(designTokens);
			Resources["GlassAmbientLight"] = GlassWindowMaterial.Ambient(designTokens);
			Resources["GlassToggleOff"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 72, 83));
		}
	}

	internal void NavigateTo(string section)
	{
		bool flag;
		switch (section)
		{
		case "Playback":
		case "Lyrics":
		case "Layout":
		case "Design":
		case "Keys":
		case "App":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			Select(section);
		}
	}

	private void NavClicked(object sender, RoutedEventArgs e)
	{
		if (sender is System.Windows.Controls.Button { Tag: string tag })
		{
			Select(tag);
		}
	}

	private void Select(string category)
	{
		_recording = null;
		_section = category;
		Dictionary<string, (string, string)> dictionary = new Dictionary<string, (string, string)>
		{
			["Playback"] = ("Wiedergabe", "Spotify lokal steuern, ohne das Overlay zu überladen"),
			["Lyrics"] = ("Lyrics & Synchronisation", "Wortgenau, verlässlich und individuell kalibrierbar"),
			["Layout"] = ("Desktop-Layout", "Größe und Position der minimalistischen Anzeige"),
			["Design"] = ("Animation & Design", "Albumfarben, Vinyl-Material und Visualizer"),
			["Keys"] = ("Tastenkombinationen", "Gezielt registriert und jederzeit änderbar"),
			["App"] = ("Anwendung", "Autostart, Tray und Diagnose")
		};
		SectionTitle.Text = dictionary[category].Item1;
		SectionDescription.Text = dictionary[category].Item2;
		System.Windows.Controls.Button[] array = new System.Windows.Controls.Button[6] { NavPlayback, NavLyrics, NavLayout, NavDesign, NavKeys, NavApp };
		foreach (System.Windows.Controls.Button button in array)
		{
			if (button.Tag as string == category)
			{
				button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "AccentSoft");
				button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "AccentBrush");
			}
			else
			{
				button.Background = System.Windows.Media.Brushes.Transparent;
				button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextPrimary");
			}
		}
		_scroll.ResetToTop();
		SettingsContent.Children.Clear();
		switch (category)
		{
		case "Playback":
			BuildPlayback();
			break;
		case "Lyrics":
			BuildLyrics();
			break;
		case "Layout":
			BuildLayout();
			break;
		case "Design":
			BuildDesign();
			break;
		case "Keys":
			BuildKeys();
			break;
		case "App":
			BuildApp();
			break;
		}
		if (!_settings.ReducedMotion)
		{
			SettingsContent.BeginAnimation(UIElement.OpacityProperty, null);
			SettingsContent.Opacity = 0.75;
			SettingsContent.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.75, 1.0, TimeSpan.FromMilliseconds(125L))
			{
				EasingFunction = new QuadraticEase
				{
					EasingMode = EasingMode.EaseOut
				}
			});
		}
		else
		{
			SettingsContent.BeginAnimation(UIElement.OpacityProperty, null);
			SettingsContent.Opacity = 1.0;
		}
	}

	private TextBlock Text(string value, int size = 13, bool muted = false)
	{
		TextBlock textBlock = new TextBlock();
		textBlock.Text = value;
		textBlock.FontSize = size;
		textBlock.FontWeight = ((size >= 16) ? FontWeights.SemiBold : FontWeights.Normal);
		textBlock.TextWrapping = TextWrapping.Wrap;
		textBlock.VerticalAlignment = VerticalAlignment.Center;
		textBlock.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextSecondary" : "TextPrimary");
		return textBlock;
	}

	private StackPanel Card(string heading, string description)
	{
		StackPanel stackPanel = new StackPanel
		{
			Margin = new Thickness(17.0, 15.0, 17.0, 16.0)
		};
		stackPanel.Children.Add(Text(heading, 16));
		TextBlock textBlock = Text(description, 12, muted: true);
		textBlock.Margin = new Thickness(0.0, 4.0, 0.0, 11.0);
		stackPanel.Children.Add(textBlock);
		Border border = new Border
		{
			CornerRadius = new CornerRadius(14.0),
			Background = (System.Windows.Media.Brush)Resources["GlassCardSurface"],
			BorderBrush = (System.Windows.Media.Brush)Resources["BorderBrushCustom"],
			BorderThickness = new Thickness(1.0),
			Margin = new Thickness(1.0, 0.0, 7.0, 13.0),
			Child = stackPanel
		};
		border.SetResourceReference(Border.BackgroundProperty, "GlassCardSurface");
		border.SetResourceReference(Border.BorderBrushProperty, "BorderBrushCustom");
		SettingsContent.Children.Add(border);
		return stackPanel;
	}

	private System.Windows.Controls.Button Button(string caption, Action execute, string? tooltip = null)
	{
		System.Windows.Controls.Button button = new System.Windows.Controls.Button();
		button.Content = caption;
		button.Style = (Style)Resources["ActionButton"];
		button.ToolTip = tooltip;
		button.Click += (object _, RoutedEventArgs _) =>
		{
			try
			{
				execute();
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
				Status("Aktion fehlgeschlagen – siehe Fehlerlog.", warning: true);
			}
		};
		return button;
	}

	private void Actions(StackPanel parent, params System.Windows.Controls.Button[] buttons)
	{
		WrapPanel wrapPanel = new WrapPanel
		{
			Margin = new Thickness(0.0, 1.0, 0.0, 3.0)
		};
		foreach (System.Windows.Controls.Button element in buttons)
		{
			wrapPanel.Children.Add(element);
		}
		parent.Children.Add(wrapPanel);
	}

	private void Toggle(StackPanel parent, string label, bool value, Action<bool> change, string? note = null)
	{
		System.Windows.Controls.CheckBox checkBox = new System.Windows.Controls.CheckBox
		{
			Content = label,
			IsChecked = value,
			Style = (Style)Resources["AppToggle"]
		};
		checkBox.Checked += (object _, RoutedEventArgs _) =>
		{
			change(obj: true);
			SaveSoon();
		};
		checkBox.Unchecked += (object _, RoutedEventArgs _) =>
		{
			change(obj: false);
			SaveSoon();
		};
		parent.Children.Add(checkBox);
		if (note != null)
		{
			TextBlock textBlock = Text(note, 11, muted: true);
			textBlock.Margin = new Thickness(0.0, -1.0, 0.0, 8.0);
			parent.Children.Add(textBlock);
		}
	}

	private void Slider(StackPanel parent, string label, double value, double min, double max, double step, string units, Action<double> change)
	{
		DockPanel dockPanel = new DockPanel
		{
			Margin = new Thickness(0.0, 8.0, 0.0, 2.0)
		};
		TextBlock current = Text($"{value:0.##}{units}", 12, muted: true);
		DockPanel.SetDock(current, Dock.Right);
		dockPanel.Children.Add(current);
		dockPanel.Children.Add(Text(label));
		parent.Children.Add(dockPanel);
		Slider s = new Slider
		{
			Minimum = min,
			Maximum = max,
			Value = value,
			TickFrequency = step,
			IsSnapToTickEnabled = true,
			Margin = new Thickness(0.0, 3.0, 8.0, 10.0),
			Foreground = (System.Windows.Media.Brush)Resources["AccentBrush"]
		};
		s.ValueChanged += (object _, RoutedPropertyChangedEventArgs<double> _) =>
		{
			current.Text = $"{s.Value:0.##}{units}";
			change(s.Value);
			SaveSoon();
		};
		parent.Children.Add(s);
	}

	private void Choice(StackPanel parent, string title, IEnumerable<(string Display, string Value)> options, string active, Action<string> update)
	{
		TextBlock textBlock = Text(title);
		textBlock.Margin = new Thickness(0.0, 6.0, 0.0, 6.0);
		parent.Children.Add(textBlock);
		WrapPanel wrapPanel = new WrapPanel
		{
			Margin = new Thickness(0.0, 0.0, 0.0, 8.0)
		};
		foreach (var option in options)
		{
			string value = option.Value;
			System.Windows.Controls.Button button = Button(option.Display, () =>
			{
				update(value);
				SaveSoon();
				Select(_section);
			});
			if (value == active)
			{
				button.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "AccentBrush");
				button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "AccentSoft");
			}
			wrapPanel.Children.Add(button);
		}
		parent.Children.Add(wrapPanel);
	}

	private void BuildPlayback()
	{
		StackPanel parent = Card("♫  Spotify-Steuerung", "Die lokale Windows-Mediensitzung steuert Wiedergabe und Titel.");
		VisionAction[][] array = new VisionAction[2][]
		{
			new VisionAction[3]
			{
				VisionAction.Previous,
				VisionAction.PlayPause,
				VisionAction.Next
			},
			new VisionAction[3]
			{
				VisionAction.VolumeDown,
				VisionAction.Mute,
				VisionAction.VolumeUp
			}
		};
		foreach (VisionAction[] source in array)
		{
			Actions(parent, source.Select((VisionAction a) => Button(HotkeyManager.Label(a) + "   ·   " + HotkeyManager.DisplayBinding(_hotkeys.Binding(a)), () =>
			{
				_host.ExecuteAction(a);
			})).ToArray());
		}
		StackPanel parent2 = Card("◉  Minimales Desktop-Overlay", "Die Disc bleibt auf dem Desktop. Andere Anwendungen erscheinen darüber.");
		Actions(parent2, Button("Overlay zeigen / ausblenden", () =>
		{
			_host.ExecuteAction(VisionAction.ToggleOverlay);
		}), Button("Einstellungen offen lassen", () =>
		{
			Status("Das Einstellungsfenster bleibt unabhängig bedienbar.");
		}));
	}

	private void BuildLyrics()
	{
		StackPanel parent = Card("≋  Automatische Lyrics", "LRCLIB bevorzugt echte Wort-/Zeilenzeiten; Plaintext ist separat.");
		Toggle(parent, "Bei jedem Song automatisch suchen", _settings.AutoLyricsSearch, (bool v) =>
		{
			_host.SetLyricsAuto(v);
		});
		Toggle(parent, "Unsynchronisierten Text als Lesetext anzeigen", _settings.PlainLyricsReader, (bool v) =>
		{
			_host.SetPlainReader(v);
		}, "Ohne diese Option bleibt die Karaoke-Fläche bei fehlenden Zeitmarken leer.");
		Actions(parent, Button("Jetzt erneut suchen", () =>
		{
			_host.RescanLyrics();
		}), Button("Andere Versionen finden", () =>
		{
			_host.SearchLyricVersions();
		}), Button("Eigene LRC/TXT importieren", () =>
		{
			_host.ImportLyrics();
		}), Button("Lyrics-Editor öffnen", () =>
		{
			_host.OpenLyricsEditor(this);
		}));
		StackPanel cacheCard = Card("LYRICS CACHE", "Nur automatisch gespeicherte Provider-Ergebnisse. Eigene Lyrics bleiben unberuehrt.");
        Slider(cacheCard, "Speichergrenze", _settings.LyricsCacheLimitMb, 10, 200, 10, " MB", v => _settings.LyricsCacheLimitMb = (int)Math.Round(v));
        Slider(cacheCard, "Maximales Alter", _settings.LyricsCacheDays, 1, 90, 1, " Tage", v => _settings.LyricsCacheDays = (int)Math.Round(v));
        StackPanel stackPanel = Card("AKTUELLE QUELLE", _host.LyricsStatus);
		stackPanel.Children.Add(Text(_host.LyricsQualityDetails, 12, muted: true));
		stackPanel.Children.Add(Text("Quellen: LRCLIB (Word/Line/Plain), lyrics.ovh (Plain), eigene Dateien. YouTube Music ist ohne freigegebenen Lyrics-Zugang nicht aktiviert.", 11, muted: true));
		Actions(stackPanel, Button("Synchronisationsdiagnose kopieren", _host.CopySyncDiagnostics));
		StackPanel stackPanel2 = Card("⏱  Synchronisationskorrektur", "+ zeigt den Text früher an; − zeigt ihn später an. Werte bleiben gespeichert.");
		string[] array = new string[3] { "Song", "Global", "Gerät" };
		foreach (string scope in array)
		{
			_ = scope;
			TextBlock textBlock = Text($"{scope}: {_host.SyncOffset(scope):+0;-0;0} ms");
			textBlock.Margin = new Thickness(0.0, 9.0, 0.0, 5.0);
			stackPanel2.Children.Add(textBlock);
			Actions(stackPanel2, Button("−100 ms", () =>
			{
				_host.AdjustLyrics(scope, -100);
				Select("Lyrics");
			}), Button("−50 ms", () =>
			{
				_host.AdjustLyrics(scope, -50);
				Select("Lyrics");
			}), Button("+50 ms", () =>
			{
				_host.AdjustLyrics(scope, 50);
				Select("Lyrics");
			}), Button("+100 ms", () =>
			{
				_host.AdjustLyrics(scope, 100);
				Select("Lyrics");
			}), Button("Zurücksetzen", () =>
			{
				_host.ResetLyrics(scope);
				Select("Lyrics");
			}));
		}
		StackPanel parent2 = Card("Textdarstellung", "Ganze Zeilen werden synchron zum Song hervorgehoben.");
		Slider(parent2, "Lyrics-Größe", _settings.LyricsScale, 0.7, 1.4, 0.05, "×", (double v) =>
		{
			_settings.LyricsScale = v;
		});
		Choice(parent2, "Textanimation", new[] { ("Klassisch", "Classic"), ("Liquid-Welle", "Liquid"), ("Pulse", "Pulse") }, WordMotionCurve.NormalizeMode(_settings.LyricsAnimationMode), v =>
		{
			_settings.LyricsAnimationMode = v;
			_host.ApplyControlSettings();
		});
		Slider(parent2, "Glow-Intensität", _settings.LyricsGlow, 0.0, 1.0, 0.05, "", (double v) =>
		{
			_settings.LyricsGlow = v;
		});
		Choice(parent2, "Lyrics-Schriftfarbe", new (string Display, string Value)[3] {
			("Automatisch", "Auto"), ("WeiÃŸ", "White"), ("Schwarz", "Black")
		}, LyricsTextColorMode.Normalize(_settings.LyricsTextColor), (string value) => {
			_settings.LyricsTextColor = value;
			_host.ApplyControlSettings();
		});
		parent2.Children.Add(Text("Schwarz fÃ¼r helle HintergrÃ¼nde, WeiÃŸ fÃ¼r dunkle HintergrÃ¼nde. Die Auswahl bleibt gespeichert.", 11, muted: true));
		StackPanel ink = Card("Chromatic Black", "Grauer Wortbereich, beweglicher Albumakzent, tiefschwarze Tinte. Nur im Schwarz-Modus.");
        Toggle(ink,"Farbige Wort\u00fcberg\u00e4nge",_settings.BlackInkTransitions,v=>_settings.BlackInkTransitions=v);
        Slider(ink,"Akzentintensit\u00e4t",_settings.BlackInkAccent*100,0,100,1,"%",v=>_settings.BlackInkAccent=v/100);
        Slider(ink,"Black-Glow",_settings.BlackInkGlow*100,0,100,1,"%",v=>_settings.BlackInkGlow=v/100);
        Slider(ink,"Wortanhebung",_settings.BlackInkLift*100,0,100,1,"%",v=>_settings.BlackInkLift=v/100);
        Slider(ink,"Kontrast inaktiver W\u00f6rter",_settings.BlackInkContrast*100,0,100,1,"%",v=>_settings.BlackInkContrast=v/100);
        ink.Children.Add(BlackInkPreview.Create(_settings,()=>_host.CurrentLyricsAccent));
        Actions(ink,Button("Standardwerte wiederherstellen",()=>{
            _settings.BlackInkTransitions=true;_settings.BlackInkAccent=.72;_settings.BlackInkGlow=.38;
            _settings.BlackInkLift=1;_settings.BlackInkContrast=.5;SaveSoon();Select("Lyrics");
        }));
        StackPanel whiteInk=Card("Chromatic White","Grauer Wortbereich, beweglicher Albumakzent, strahlend weisse Buchstaben. Nur im Weiss-Modus.");
        Toggle(whiteInk,"Farbige Wort\u00fcberg\u00e4nge",_settings.WhiteInkTransitions,v=>_settings.WhiteInkTransitions=v);
        Slider(whiteInk,"Akzentintensit\u00e4t",_settings.WhiteInkAccent*100,0,100,1,"%",v=>_settings.WhiteInkAccent=v/100);
        Slider(whiteInk,"White-Glow",_settings.WhiteInkGlow*100,0,100,1,"%",v=>_settings.WhiteInkGlow=v/100);
        Slider(whiteInk,"Wortanhebung",_settings.WhiteInkLift*100,0,100,1,"%",v=>_settings.WhiteInkLift=v/100);
        Slider(whiteInk,"Kontrast inaktiver W\u00f6rter",_settings.WhiteInkContrast*100,0,100,1,"%",v=>_settings.WhiteInkContrast=v/100);
        whiteInk.Children.Add(BlackInkPreview.Create(_settings,()=>_host.CurrentLyricsAccent,true));
        Actions(whiteInk,Button("Standardwerte wiederherstellen",()=>{
            _settings.WhiteInkTransitions=true;_settings.WhiteInkAccent=.80;_settings.WhiteInkGlow=.55;
            _settings.WhiteInkLift=1;_settings.WhiteInkContrast=.5;SaveSoon();Select("Lyrics");
        }));
        Toggle(parent2, "Smart Contrast (optional)", _settings.SmartBackgroundContrast, v =>
        {
            _settings.SmartBackgroundContrast=v;
        }, "Nur im Auto-Modus: lokale Helligkeit weniger Desktop-Pixel messen. Keine Screenshots, kein Upload. Manuelle Farben haben Vorrang.");
        Toggle(parent2, "Hoher Textkontrast (Barrierefreiheit)", _settings.HighContrastLyrics, (bool v) =>
		{
			_settings.HighContrastLyrics = v;
		}, "Bessere Lesbarkeit vor hellen und dunklen Wallpapers.");
		BuildOmniSection();
        BuildLocalAlignmentSection();
	}

	private bool _omniIndexBusy;
    private string _omniIndexStatus="";
    private CancellationTokenSource? _omniIndexCancel;
    private void BuildOmniSection()
    {
        var card=Card("◈  OMNISYNC · UNIVERSAL LYRICS","Automatische Suche und KI nur mit autorisierten lokalen Audiodateien. Keine Aufnahme von Spotify oder anderen geschützten Streams.");
        Toggle(card,"OMNISYNC aktivieren",_settings.OmniEnabled,v=>{_settings.OmniEnabled=v;if(!v)_host.CancelOmni();else _host.RetryOmni();});
        Toggle(card,"Automatische lokale KI",_settings.OmniAutomaticAi,v=>{
            if(v && System.Windows.MessageBox.Show(this,"Nur eigene oder für KI-Analyse ausdrücklich autorisierte Audiodateien und Begleittexte in den freigegebenen Ordnern verarbeiten?","OMNISYNC",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes){_settings.OmniAutomaticAi=false;Select("Lyrics");return;}
            _settings.OmniAutomaticAi=v;if(v)_host.RetryOmni();else _host.CancelOmni();
        });
        Toggle(card,"Musikindex automatisch aktualisieren",_settings.OmniRefreshIndex,v=>_settings.OmniRefreshIndex=v);
        Toggle(card,"Zusätzliche Online-Wortzeitstempel suchen",_settings.OmniOnlineWordUpgrade,v=>_settings.OmniOnlineWordUpgrade=v);
        Toggle(card,"LRCLIB Netzwerksuche",_settings.OmniLrclib,v=>_settings.OmniLrclib=v);
        Toggle(card,"Better Lyrics Netzwerksuche (Cache)",_settings.OmniBetter,v=>_settings.OmniBetter=v);
        Toggle(card,"lyrics.ovh Netzwerksuche",_settings.OmniOvh,v=>_settings.OmniOvh=v);
        Choice(card,"Sprache für lokale KI",new[]{("Automatisch (Transkription)","auto"),("Deutsch","de"),("English","en"),("Français","fr"),("Español","es"),("Italiano","it"),("العربية","ar")},_settings.OmniLanguage,v=>_settings.OmniLanguage=v);
        var folders=new System.Windows.Controls.ListBox { ItemsSource=_settings.OmniMusicFolders.ToArray(),MaxHeight=115,MinHeight=36 };
        card.Children.Add(folders);
        var status=Text(_omniIndexStatus+" | "+_host.OmniStatus+"\n"+OmniDraftCache.Summary()+"\n"+_host.GetLiveDiagnostics(),12,muted:true);
        status.TextWrapping=TextWrapping.Wrap;card.Children.Add(status);
        Actions(card,Button("Musikordner hinzufügen",()=>{
            var picker=new Microsoft.Win32.OpenFolderDialog{Title="Ordner mit eigenen / autorisierten Audiodateien"};
            if(picker.ShowDialog(this)!=true)return;
            string path=picker.FolderName;
            if(!OmniMusicIndex.SafeFolder(path)||_settings.OmniMusicFolders.Count>=20){Status("Ordner ungültig oder Limit erreicht.",true);return;}
            if(!_settings.OmniMusicFolders.Contains(path,StringComparer.OrdinalIgnoreCase))_settings.OmniMusicFolders.Add(path);
            SaveSoon();Select("Lyrics");BackgroundTask.Observe(RefreshOmniIndex());
        }),Button("Ausgewählten Ordner entfernen",()=>{
            if(folders.SelectedItem is string path){_host.CancelOmni();_settings.OmniMusicFolders.Remove(path);SaveSoon();Select("Lyrics");BackgroundTask.Observe(RefreshOmniIndex());}
        }));
        Actions(card,Button("Index aktualisieren",()=>BackgroundTask.Observe(RefreshOmniIndex())),
            Button("Status prüfen",()=>{_omniIndexStatus="Index: "+OmniMusicIndex.Read().Files.Length+" Dateien";Select("Lyrics");}),
            Button("Aktuellen Song analysieren",()=>_host.RetryOmni()),
            Button("Abbrechen",()=>{_omniIndexCancel?.Cancel();_host.CancelOmni();}));
    }

    private async Task RefreshOmniIndex()
    {
        if(_omniIndexBusy)return;
        _omniIndexBusy=true;using var cts=new CancellationTokenSource();_omniIndexCancel=cts;
        try
        {
            _omniIndexStatus="Indexierung läuft";Status(_omniIndexStatus);
            var roots=_settings.OmniMusicFolders.ToArray();
            var index=await Task.Run(()=>OmniMusicIndex.RefreshAsync(roots,cts.Token),cts.Token);
            _omniIndexStatus=$"{index.Files.Length} passende Metadatensätze · {index.Scanned} geprüft · {index.Errors} Fehler"+(index.Truncated?" · Limit erreicht":"");
            Status(_omniIndexStatus);_host.RetryOmni();
        }
        catch(OperationCanceledException){_omniIndexStatus="Indexierung abgebrochen.";}
        catch(Exception ex){_omniIndexStatus=ex.Message;SettingsStore.Log(ex);}
        finally{_omniIndexBusy=false;_omniIndexCancel=null;if(IsLoaded&&IsVisible)Select("Lyrics");}
    }

    private void BuildLocalAlignmentSection()
	{
		StackPanel stackPanel = Card("◉  GENESIS AI & LYRICS · LOKALE KI-WORTSYNCHRONISATION", "Eigene Audiodateien: Lokale Analyse nur ausdrücklich ausgewählter eigener oder autorisierter Audiodateien. Kein Streaming-Mitschnitt und kein Audio-Upload.");
        Toggle(stackPanel,"GENESIS AI aktivieren",_settings.GenesisEnabled,v=>{_settings.GenesisEnabled=v;Select("Lyrics");});
        Toggle(stackPanel,"Lokale KI-Transkription",_settings.GenesisTranscriptionEnabled,v=>_settings.GenesisTranscriptionEnabled=v);
        Toggle(stackPanel,"KI-Synchronisierung vorhandener Texte",_settings.GenesisAlignmentEnabled,v=>_settings.GenesisAlignmentEnabled=v);
        Choice(stackPanel,"KI-Performance",new[]{("Eco","Eco"),("Balanced","Balanced"),("Maximum Quality","Maximum Quality"),("Gaming","Gaming"),("Automatic","Automatic")},_settings.GenesisProfile,v=>{_settings.GenesisProfile=v;Select("Lyrics");});
        Choice(stackPanel,"Modell",GenesisModelManager.Models.Select(m=>(m,m)),_settings.GenesisModel,v=>_settings.GenesisModel=v);
        Choice(stackPanel,"Inferenz (Transkription)",new[]{("CPU (empfohlen)","cpu"),("CUDA mit CPU-Fallback","cuda")},_settings.GenesisDevice,v=>_settings.GenesisDevice=v);
        Slider(stackPanel,"CPU-Threads",_settings.GenesisThreads,1,4,1,"",v=>_settings.GenesisThreads=(int)v);
        Choice(stackPanel,"Optionale Gesangstrennung",new[]{("Aus","off"),("Bei schwacher Erkennung","auto"),("Immer vergleichen","always")},_settings.GenesisSeparation,v=>_settings.GenesisSeparation=v);
        stackPanel.Children.Add(Text("Hybrid Demucs: optionaler CPU-Vergleich, nur bei lokaler Vorab-Analyse. Konfidenz ist kein Beweis für richtige Lyrics.",12,muted:true));
        Toggle(stackPanel,"Gaming-Schutz",_settings.GenesisGamingProtection,v=>_settings.GenesisGamingProtection=v,"Bricht laufende KI-Jobs bei erkannter fremder Vollbildanwendung ab.");
        Toggle(stackPanel,"KI-Ergebnisse dauerhaft zwischenspeichern",_settings.GenesisUseCache,v=>_settings.GenesisUseCache=v);
        Actions(stackPanel,Button("KI-Runtime installieren",()=>BackgroundTask.Observe(InstallGenesisRuntime())),
            Button("CUDA-Bibliotheken installieren",()=>BackgroundTask.Observe(InstallGenesisCuda())),
            Button("Runtime neu aufbauen",()=>BackgroundTask.Observe(InstallGenesisRuntime(true))),
            Button("Runtime deaktivieren",()=>BackgroundTask.Observe(DeactivateGenesisRuntime())));
        var modelInfo=Text(_genesisModelStatus,12,muted:true);
        modelInfo.TextWrapping=TextWrapping.Wrap;
        stackPanel.Children.Add(modelInfo);
        Actions(stackPanel,Button("Modelle prüfen",()=>BackgroundTask.Observe(RunGenesisModelAction("list",modelInfo))),
            Button("Modell laden / aktualisieren",()=>BackgroundTask.Observe(RunGenesisModelAction("download",modelInfo))),
            Button("Modell entfernen",()=>BackgroundTask.Observe(RunGenesisModelAction("remove",modelInfo))));
		bool flag = LocalAlignmentService.TryGetConfig(out LocalAlignmentService.EnvironmentConfig? _);
		stackPanel.Children.Add(Text(flag ? "Lokale CTC-Engine konfiguriert · WAV / MP3 / FLAC / M4A · CPU-Ausführung" : "Optionale Engine fehlt – normale Lyrics und Spotify funktionieren weiterhin.", 12, muted: true));
		WrapPanel wrapPanel = new WrapPanel
		{
			Margin = new Thickness(0.0, 9.0, 0.0, 7.0)
		};
		(string, string)[] array = new (string, string)[7]
		{
			("Deutsch", "de"),
			("English", "en"),
			("Français", "fr"),
			("Español", "es"),
			("Italiano", "it"), ("العربية", "ar"), ("Auto", "auto")
		};
		for (int i = 0; i < array.Length; i++)
		{
			(string, string) tuple = array[i];
			string item = tuple.Item1;
			string item2 = tuple.Item2;
			string selected = item2;
			System.Windows.Controls.Button button = Button(item, () =>
			{
				_alignmentLanguage = selected;
				Select("Lyrics");
			});
			if (_alignmentLanguage == item2)
			{
				button.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "AccentBrush");
				button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "AccentSoft");
			}
			wrapPanel.Children.Add(button);
		}
		stackPanel.Children.Add(wrapPanel);
		_alignmentStatusText = Text(_alignmentStatus, 12, muted: true);
		_alignmentStatusText.Margin = new Thickness(0.0, 7.0, 0.0, 9.0);
		stackPanel.Children.Add(_alignmentStatusText);
		System.Windows.Controls.Button button2 = Button("Eigene Audiodatei + Text auswählen", () =>
		{
			BackgroundTask.Observe(RunLocalAlignmentAsync());
		}, "Keine Aufnahme oder Verarbeitung von Spotify-Streams.");
		button2.IsEnabled = flag && !_alignmentBusy && _settings.GenesisEnabled && _settings.GenesisAlignmentEnabled && _settings.GenesisProfile!="Gaming";
		System.Windows.Controls.Button button3 = Button("Berechnung abbrechen", () =>
		{
			_alignmentCancel?.Cancel();
		});
		button3.IsEnabled = true;
		var transcribe = Button("KI-Text aus eigener Audiodatei", () => BackgroundTask.Observe(RunLocalAlignmentAsync(true)),
            "Lokale KI-Transkription ohne vorhandenen Text. Ergebnis ist ein Entwurf; nur bereits installierte Modelle.");
        transcribe.IsEnabled=flag && !_alignmentBusy && _settings.GenesisEnabled && _settings.GenesisTranscriptionEnabled && _settings.GenesisProfile!="Gaming";
        var smart=Button("Aktuellen Song mit eigener Audio analysieren",()=>BackgroundTask.Observe(RunLocalAlignmentAsync(false,true)),
            "Verwendet vorhandene Plain-Lyrics oder erstellt einen KI-Entwurf. Keine Streaming-Audioaufnahme.");
        smart.IsEnabled=flag && !_alignmentBusy && _settings.GenesisEnabled && _settings.GenesisProfile!="Gaming";
        var live=Button("Live-KI mit eigener Audiodatei",RunGenesisLive,"Verzögerte Live-Erkennung in überlappenden Abschnitten; separate lokale Wiedergabe.");
        live.IsEnabled=flag && !_alignmentBusy && _settings.GenesisEnabled && _settings.GenesisTranscriptionEnabled && _settings.GenesisProfile!="Gaming";
        Actions(stackPanel, button2, transcribe, smart, live, button3);
		if (_alignmentPreview is not null)
		{
			LocalAlignmentService.Preview alignmentPreview = _alignmentPreview;
			StackPanel parent = Card("ERGEBNIS PRÜFEN — NICHT AUTOMATISCH ÜBERNEHMEN", $"{Path.GetFileName(alignmentPreview.AudioPath)} · {alignmentPreview.MatchedWords}/{alignmentPreview.SourceWords} Wörter · " + (double.IsFinite(alignmentPreview.TextSimilarity) ? $"Text/Audio-Prüfung {alignmentPreview.TextSimilarity:P0} · " : "") + $"{alignmentPreview.UncertainLines.Count} unsichere Zeilen · " + $"{alignmentPreview.Lines.Count} Zeilen. " + "Nicht zugeordnete Stellen enthalten keine künstlichen Wortzeiten.");
			Actions(parent, Button("Audio + Karaoke-Vorschau öffnen", () =>
			{
				OpenAlignmentPreview();
			}), Button("Enhanced LRC exportieren", () =>
			{
				ExportLocalAlignment();
			}), Button(alignmentPreview.IsTranscription?"KI-Entwurf im Editor prüfen":"Für aktuellen Titel bestätigen", () =>
			{
				SaveAlignmentToCurrentSong();
			}));
		}
	}

	private void RunGenesisLive()
    {
        if(_alignmentBusy || !_settings.GenesisEnabled || !_settings.GenesisTranscriptionEnabled || _settings.GenesisProfile=="Gaming")return;
        var dialog=new Microsoft.Win32.OpenFileDialog{Title="Eigene, autorisierte Audiodatei für Live-KI",Filter="Audio|*.wav;*.mp3;*.flac;*.m4a;*.aac;*.ogg",CheckFileExists=true};
        if(dialog.ShowDialog(this)!=true)return;
        if(System.Windows.MessageBox.Show(this,"Die gewählte Datei wird lokal abgespielt. Bitte andere Musik vorher pausieren. Fortfahren?","GENESIS Live-KI",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        _alignmentBusy=true;
        try{new GenesisLiveWindow(dialog.FileName,_alignmentLanguage,GenesisOptions.From(_settings),_host.ActivePalette){Owner=this}.ShowDialog();}
        finally{_alignmentBusy=false;if(IsLoaded&&IsVisible)Select("Lyrics");}
    }

    private async Task InstallGenesisRuntime(bool repair=false)
    {
        if(_alignmentBusy)return;
        if(!repair&&LocalAlignmentService.TryGetConfig(out _)){Status("Eine funktionierende Runtime ist bereits konfiguriert.");return;}
        if(System.Windows.MessageBox.Show(this,"Python und KI-Pakete sowie zwei Sprachmodelle lokal installieren? Mehrere GB Download und Speicher sind erforderlich.","GENESIS Setup",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CharliVision.Renaissance.Data","GenesisRuntime-"+Guid.NewGuid().ToString("N"));
        string config=Path.Combine(SettingsStore.DirectoryPath,"alignment-engine.json");
        _alignmentBusy=true;using var cts=new CancellationTokenSource();_alignmentCancel=cts;
        try
        {
            _host.CancelOmni();
            await GenesisJobs.Run(new GenesisOptions(GamingProtection:false),async ct=>
            {
                string staged=config+".candidate-"+Guid.NewGuid().ToString("N");
                try
                {
                    await GenesisRuntimeInstaller.InstallAsync(root,staged,new Progress<string>(s=>Status(s)),ct);
                    await Task.Run(()=>GenesisRuntimeInstaller.ActivateConfig(staged,config),ct);
                    return true;
                }
                finally{if(File.Exists(staged))File.Delete(staged);}
            },cts.Token);
            Status("KI-Runtime installiert.");
        }
        catch(OperationCanceledException){Status("Setup abgebrochen.");}
        catch(Exception ex){Status(ex.Message,true);SettingsStore.Log(ex);}
        finally{_alignmentBusy=false;_alignmentCancel=null;if(IsLoaded&&IsVisible)Select("Lyrics");}
    }

    private async Task DeactivateGenesisRuntime()
    {
        if(_alignmentBusy)return;
        if(System.Windows.MessageBox.Show(this,"KI-Runtime deaktivieren? Dateien und Modelle werden zur Wiederherstellung behalten.","GENESIS",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        _host.CancelOmni();_alignmentBusy=true;
        try
        {
            await GenesisJobs.Run(new GenesisOptions(GamingProtection:false),ct=>Task.Run(()=>
            {
                string path=Path.Combine(SettingsStore.DirectoryPath,"alignment-engine.json");
                if(File.Exists(path))File.Move(path,path+".disabled-"+Guid.NewGuid().ToString("N"));
                return true;
            },ct),CancellationToken.None);
            _settings.GenesisEnabled=false;SaveSoon();Status("Runtime deaktiviert. Modelle und Konfiguration sind gesichert.");
        }
        catch(Exception ex){Status(ex.Message,true);SettingsStore.Log(ex);}
        finally{_alignmentBusy=false;if(IsLoaded&&IsVisible)Select("Lyrics");}
    }

    private async Task InstallGenesisCuda()
    {
        if(_alignmentBusy)return;
        if(!LocalAlignmentService.TryGetConfig(out var env)||env==null){Status("Zuerst KI-Runtime installieren.",true);return;}
        if(System.Windows.MessageBox.Show(this,"Optionale NVIDIA CUDA-12-Bibliotheken herunterladen (ca. 1 GB)? Keine Treiberänderung.","GENESIS GPU",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CharliVision.Renaissance.Data","GenesisCuda12");
        if(Directory.Exists(root)){Status("CUDA-Verzeichnis bereits vorhanden. GPU-Inferenz muss separat getestet werden.");return;}
        _alignmentBusy=true;using var cts=new CancellationTokenSource();_alignmentCancel=cts;
        try
        {
            await GenesisRuntimeInstaller.RunCudaSetup(env.Python,root,new Progress<string>(s=>Status(s)),cts.Token);
            Status("CUDA-Bibliotheken installiert. GPU-Verarbeitung wird erst nach erfolgreicher Inferenz bestätigt.");
        }
        catch(OperationCanceledException){Status("CUDA-Setup abgebrochen.");}
        catch(Exception ex){Status(ex.Message,true);SettingsStore.Log(ex);}
        finally{_alignmentBusy=false;_alignmentCancel=null;if(IsLoaded&&IsVisible)Select("Lyrics");}
    }

    private async Task RunGenesisModelAction(string action,TextBlock info)
    {
        if(_alignmentBusy)return;
        string model=_settings.GenesisModel;
        if(action!="list" && model=="auto"){Status("Bitte ein konkretes Modell auswählen.",true);return;}
        if(action=="remove" && System.Windows.MessageBox.Show(this,"Dieses lokale Modell entfernen? Bestehende Lyrics bleiben erhalten.","Modell entfernen",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        if(action=="download" && System.Windows.MessageBox.Show(this,"Modell aus dem öffentlichen Modell-Repository herunterladen und prüfen? Je nach Modell werden bis zu mehrere GB benötigt.","GENESIS Modell",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        _alignmentBusy=true;_alignmentCancel?.Dispose();using var cts=new CancellationTokenSource();_alignmentCancel=cts;
        _genesisModelStatus="Modellverwaltung läuft ...";info.Text=_genesisModelStatus;
        try
        {
            var options=GenesisOptions.From(_settings);
            if(action=="list")options=options with {Profile="Balanced",GamingProtection=false};
            _genesisModelStatus=await GenesisModelManager.RunAsync(action,model,options,new Progress<string>(s=>{_genesisModelStatus=s;info.Text=s;}),cts.Token);
        }
        catch(OperationCanceledException){_genesisModelStatus="Modelloperation abgebrochen.";}
        catch(Exception ex){_genesisModelStatus=ex.Message;SettingsStore.Log(ex);}
        finally{_alignmentBusy=false;_alignmentCancel=null;info.Text=_genesisModelStatus;if(IsLoaded&&IsVisible)Select("Lyrics");}
    }

    private async Task RunLocalAlignmentAsync(bool transcribe = false,bool smart=false)
	{
		if (_alignmentBusy)
		{
			return;
		}
		if(!_settings.GenesisEnabled || _settings.GenesisProfile=="Gaming")return;
        string target=_host.CurrentSongKeyForAi;
        string plain=smart?_host.CurrentPlainLyricsForAi:"";
        if(smart)
        {
            if(string.IsNullOrEmpty(target)){Status("Zuerst einen Song abspielen.",true);return;}
            if(_host.CurrentLyricsQualityForAi is "Word" or "Line"){Status("Synchronisierte Lyrics sind bereits vorhanden; keine unnötige KI-Analyse.",true);return;}
            transcribe=string.IsNullOrWhiteSpace(plain);
        }
        if(transcribe&&!_settings.GenesisTranscriptionEnabled || !transcribe&&!_settings.GenesisAlignmentEnabled){Status("Diese KI-Funktion ist deaktiviert.",true);return;}
        if(!transcribe && _alignmentLanguage is "auto" or "ar"){Status("Forced Alignment: bitte Deutsch, Englisch, Französisch, Spanisch oder Italienisch wählen.",true);return;}
        Microsoft.Win32.OpenFileDialog openFileDialog = new Microsoft.Win32.OpenFileDialog
		{
			Title = "Eigene, rechtmäßig nutzbare Audiodatei auswählen",
			Filter = transcribe ? "Audio (WAV, MP3, FLAC, M4A, AAC, OGG)|*.wav;*.mp3;*.flac;*.m4a;*.aac;*.ogg" : "Audio (WAV, MP3, FLAC, M4A)|*.wav;*.mp3;*.flac;*.m4a",
			CheckFileExists = true,
			Multiselect = false
		};
		if (openFileDialog.ShowDialog(this) != true)
		{
			return;
		}
		Microsoft.Win32.OpenFileDialog openFileDialog2 = new Microsoft.Win32.OpenFileDialog
		{
			Title = "Dazugehörigen eigenen Liedtext auswählen",
			Filter = "Eigene Lyrics (TXT oder LRC)|*.txt;*.lrc",
			CheckFileExists = true,
			Multiselect = false
		};
		if (!transcribe && !smart && openFileDialog2.ShowDialog(this) != true)
		{
			return;
		}
		_alignmentTargetKey=target;
        _alignmentBusy = true;
		_alignmentPreview = null;
		_alignmentCancel?.Dispose();
		_alignmentCancel = new CancellationTokenSource();
		_alignmentStatus = "Vorbereitung der lokalen Audioausrichtung ...";
		Select("Lyrics");
		string fileName = openFileDialog.FileName;
		string fileName2 = openFileDialog2.FileName;
        string? ownTemp=null;
		CancellationTokenSource current = _alignmentCancel;
		Progress<string> progress = new Progress<string>((string value) =>
		{
			_alignmentStatus = value;
			if (_alignmentStatusText != null)
			{
				_alignmentStatusText.Text = value;
			}
		});
		try
		{
			if(smart && !transcribe)
            {
                ownTemp=Path.Combine(Path.GetTempPath(),"charlivision-genesis-"+Guid.NewGuid().ToString("N")+".txt");
                await File.WriteAllTextAsync(ownTemp,plain,current.Token);
                fileName2=ownTemp;
            }
            var options=GenesisOptions.From(_settings);
            _alignmentPreview = transcribe
                ? await GenesisTranscription.RunAsync(fileName, _alignmentLanguage, progress, current.Token,options)
                : await GenesisJobs.Run(options,ct=>Task.Run(()=>LocalAlignmentService.AlignAsync(fileName,fileName2,_alignmentLanguage,progress,ct),ct),current.Token);
			_alignmentStatus = (_alignmentPreview.IsTranscription ? "KI-Entwurf: " : "Audioausrichtung: ") + _alignmentPreview.MatchedWords + " zeitlich zugeordnete Wörter. Ergebnis zuerst prüfen."
                + (_alignmentPreview.IsTranscription ? $" Modell: {_alignmentPreview.ModelName} / {_alignmentPreview.InferenceDevice}. Unsichere Zeilen: {_alignmentPreview.UncertainLines.Count}" : "");
		}
		catch (OperationCanceledException)
		{
			_alignmentStatus = "Lokale Ausrichtung abgebrochen.";
		}
		catch (Exception ex2)
		{
			_alignmentStatus = "Lokale Ausrichtung fehlgeschlagen: " + ex2.Message;
			SettingsStore.Log(ex2);
		}
		finally
		{
			try{if(ownTemp!=null && File.Exists(ownTemp))File.Delete(ownTemp);}catch(IOException ex){SettingsStore.Log(ex);}
            _alignmentBusy = false;
			if (_alignmentCancel == current)
			{
				_alignmentCancel = null;
			}
			current.Dispose();
			if (IsLoaded && IsVisible)
			{
				Select("Lyrics");
			}
		}
	}

	private void OpenAlignmentPreview()
	{
		if (_alignmentPreview is not null)
		{
			AlignmentPreviewWindow alignmentPreviewWindow = new AlignmentPreviewWindow(_alignmentPreview, _host.ActivePalette);
			alignmentPreviewWindow.Owner = this;
			alignmentPreviewWindow.Show();
		}
	}

	private void ExportLocalAlignment()
	{
		if (_alignmentPreview is not null)
		{
			Microsoft.Win32.SaveFileDialog saveFileDialog = new Microsoft.Win32.SaveFileDialog
			{
				Title = "Ungeprüften lokalen KI-Entwurf exportieren",
				FileName = Path.GetFileNameWithoutExtension(_alignmentPreview.AudioPath) + ".lrc",
				Filter = "Enhanced LRC (Wortzeiten)|*.lrc|Lyricsfile YAML|*.yaml",
				AddExtension = true
			};
			if (saveFileDialog.ShowDialog(this) == true)
			{
				string contents = (Path.GetExtension(saveFileDialog.FileName).Equals(".yaml", StringComparison.OrdinalIgnoreCase) ? _alignmentPreview.ToLyricsfile() : _alignmentPreview.ToEnhancedLrc());
				File.WriteAllText(saveFileDialog.FileName, contents, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
				Status("Ungeprüften KI-Entwurf exportiert. Die Audio-Datei bleibt unverändert.");
			}
		}
	}

	private void SaveAlignmentToCurrentSong()
	{
		if (_alignmentPreview is null)
		{
			return;
		}
		if (_alignmentPreview.IsTranscription)
        {
            if(!_host.ReviewGenesisLyrics(_alignmentTargetKey,_alignmentPreview,this))
                Status("KI-Entwurf kann nicht zugeordnet werden: anderer Song, Dauer, vorhandene Wort-Lyrics oder offener Editor/Entwurf. Export bleibt möglich.",true);
            else Status("KI-Entwurf im Editor prüfen und ausdrücklich speichern.");
            return;
        }
        if(string.IsNullOrWhiteSpace(_alignmentTargetKey) || _host.CurrentSongKeyForAi!=_alignmentTargetKey ||
            (_host.CurrentDurationForAi is double ms && Math.Abs(ms-_alignmentPreview.DurationMs)>5000))
        {
            Status("Song oder Audiodauer stimmt nicht mit der ursprünglichen Analyse überein.",true);
            return;
        }
        if(_host.CurrentLyricsQualityForAi=="Word"){Status("Vorhandene hochwertige Wort-Lyrics bleiben erhalten.",true);return;}
        string currentTrackForAlignment = _host.CurrentTrackForAlignment;
		if (string.IsNullOrWhiteSpace(currentTrackForAlignment))
		{
			Status("Kein gültiger Spotify-Song für die Zuordnung erkannt.", warning: true);
		}
		else if (System.Windows.MessageBox.Show(this, "Sind die gewählte eigene Aufnahme und der eigene Text wirklich dieselbe Songversion wie der aktuell erkannte Titel?\n\n" + currentTrackForAlignment + "\n\nNur bei Übereinstimmung speichern.", "Wortzeiten zu Spotify-Titel zuordnen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
		{
			if (_host.ReviewGenesisLyrics(_alignmentTargetKey, _alignmentPreview, this))
			{
				Status("Audioausrichtung im Editor prüfen und ausdrücklich speichern. Unsichere Wortzeiten nicht übernehmen.");
			}
			else
			{
				Status("Entwurf kann nicht geöffnet werden. Vorhandene Lyrics oder Editor bleiben erhalten.", warning: true);
			}
		}
	}

	private void BuildLayout()
	{
		StackPanel parent = Card("▦  Größe und Abstände", "Änderungen gelten sofort für das Desktop-Overlay.");
		Slider(parent, "Gesamte Größe", _settings.Scale, 0.65, 1.65, 0.05, "×", (double v) =>
		{
			_settings.Scale = v;
		});
		Slider(parent, "Vinyl-Größe", _settings.VinylScale, 0.7, 1.15, 0.05, "×", (double v) =>
		{
			_settings.VinylScale = v;
		});
		Slider(parent, "Abstand zu Lyrics", _settings.LyricsSpacing, 0.0, 70.0, 5.0, " px", (double v) =>
		{
			_settings.LyricsSpacing = v;
		});
		StackPanel parent2 = Card("⌖  Desktop und Monitore", "Das Overlay bleibt vor Wallpaper Engine, aber hinter normalen Fenstern.");
		Toggle(parent2, "Position sperren", _settings.PositionLocked, (bool v) =>
		{
			_settings.PositionLocked = v;
		});
		Toggle(parent2, "Klickdurchlässig (Steuerung über Tray/Hotkeys)", _settings.ClickThrough, (bool v) =>
		{
			_host.SetClickThrough(v);
		});
		Actions(parent2, Button("Position auf dem Desktop verschieben", () =>
		{
			_host.PrepareMove();
			Status("Auf die Disc klicken und ziehen. Einstellungen können geschlossen werden.");
		}));
		int num = 0;
		Screen[] allScreens = Screen.AllScreens;
		foreach (Screen screen in allScreens)
		{
			int selected = num++;
			Actions(parent2, Button($"Monitor {selected + 1} · {screen.Bounds.Width}×{screen.Bounds.Height}" + (screen.Primary ? " (Hauptmonitor)" : ""), () =>
			{
				_host.MoveToMonitor(selected);
				Status("Overlay auf Monitor " + (selected + 1) + " verschoben.");
			}));
		}
	}

	private void BuildDesign()
	{
		StackPanel parent = Card("◈  Adaptive Albumfarben", "Menü, Schalter, Glasränder, Vinyl und Lyrics folgen dem Albumcover.");
		Toggle(parent, "Automatische Albumfarben aktivieren", _settings.AlbumColorsEnabled, (bool v) =>
		{
			_settings.AlbumColorsEnabled = v;
		}, "Ohne Musik wird eine neutrale dunkel-silberne Palette verwendet.");
		Toggle(parent, "Weiche Lyrics-Atmosphäre", _settings.LyricsAtmosphereEnabled, (bool v) =>
		{
			_settings.LyricsAtmosphereEnabled = v;
		});
		Slider(parent, "Atmosphäre-Intensität", _settings.LyricsAtmosphereStrength, 0.0, 0.65, 0.05, "", (double v) =>
		{
			_settings.LyricsAtmosphereStrength = v;
		});
		StackPanel parent2 = Card("◎  Vinyl-Material", "Feine Rillen und hochwertige Reflexionen aus dem vorhandenen Renderer.");
		Choice(parent2, "Qualitätsprofil", new (string, string)[3]
		{
			("Ultra Light", "UltraLight"),
			("Balanced", "Balanced"),
			("Cinematic", "Cinematic")
		}, _settings.VinylQuality, (string v) =>
		{
			_settings.VinylQuality = v;
		});
		Toggle(parent2, "Vinyl-Disc drehen", _settings.VinylRotationEnabled, (bool v) =>
		{
			_settings.VinylRotationEnabled = v;
		});
		Slider(parent2, "Grundgeschwindigkeit", _settings.VinylBaseRpm, 24.0, 52.0, 0.5, " RPM", (double v) =>
		{
			_settings.VinylBaseRpm = v;
		});
		Toggle(parent2, "Musikadaptive Drehzahl (bei zuverlässigem Takt)", _settings.AdaptiveVinylTempoEnabled, (bool v) =>
		{
			_settings.AdaptiveVinylTempoEnabled = v;
		}, "Echte lokale Audioimpulse, kein erfundener BPM-Wert; sonst feste Grundgeschwindigkeit.");
		Toggle(parent2, "Albumcover dreht mit", _settings.CoverRotates, (bool v) =>
		{
			_settings.CoverRotates = v;
		});
		Toggle(parent2, "Mittelloch: echter transparenter Desktop-Hintergrund", _settings.VinylCenterTransparent, (bool v) =>
		{
			_settings.VinylCenterTransparent = v;
		}, "Aus = dunkler Vinyl-Mittelpunkt. Das Albumcover bleibt erhalten.");
		StackPanel parent3 = Card("≋  Audio-Visualizer", "Echte WASAPI-Frequenzdaten mit begrenzter Verstärkung.");
        Toggle(parent3, "HYPER PULSE", _settings.HyperPulseEnabled, v => _settings.HyperPulseEnabled = v,
            "Kraftvolle, frequenzgetrennte Audioimpulse. Aus = bisherige weiche Audio-Bewegung. Reduzierte Bewegung hat Vorrang.");
		Slider(parent3, "Empfindlichkeit", _settings.AudioSensitivity, 0.5, 2.5, 0.1, "×", (double v) =>
		{
			_settings.AudioSensitivity = v;
		});
		Slider(parent3, "Glättung", _settings.AudioSmoothing, 0.5, 2.5, 0.1, "×", (double v) =>
		{
			_settings.AudioSmoothing = v;
		});
		Choice(parent3, "Animationsprofil", new (string, string)[6]
		{
			("Ultra Light", "Ultra Light"),
			("Balanced", "Balanced"),
			("Smooth", "Smooth"),
			("High Refresh", "High Refresh"),
            ("Adaptive", "Adaptive"),
            ("Cinematic", "Cinematic")
		}, _settings.RenderProfile, (string v) =>
		{
			_settings.RenderProfile = v;
			if (v == "Cinematic")
			{
				_settings.VinylQuality = "Cinematic";
			}
		});
		Toggle(parent3, "Gaming Mode (optional)", _settings.GamingMode, v => _settings.GamingMode = v,
            "Bei einer Vollbildanwendung werden dekorative Effekte reduziert. Sichtbare Lyrics behalten ihre Zielrate.");
        Toggle(parent3, "Bewegungen reduzieren", _settings.ReducedMotion, (bool v) =>
		{
			_settings.ReducedMotion = v;
		});
		Toggle(parent3, "Performance-Autopilot bei vollständiger Verdeckung (optional)", _settings.PerformanceAutopilot, (bool v) =>
		{
			_settings.PerformanceAutopilot = v;
		}, "Standardmäßig AUS. Nur wenn aktiviert: verdecktes Overlay max. 20 Zeichenframes/s; Wiedergabezeit und Lyrics bleiben korrekt, nach Sichtbarkeit wieder Zielprofil.");
	}

	private void BuildKeys()
	{
		StackPanel stackPanel = Card("⌨  SICHERE HOTKEYS", "Nur konfigurierte Kombinationen. Keine Tastatureingaben werden aufgezeichnet oder protokolliert.");
		Toggle(stackPanel, "Globale Tastenkombinationen aktivieren", _settings.GlobalHotkeysEnabled, (bool v) =>
		{
			_hotkeys.SetGlobal(v, out string message);
			Status(message, !message.StartsWith("Aktiv") & v);
		}, "Standardmäßig AUS. Space ist nur bei fokussierter Bedienoberfläche aktiv.");
		stackPanel.Children.Add(Text(_hotkeys.Status, 12, muted: true));
		Actions(stackPanel, Button("Standardbelegung wiederherstellen", () =>
		{
			_hotkeys.Reset();
			Status("Standardbelegung wiederhergestellt.");
			Select("Keys");
		}));
		StackPanel stackPanel2 = Card("DEINE TASTENKOMBINATIONEN", "Ändern → Kombination drücken → prüfen → speichern. Escape bricht ab.");
		foreach (VisionAction action in HotkeyManager.Actions)
		{
			VisionAction selected = action;
			StackPanel stackPanel3 = new StackPanel
			{
				Margin = new Thickness(0.0, 4.0, 0.0, 9.0)
			};
			WrapPanel wrapPanel = new WrapPanel
			{
				Margin = new Thickness(0.0, 0.0, 0.0, 3.0)
			};
			TextBlock textBlock = Text(HotkeyManager.Label(action));
			textBlock.Margin = new Thickness(0.0, 0.0, 13.0, 0.0);
			wrapPanel.Children.Add(textBlock);
			TextBlock element = Text(HotkeyManager.DisplayBinding(_hotkeys.Binding(action)), 12, muted: true);
			wrapPanel.Children.Add(element);
			stackPanel3.Children.Add(wrapPanel);
			System.Windows.Controls.Button button = Button("Ändern", () =>
			{
				_recording = selected;
				Status("Drücke jetzt die neue Kombination für " + HotkeyManager.Label(selected) + ". Escape = Abbrechen.");
				Keyboard.Focus(this);
			});
			System.Windows.Controls.Button button2 = Button("Entfernen", () =>
			{
				if (_hotkeys.Configure(selected, "", out string status))
				{
					Status(status);
					Select("Keys");
				}
				else
				{
					Status(status, warning: true);
				}
			});
			WrapPanel wrapPanel2 = new WrapPanel();
			button.Margin = new Thickness(0.0, 0.0, 7.0, 3.0);
			button2.Margin = new Thickness(0.0, 0.0, 0.0, 3.0);
			wrapPanel2.Children.Add(button);
			wrapPanel2.Children.Add(button2);
			stackPanel3.Children.Add(wrapPanel2);
			stackPanel2.Children.Add(stackPanel3);
		}
	}

	private void BuildApp()
	{
		StackPanel parent = Card("⚙  Anwendung", "Einstellungen werden lokal und atomar im Benutzerprofil gespeichert.");
		Toggle(parent, "Mit Windows starten", _settings.AutoStart, (bool v) =>
		{
			_host.SetAutoStart(v);
		});
		StackPanel stackPanel = Card("CHARLI VISION — UPDATE CENTER", "Kostenlose GitHub-Updates. Signatur und SHA-256 werden vor der Installation geprüft.");
		Toggle(stackPanel, "Automatisch nach Updates suchen", _settings.AutomaticUpdateChecks, (bool v) =>
		{
			_settings.AutomaticUpdateChecks = v;
		}, "Es wird niemals ohne deine Zustimmung installiert.");
		TextBlock element = Text("Installiert: " + VisionUpdateService.Shared.InstalledVersion, 12, muted: true);
		TextBlock latest = Text("Verfügbar: " + VisionUpdateService.Shared.AvailableVersion, 12, muted: true);
		TextBlock state = Text(VisionUpdateService.Shared.Status, 12, muted: true);
		TextBlock notes = Text(VisionUpdateService.Shared.ReleaseNotes, 11, muted: true);
		System.Windows.Controls.ProgressBar progress = new System.Windows.Controls.ProgressBar
		{
			Height = 7.0,
			Minimum = 0.0,
			Maximum = 100.0,
			Value = 0.0,
			Margin = new Thickness(0.0, 9.0, 0.0, 7.0)
		};
		progress.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "AccentBrush");
		TextBlock progressLabel = Text("", 11, muted: true);
		stackPanel.Children.Add(element);
		stackPanel.Children.Add(latest);
		stackPanel.Children.Add(state);
		stackPanel.Children.Add(notes);
		stackPanel.Children.Add(progress);
		stackPanel.Children.Add(progressLabel);
		bool updateBusy = false;
		System.Windows.Controls.Button searchUpdate = Button("Nur nach Updates suchen", async () =>
		{
			if (updateBusy)
			{
				return;
			}
			updateBusy = true;
			try
			{
				state.Text = "Prüfe signiertes GitHub-Release …";
				await VisionUpdateService.Shared.CheckAsync(force: true);
				RefreshUpdates();
			}
			catch (OperationCanceledException)
			{
				state.Text = "Updateprüfung abgebrochen.";
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
				state.Text = "Updateprüfung fehlgeschlagen.";
			}
			finally
			{
				updateBusy = false;
			}
		});
		System.Windows.Controls.Button button = Button("Update suchen und installieren", async () =>
		{
			if (updateBusy)
			{
				return;
			}
			updateBusy = true;
			searchUpdate.IsEnabled = false;
			try
			{
				if (!VisionUpdateService.Shared.CanInstall)
				{
					state.Text = "Prüfe signiertes GitHub-Release …";
					await VisionUpdateService.Shared.CheckAsync(force: true);
				}
				RefreshUpdates();
				if (VisionUpdateService.Shared.CanInstall)
				{
					state.Text = "Signiertes Velopack-Paket laden und prüfen …";
					Progress<(long, long)> progress2 = new Progress<(long, long)>(((long received, long total) value) =>
					{
						if (value.total > 0)
						{
							progress.Value = Math.Clamp((double)value.received * 100.0 / (double)value.total, 0.0, 100.0);
						}
						progressLabel.Text = $"{value.received} %";
					});
					bool flag = await VisionUpdateService.Shared.DownloadAndStartInstallerAsync(progress2);
					RefreshUpdates();
					if (flag)
					{
						_host.ExitFromSettings();
					}
				}
			}
			catch (OperationCanceledException)
			{
				state.Text = "Update abgebrochen.";
			}
			catch (Exception ex2)
			{
				SettingsStore.Log(ex2);
				state.Text = "Update fehlgeschlagen: " + ex2.Message;
			}
			finally
			{
				updateBusy = false;
				searchUpdate.IsEnabled = true;
			}
		});
		Actions(stackPanel, searchUpdate, button);
		StackPanel profiles = Card("PROFILE & PRESETS", "Speichere deine Darstellung in drei lokalen Profilen. Hotkeys, Update-Einstellungen und Position bleiben erhalten.");
        Actions(profiles, Button("Gaming", () => { VisionProfiles.Preset(_settings,"Gaming"); SaveSoon(); Select("App"); }),
            Button("Cinema", () => { VisionProfiles.Preset(_settings,"Cinema"); SaveSoon(); Select("App"); }),
            Button("Adaptive", () => { VisionProfiles.Preset(_settings,"Adaptive"); SaveSoon(); Select("App"); }));
        for(int i=1;i<=3;i++)
        {
            int slot=i;
            Actions(profiles, Button($"Profil {slot} speichern", () => { VisionProfiles.Save(SettingsStore.DirectoryPath,slot,_settings); Status($"Profil {slot} gespeichert."); }),
                Button($"Profil {slot} laden", () => { VisionProfiles.Load(SettingsStore.DirectoryPath,slot,_settings); SaveSoon(); Select("App"); Status($"Profil {slot} geladen."); }));
        }
        StackPanel named = Card("DEINE DESIGNPROFILE", "Eigene Profile erstellen, laden, umbenennen, duplizieren und als JSON austauschen. Position, Hotkeys und Zugangsdaten bleiben unveraendert.");
        var profileSelect = new System.Windows.Controls.ComboBox { Margin = new Thickness(0,4,0,8), MinHeight = 32 };
        var profileName = new System.Windows.Controls.TextBox { Margin = new Thickness(0,4,0,8), MinHeight = 32, MaxLength = 48 };
        named.Children.Add(Text("Gespeichertes Profil",12,true)); named.Children.Add(profileSelect);
        named.Children.Add(Text("Name fuer neues Profil / Umbenennung",12,true)); named.Children.Add(profileName);
        void RefreshProfiles(string? preferred = null)
        {
            var names=NamedVisionProfiles.List(SettingsStore.DirectoryPath);
            profileSelect.ItemsSource=names;
            profileSelect.SelectedItem=preferred ?? names.FirstOrDefault();
        }
        string SelectedProfile() => profileSelect.SelectedItem as string ?? throw new InvalidOperationException("Bitte zuerst ein Profil auswaehlen.");
        RefreshProfiles();
        Actions(named, Button("Erstellen", () => { NamedVisionProfiles.Create(SettingsStore.DirectoryPath,profileName.Text,_settings); RefreshProfiles(profileName.Text.Trim()); Status("Profil gespeichert."); }),
            Button("Anwenden", () => { NamedVisionProfiles.Load(SettingsStore.DirectoryPath,SelectedProfile(),_settings); SaveSoon(); Select("App"); Status("Profil angewendet."); }),
            Button("Umbenennen", () => { NamedVisionProfiles.Rename(SettingsStore.DirectoryPath,SelectedProfile(),profileName.Text); RefreshProfiles(profileName.Text.Trim()); Status("Profil umbenannt."); }),
            Button("Duplizieren", () => { NamedVisionProfiles.Duplicate(SettingsStore.DirectoryPath,SelectedProfile(),profileName.Text); RefreshProfiles(profileName.Text.Trim()); Status("Profil dupliziert."); }));
        Actions(named, Button("Exportieren", () =>
        {
            string selected=SelectedProfile();
            var dialog=new Microsoft.Win32.SaveFileDialog { Filter="Charli Vision Profil|*.json", FileName=selected+".json", AddExtension=true };
            if(dialog.ShowDialog(this)==true) { NamedVisionProfiles.Export(SettingsStore.DirectoryPath,selected,dialog.FileName); Status("Profil exportiert."); }
        }), Button("Importieren", () =>
        {
            var dialog=new Microsoft.Win32.OpenFileDialog { Filter="Charli Vision Profil|*.json", CheckFileExists=true };
            if(dialog.ShowDialog(this)==true) { NamedVisionProfiles.Import(SettingsStore.DirectoryPath,dialog.FileName,profileName.Text); RefreshProfiles(profileName.Text.Trim()); Status("Profil importiert."); }
        }), Button("Darstellung zuruecksetzen", () =>
        {
            if(System.Windows.MessageBox.Show(this,"Darstellung auf Standardwerte setzen?","Charli Vision",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes) return;
            NamedVisionProfiles.ResetAppearance(_settings); SaveSoon(); Select("App"); Status("Darstellung zurueckgesetzt.");
        }));
        Actions(named, Button("Classic", () => { NamedVisionProfiles.ResetAppearance(_settings); _settings.RenderProfile="Balanced"; SaveSoon(); Select("App"); }),
            Button("Balanced", () => { _settings.RenderProfile="Balanced"; _settings.VinylQuality="Balanced"; _settings.GamingMode=false; SaveSoon(); Select("App"); }),
            Button("Smooth", () => { _settings.RenderProfile="Smooth"; _settings.GamingMode=false; _settings.ReducedMotion=false; SaveSoon(); Select("App"); }),
            Button("High Refresh", () => { _settings.RenderProfile="High Refresh"; _settings.GamingMode=false; _settings.ReducedMotion=false; SaveSoon(); Select("App"); }));
        StackPanel backupCard = Card("BACKUP & WIEDERHERSTELLUNG", "Sichert Einstellungen, lokale Lyrics und Cache mit SHA-256. Vor einem Update wird automatisch ein geprueftes Backup erstellt.");
        TextBlock backupStatus = Text("Noch kein Backup in dieser Sitzung erstellt.", 12, muted: true);
        backupCard.Children.Add(backupStatus);
        Toggle(backupCard,"Automatisches taegliches Backup",_settings.AutomaticDailyBackup,v=>_settings.AutomaticDailyBackup=v,
            "Optional, im laufenden Betrieb. Maximal zehn gepruefte Sicherungen werden behalten.");
        bool backupBusy = false;
        Actions(backupCard, Button("Backup erstellen", async () =>
        {
            if (backupBusy) return;
            backupBusy = true;
            backupStatus.Text = "Backup wird erstellt und geprueft...";
            try
            {
                string path = await Task.Run(() => VisionDataBackup.Create(SettingsStore.DirectoryPath));
                backupStatus.Text = "Backup geprueft: " + Path.GetFileName(path);
            }
            catch (Exception ex) { SettingsStore.Log(ex); backupStatus.Text = "Backup fehlgeschlagen: " + ex.Message; }
            finally { backupBusy = false; }
        }), Button("Backup-Ordner", () =>
        {
            string folder = Path.Combine(SettingsStore.DirectoryPath, "Backups");
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }), Button("Backup pruefen und exportieren", async () =>
        {
            if (backupBusy) return;
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Charli Vision Backup|*.zip", CheckFileExists = true };
            if (picker.ShowDialog(this) != true) return;
            backupBusy = true;
            backupStatus.Text = "Backup wird geprueft...";
            try
            {
                string target = Path.Combine(SettingsStore.DirectoryPath, "Restore-" + Guid.NewGuid().ToString("N"));
                await Task.Run(() => VisionDataBackup.RestoreToNewDirectory(picker.FileName, target));
                backupStatus.Text = "Gepruefter Wiederherstellungsordner: " + target + ". Aktive Daten wurden nicht ueberschrieben.";
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            }
            catch (Exception ex) { SettingsStore.Log(ex); backupStatus.Text = "Wiederherstellung fehlgeschlagen: " + ex.Message; }
            finally { backupBusy = false; }
        }));
        Actions(backupCard,Button("Backup beim nächsten Start übernehmen",async ()=>
        {
            if(backupBusy)return;
            var picker=new Microsoft.Win32.OpenFileDialog{Filter="Charli Vision Backup|*.zip",CheckFileExists=true};
            if(picker.ShowDialog(this)!=true)return;
            if(System.Windows.MessageBox.Show(this,"Geprüfte Daten beim nächsten Start übernehmen? Vorhandene Dateien werden vorher gesichert. KI-Audiofreigaben müssen erneut bestätigt werden.","Wiederherstellung",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            backupBusy=true;
            try
            {
                await Task.Run(()=>OmniRestore.Stage(picker.FileName,SettingsStore.DirectoryPath));
                backupStatus.Text="Backup geprüft und für nächsten Start vorgemerkt. Schließe Charli Vision normal und starte es neu.";
            }
            catch(Exception ex){SettingsStore.Log(ex);backupStatus.Text=ex.Message;}
            finally{backupBusy=false;}
        }));
        StackPanel stackPanel2 = Card("DIAGNOSE & HILFE", "Charli Vision benötigt keine kostenpflichtigen API-Keys.");
		stackPanel2.Children.Add(Text(_host.GetLiveDiagnostics(), 12, muted: true));
		Actions(stackPanel2, Button("Live-Diagnose aktualisieren", () =>
		{
			Select("App");
		}), Button("Diagnose kopieren", () =>
		{
			try
			{
				System.Windows.Clipboard.SetText(_host.GetLiveDiagnostics());
				Status("Diagnose kopiert (ohne persönliche Audioinhalte).");
			}
			catch (Exception ex)
			{
				Status(ex.Message, warning: true);
			}
		}), Button("Sync-Diagnose kopieren", _host.CopySyncDiagnostics), Button("Dokumentationsordner öffnen", () =>
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = SettingsStore.DirectoryPath,
				UseShellExecute = true
			});
		}));
		StackPanel parent2 = Card("ANWENDUNGSSTEUERUNG", "Das Einstellungsfenster ist eine normale Anwendung – das Musik-Overlay bleibt Desktop-only.");
		Actions(parent2, Button("Overlay anzeigen", () =>
		{
			_host.ShowOverlayFromSettings();
		}), Button("Overlay ausblenden", () =>
		{
			_host.HideOverlayFromSettings();
		}), Button("Charli Vision beenden", () =>
		{
			_host.ExitFromSettings();
		}));
		void RefreshUpdates()
		{
			latest.Text = "Verfügbar: " + VisionUpdateService.Shared.AvailableVersion;
			state.Text = VisionUpdateService.Shared.Status;
			notes.Text = VisionUpdateService.Shared.ReleaseNotes;
		}
	}

	private void KeyPreview(object sender, System.Windows.Input.KeyEventArgs e)
	{
		VisionAction? recording = _recording;
		if (recording.HasValue)
		{
			VisionAction valueOrDefault = recording.GetValueOrDefault();
			e.Handled = true;
			Key key = ((e.Key == Key.System) ? e.SystemKey : e.Key);
			if (key == Key.Escape)
			{
				_recording = null;
				Status("Tastenaufnahme abgebrochen.");
				return;
			}
			string? text = HotkeyManager.FromKey(key, Keyboard.Modifiers);
			if (text != null)
			{
				if (_hotkeys.Configure(valueOrDefault, text, out string status))
				{
					_recording = null;
					Select("Keys");
					Status("Gespeichert: " + HotkeyManager.Label(valueOrDefault) + " – " + text);
				}
				else
				{
					Status(status, warning: true);
				}
			}
		}
		else if (!(e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase) && !(e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase) && !(e.OriginalSource is Slider) && !(e.OriginalSource is System.Windows.Controls.ComboBox))
		{
			Key key2 = ((e.Key == Key.System) ? e.SystemKey : e.Key);
			string? input = HotkeyManager.FromKey(key2, Keyboard.Modifiers);
			if (input != null && HotkeyManager.Actions.Any((VisionAction a) => _hotkeys.Binding(a).Equals(input, StringComparison.OrdinalIgnoreCase)))
			{
				_hotkeys.ProcessFocusedKey(key2, Keyboard.Modifiers);
				e.Handled = true;
			}
		}
	}

	private void HeaderDown(object sender, MouseButtonEventArgs e)
	{
		if (e.LeftButton != MouseButtonState.Pressed)
		{
			return;
		}
		try
		{
			if (e.ClickCount == 2)
			{
				WindowState = ((WindowState != WindowState.Maximized) ? WindowState.Maximized : WindowState.Normal);
			}
			else
			{
				DragMove();
			}
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private void CloseClick(object sender, RoutedEventArgs e)
	{
		Close();
	}

	private void MinimizeClick(object sender, RoutedEventArgs e)
	{
		WindowState = WindowState.Minimized;
	}
}