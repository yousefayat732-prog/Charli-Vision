using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace CharliVision;

public sealed class LyricsEditorWindow : Window
{
	private readonly MainWindow _host;

	private readonly string _songKey;

	private readonly string _original;

	private readonly TextBox _source;

	private readonly TextBlock _status = new TextBlock
	{
		FontSize = 12.0,
		Foreground = Brushes.LightSkyBlue,
		TextWrapping = TextWrapping.Wrap,
		Margin = new Thickness(14.0, 4.0, 14.0, 10.0)
	};

	private readonly ComboBox _format = new ComboBox
	{
		Width = 135.0,
		Margin = new Thickness(7.0, 0.0, 10.0, 0.0)
	};

	private readonly Slider _seek = new Slider
	{
		Minimum = 0.0,
		Maximum = 1000.0,
		Margin = new Thickness(10.0, 0.0, 10.0, 0.0)
	};

	private readonly WrapPanel _wordPanel = new WrapPanel
	{
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center
	};

	private readonly TextBlock _linePreview = new TextBlock
	{
		Foreground = Brushes.WhiteSmoke,
		FontSize = 25.0,
		FontWeight = FontWeights.SemiBold,
		TextWrapping = TextWrapping.Wrap,
		TextAlignment = TextAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center
	};

	private readonly KaraokeWords _karaoke;

	private IReadOnlyList<LyricLine> _previewLines = Array.Empty<LyricLine>();

	private string _mode;

	private int _previewIndex = -999;
    private readonly System.Windows.Threading.DispatcherTimer _draftTimer = new() { Interval=TimeSpan.FromMilliseconds(750) };
    private string _savedContent = "";
    private string _savedMode = "";
    private bool _discardDraftOnClose;

	public LyricsEditorWindow(MainWindow host, string songKey, LyricResult result)
	{
		_host = host;
		_songKey = songKey;
		_mode = ((result.Quality == "Word") ? "Word" : ((result.Quality == "Line") ? "Line" : "Plain"));
		_original = LyricsEditorDocument.Export(result);
		Title = "CHARLI VISION — Lyrics-Korrektureditor";
		Width = 865.0;
		Height = 695.0;
		MinWidth = 680.0;
		MinHeight = 530.0;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		try
		{
			Icon = BitmapFrame.Create(new Uri("pack://application:,,,/CharliVision.ico", UriKind.Absolute));
		}
		catch
		{
		}
		Background = new SolidColorBrush(Color.FromRgb(12, 23, 32));
		Foreground = Brushes.WhiteSmoke;
		Grid grid = new Grid
		{
			Margin = new Thickness(18.0),
			Background = new SolidColorBrush(Color.FromRgb(12, 23, 32))
		};
		GridLength[] array = new GridLength[6]
		{
			GridLength.Auto,
			GridLength.Auto,
			new GridLength(1.0, GridUnitType.Star),
			GridLength.Auto,
			GridLength.Auto,
			GridLength.Auto
		};
		foreach (GridLength height in array)
		{
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = height
			});
		}
		StackPanel stackPanel = new StackPanel
		{
			Margin = new Thickness(0.0, 0.0, 0.0, 13.0)
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = "LYRICS & ZEITMARKEN KORRIGIEREN",
			FontWeight = FontWeights.Bold,
			FontSize = 19.0,
			Foreground = Brushes.White
		});
		stackPanel.Children.Add(new TextBlock
		{
			Text = "Bearbeite deine lokale Kopie. YAML: start_ms/end_ms = Millisekunden. LRC: [mm:ss.xx]. Fehlende Wortenden werden nicht erfunden.",
			FontSize = 12.0,
			TextWrapping = TextWrapping.Wrap,
			Foreground = Brushes.LightGray,
			Margin = new Thickness(0.0, 6.0, 0.0, 0.0)
		});
		Grid.SetRow(stackPanel, 0);
		grid.Children.Add(stackPanel);
		WrapPanel wrapPanel = new WrapPanel
		{
			Margin = new Thickness(0.0, 0.0, 0.0, 9.0)
		};
		wrapPanel.Children.Add(new TextBlock
		{
			Text = "Format:",
			VerticalAlignment = VerticalAlignment.Center
		});
		string[] array2 = new string[3] { "Word", "Line", "Plain" };
		foreach (string newItem in array2)
		{
			_format.Items.Add(newItem);
		}
		_format.SelectedItem = _mode;
		_format.SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			if (_format.SelectedItem is string text)
			{
				_mode = text;
				_status.Text = "Format " + text + " ausgewählt. Beim Speichern wird die gesamte Datei geprüft.";
			}
		};
		wrapPanel.Children.Add(_format);
		wrapPanel.Children.Add(Action("−50 ms", () =>
		{
			Shift(-50);
		}));
		wrapPanel.Children.Add(Action("+50 ms", () =>
		{
			Shift(50);
		}));
		wrapPanel.Children.Add(Action("Rückgängig", () =>
		{
			TextBox? source = _source;
			if (source != null && source.CanUndo)
			{
				source.Undo();
			}
		}));
		wrapPanel.Children.Add(Action("Wiederholen", () =>
		{
			TextBox? source = _source;
			if (source != null && source.CanRedo)
			{
				source.Redo();
			}
		}));
		Grid.SetRow(wrapPanel, 1);
		grid.Children.Add(wrapPanel);
		_source = new TextBox
		{
			Text = _original,
			AcceptsReturn = true,
			AcceptsTab = false,
			FontFamily = new FontFamily("Cascadia Code,Consolas"),
			FontSize = 13.0,
			Padding = new Thickness(11.0),
			IsUndoEnabled = true,
			UndoLimit = 100,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			TextWrapping = TextWrapping.NoWrap,
			Foreground = Brushes.WhiteSmoke,
			CaretBrush = Brushes.White,
			Background = new SolidColorBrush(Color.FromRgb(18, 33, 44)),
			BorderBrush = new SolidColorBrush(Color.FromRgb(58, 100, 117)),
			BorderThickness = new Thickness(1.0)
		};
		Grid.SetRow(_source, 2);
		grid.Children.Add(_source);
		_karaoke = new KaraokeWords(_wordPanel)
		{
			SizeScale = 0.7,
			GlowStrength = 0.48
		};
		_karaoke.ApplyTheme(host.ActivePalette);
		Grid grid2 = new Grid
		{
			Height = 90.0,
			Margin = new Thickness(5.0, 12.0, 5.0, 4.0)
		};
		grid2.Children.Add(_linePreview);
		grid2.Children.Add(_wordPanel);
		_wordPanel.Visibility = Visibility.Collapsed;
		Grid.SetRow(grid2, 3);
		grid.Children.Add(grid2);
		_seek.ValueChanged += (object _, RoutedPropertyChangedEventArgs<double> _) =>
		{
			RenderPreview();
		};
		Grid.SetRow(_seek, 4);
		grid.Children.Add(_seek);
		StackPanel stackPanel2 = new StackPanel();
		WrapPanel wrapPanel2 = new WrapPanel
		{
			Margin = new Thickness(0.0, 10.0, 0.0, 5.0)
		};
		wrapPanel2.Children.Add(Action("Vorschau aktualisieren", LoadPreview));
		wrapPanel2.Children.Add(Action("Datei importieren", ImportFile));
		wrapPanel2.Children.Add(Action("Exportieren", ExportFile));
        wrapPanel2.Children.Add(Action("TTML exportieren", ExportTtml));
		wrapPanel2.Children.Add(Action("Original anzeigen", () =>
		{
			_source.Text = _original;
			_status.Text = "Ursprünglich geladener Text wiederhergestellt (noch nicht gespeichert).";
		}));
		wrapPanel2.Children.Add(Action("Online-Original laden", RestoreFromOnline));
		Button button = Action("Änderungen lokal speichern", Save);
		button.Background = new SolidColorBrush(Color.FromRgb(0, 118, 138));
		wrapPanel2.Children.Add(button);
		stackPanel2.Children.Add(wrapPanel2);
		stackPanel2.Children.Add(_status);
		Grid.SetRow(stackPanel2, 5);
		grid.Children.Add(stackPanel2);
		Content = grid;
        _savedContent=_source.Text;_savedMode=_mode;
        _draftTimer.Tick += (_,_) => { _draftTimer.Stop(); PersistDraft(); };
        _source.TextChanged += (_,_) => { _draftTimer.Stop(); _draftTimer.Start(); };
        _format.SelectionChanged += (_,_) => { _draftTimer.Stop(); _draftTimer.Start(); };
        Closed += (_,_) => { _draftTimer.Stop(); if(!_discardDraftOnClose)PersistDraft(); };
		_status.Text = ((_original.Length == 0) ? "Keine Lyrics geladen. Du kannst eigene LRC-, YAML- oder TXT-Dateien importieren." : "Eine lokale Bearbeitung überschreibt keine Online-Quelle.");
		Loaded += (_,_) =>
        {
            try
            {
                var draft=LyricsEditorFiles.LoadDraft(SettingsStore.DirectoryPath,_songKey);
                if(draft!=null)
                {
                    _mode=draft.Mode;_format.SelectedItem=_mode;_source.Text=draft.Content;
                    LoadPreview();_status.Text="Nicht gespeicherter lokaler Entwurf wiederhergestellt.";
                    return;
                }
            }
            catch(Exception ex){SettingsStore.Log(ex);}
            LoadPreview();
        };
	}

	private static Button Action(string text, Action call)
	{
		Button button = new Button();
		button.Content = text;
		button.Padding = new Thickness(10.0, 6.0, 10.0, 6.0);
		button.Margin = new Thickness(0.0, 0.0, 7.0, 6.0);
		button.Background = new SolidColorBrush(Color.FromRgb(35, 61, 74));
		button.Foreground = Brushes.WhiteSmoke;
		button.BorderBrush = new SolidColorBrush(Color.FromRgb(57, 100, 112));
		button.Click += (object _, RoutedEventArgs _) =>
		{
			call();
		};
		return button;
	}

	private void Shift(int amount)
	{
		string text = LyricsEditorDocument.ShiftCurrentTimestamp(_source.Text, _source.CaretIndex, amount);
		if (text == _source.Text)
		{
			_status.Text = "Cursor auf die gewünschte Zeitmarken-Zeile setzen.";
			return;
		}
		int caretIndex = _source.CaretIndex;
		_source.SelectAll();
		_source.SelectedText = text;
		_source.CaretIndex = Math.Clamp(caretIndex, 0, text.Length);
		_status.Text = $"Zeitmarke {amount:+0;-0} ms verschoben. Vor Speichern prüfen.";
	}

	private void LoadPreview()
	{
		try
		{
			LyricResult lyricResult = LyricsEditorDocument.Validate(_source.Text, _mode);
			_previewLines = lyricResult.Lines;
			_previewIndex = -999;
			_karaoke.Clear();
			if (lyricResult.Quality == "Plain")
			{
				_seek.Maximum = 1000.0;
				_seek.Value = 0.0;
				_linePreview.Text = string.Join(" ", (lyricResult.PlainText ?? "").Split('\n').Take(2));
				_linePreview.Visibility = Visibility.Visible;
			}
			else
			{
				Slider seek = _seek;
				IReadOnlyList<LyricLine> lines = lyricResult.Lines;
				seek.Maximum = Math.Max(1000.0, lines[lines.Count - 1].Time.TotalMilliseconds + 3500.0);
				_seek.Value = Math.Clamp(lyricResult.Lines[0].Time.TotalMilliseconds, 0.0, _seek.Maximum);
				RenderPreview();
			}
			_status.Text = "Vorschau nutzt die ursprüngliche WPF-Karaoke-Engine.";
		}
		catch (Exception ex)
		{
			_status.Text = "Vorschau: " + ex.Message;
		}
	}

	private void RenderPreview()
	{
		if (_previewLines.Count == 0)
		{
			return;
		}
		TimeSpan timeSpan = TimeSpan.FromMilliseconds(_seek.Value);
		int num = LyricsService.ActiveAt(_previewLines, timeSpan);
		if (num < 0)
		{
			return;
		}
		IReadOnlyList<LyricWord>? words;
		if (num != _previewIndex)
		{
			_previewIndex = num;
			LyricLine lyricLine = _previewLines[num];
			words = lyricLine.Words;
			if (words != null && words.Count > 0 && _karaoke.Setup(lyricLine))
			{
				_linePreview.Visibility = Visibility.Collapsed;
			}
			else
			{
				_karaoke.Clear();
				_linePreview.Text = lyricLine.Text;
				_linePreview.Visibility = Visibility.Visible;
			}
		}
		words = _previewLines[num].Words;
		if (words != null && words.Count > 0)
		{
			_karaoke.Update(timeSpan);
		}
	}

	private void PersistDraft()
    {
        try
        {
            if(_source.Text==_savedContent && _mode==_savedMode) LyricsEditorFiles.ClearDraft(SettingsStore.DirectoryPath,_songKey);
            else LyricsEditorFiles.SaveDraft(SettingsStore.DirectoryPath,_songKey,_mode,_source.Text);
        }
        catch(Exception ex){SettingsStore.Log(ex);}
    }

    private void ExportTtml()
    {
        try
        {
            var content=LyricsEditorFiles.ExportTtml(LyricsEditorDocument.Validate(_source.Text,_mode));
            var dialog=new SaveFileDialog { Filter="TTML|*.ttml",FileName="CharliVision.ttml",AddExtension=true };
            if(dialog.ShowDialog(this)==true){File.WriteAllText(dialog.FileName,content,new UTF8Encoding(false));_status.Text="TTML exportiert.";}
        }
        catch(Exception ex){_status.Text="TTML: "+ex.Message;}
    }

    private void ImportFile()
	{
		OpenFileDialog openFileDialog = new OpenFileDialog
		{
			Title = "Eigene Lyrics-Datei öffnen",
			Filter = "Lyrics (LRC, TXT, YAML, TTML)|*.lrc;*.txt;*.yaml;*.yml;*.ttml",
			CheckFileExists = true
		};
		if (openFileDialog.ShowDialog(this) == true)
		{
			FileInfo fileInfo = new FileInfo(openFileDialog.FileName);
			if (fileInfo.Length <= 0 || fileInfo.Length > 250000)
			{
				_status.Text = "Datei zu groß oder leer.";
				return;
			}
			string text = fileInfo.Extension.ToLowerInvariant();
            if(text==".ttml")
            {
                try
                {
                    var imported=LyricsEditorFiles.ImportTtml(File.ReadAllText(fileInfo.FullName));
                    _mode=imported.Quality;_format.SelectedItem=_mode;
                    _source.Text=LyricsEditorDocument.Export(imported);
                    LoadPreview();_status.Text="TTML importiert; bitte Zeitmarken kontrollieren.";
                }
                catch(Exception ex){_status.Text="TTML: "+ex.Message;}
                return;
            }
			bool flag = ((text == ".yaml" || text == ".yml") ? true : false);
			ref string mode = ref _mode;
			string text2;
			if (flag)
			{
				text2 = "Word";
			}
			else
			{
				text2 = ((text == ".lrc") ? "Line" : "Plain");
			}
			mode = text2;
			_format.SelectedItem = _mode;
			_source.Text = File.ReadAllText(openFileDialog.FileName);
			_status.Text = "Import geladen; bitte vor dem Speichern kontrollieren.";
			LoadPreview();
		}
	}

	private void ExportFile()
	{
		string text;
		if (_mode == "Word")
		{
			text = ".yaml";
		}
		else
		{
			text = ((_mode == "Line") ? ".lrc" : ".txt");
		}
		SaveFileDialog saveFileDialog = new SaveFileDialog
		{
			Title = "Eigene Änderungen exportieren",
			FileName = "CharliVision-Bearbeitet" + text,
			Filter = "Lyrics-Datei|*" + text,
			AddExtension = true
		};
		if (saveFileDialog.ShowDialog(this) != true)
		{
			return;
		}
		try
		{
			LyricsEditorDocument.Validate(_source.Text, _mode);
			File.WriteAllText(saveFileDialog.FileName, _source.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			_status.Text = "Eigene Lyrics-Datei exportiert.";
		}
		catch (Exception ex)
		{
			_status.Text = "Export fehlgeschlagen: " + ex.Message;
		}
	}

	private void Save()
	{
		try
		{
			LyricsEditorDocument.Validate(_source.Text, _mode);
			if (!_host.SaveEditedLyrics(_songKey, _source.Text, _mode))
			{
				_status.Text = "Speichern fehlgeschlagen; Songwechsel oder Dateifehler.";
			}
			else
			{
				_savedContent=_source.Text;_savedMode=_mode;
                LyricsEditorFiles.ClearDraft(SettingsStore.DirectoryPath,_songKey);
                _status.Text = "Lokal gespeichert. Das aktuelle Overlay lädt die Korrektur.";
			}
		}
		catch (Exception ex)
		{
			_status.Text = "Prüfung fehlgeschlagen: " + ex.Message;
		}
	}

	private void RestoreFromOnline()
	{
		if (MessageBox.Show(this, "Alle lokalen Lyrics-Korrekturen für diesen Song löschen (zuvor wird eine Sicherung gespeichert) und online neu suchen?", "Online-Original wiederherstellen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
		{
			if (_host.RestoreOnlineLyrics(_songKey))
			{
				_discardDraftOnClose=true;
                LyricsEditorFiles.ClearDraft(SettingsStore.DirectoryPath,_songKey);
                _status.Text = "Lokale Änderungen gesichert; Online-Lyrics werden neu geladen.";
				Close();
			}
			else
			{
				_status.Text = "Wiederherstellung nicht möglich – möglicherweise Songwechsel.";
			}
		}
	}
}
