using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision;

internal static class V6OverlayQa
{
	private static readonly BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

	private static void Set(MainWindow host, string name, object? value)
	{
		(typeof(MainWindow).GetField(name, Fields) ?? throw new MissingFieldException(name)).SetValue(host, value);
	}

	private static void Invoke(MainWindow host, string name)
	{
		(typeof(MainWindow).GetMethod(name, Fields) ?? throw new MissingMethodException(name)).Invoke(host, null);
	}

	private static LyricResult LocalFixture(string mode)
	{
		const string prior = "Before the beat";
		const string active = "Hold this word";
		const string after = "After the beat";
		if (mode == "Plain")
			return new LyricResult(Array.Empty<LyricLine>(), "QA plain", false, "QA fixture", "Plain", prior+"\n"+active+"\n"+after);
		var lines = LyricsService.ParseLrc("[00:01.00]"+prior+"\n[00:03.00]"+active+"\n[00:06.00]"+after);
		if (mode == "Line")
			return new LyricResult(lines, "QA line", true, "QA fixture", "Line");
		var wordLines = new LyricLine[] {
			new(TimeSpan.FromSeconds(1), prior, new[]{new LyricWord(TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(2),prior)}),
			new(TimeSpan.FromSeconds(3), active, new[]{new LyricWord(TimeSpan.FromSeconds(3),TimeSpan.FromSeconds(4),"Hold"),new LyricWord(TimeSpan.FromSeconds(4),TimeSpan.FromSeconds(4.5)," this"),new LyricWord(TimeSpan.FromSeconds(4.5),TimeSpan.FromSeconds(5.5)," word")}),
			new(TimeSpan.FromSeconds(6), after, new[]{new LyricWord(TimeSpan.FromSeconds(6),TimeSpan.FromSeconds(7),after)})
		};
		return new LyricResult(wordLines, "QA word", true, "QA fixture", "Word");
	}

	public static bool Run()
	{
		bool local = Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA") == "1" && Environment.GetEnvironmentVariable("CHARLI_VISION_LOCAL_RENDER_QA") == "1";
		List<string> list = new List<string>
		{
			"CHARLI VISION — V6 NATIVE WPF LYRICS E2E",
			DateTimeOffset.Now.ToString("u"),
			local ? "Fixture-based format and native WPF regression; live-provider connectivity is tested separately." : "Actual public LRCLIB transport and native WPF controls;",
			"test clock is synthetic, not a claim of real Spotify playback."
		};
		bool flag = true;
		try
		{
			LyricsService source = new LyricsService();
			source.ConfigureOmni(new AppSettings { OmniEnabled = true, OmniOnlineWordUpgrade = true, OmniLrclib = true, OmniBetter = true, OmniOvh = true });
			try
			{
				(string, string, string, string, double)[] array = new (string, string, string, string, double)[3]
				{
					("Word", "Yellow", "Coldplay", "Parachutes", 267.0),
					("Line", "Du hast", "Rammstein", "Sehnsucht", 0.0),
					("Plain", "Hello There", "The Freshmen", "", 229.0)
				};
				for (int i = 0; i < array.Length; i++)
				{
					(string Mode, string Title, string Artist, string Album, double Seconds) entry = array[i];
					try
					{
						CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(20L));
						try
						{
							TimeSpan? duration = ((entry.Seconds > 1.0) ? new TimeSpan?(TimeSpan.FromSeconds(entry.Seconds)) : ((TimeSpan?)null));
							LyricResult result = local ? LocalFixture(entry.Mode) : Task.Run(() => source.GetAsync(entry.Title, entry.Artist, entry.Album, duration, cts.Token)).GetAwaiter().GetResult();
							if (!local && entry.Mode == "Word" && result.Quality != "Word")
							{
								LyricResult? upgrade = Task.Run(() => source.TryUpgradeWordsAsync(entry.Title, entry.Artist, entry.Album, duration, cts.Token)).GetAwaiter().GetResult();
								if (upgrade?.Quality == "Word") result = upgrade;
							}
							list.Add("SOURCE: " + entry.Mode + " initial/upgrade result " + result.Quality + " via " + result.Source + "; " + result.Status);
							if (result.Quality != entry.Mode)
							{
								throw new InvalidOperationException("Expected " + entry.Mode + " but received " + result.Quality);
							}
							MainWindow mainWindow = new MainWindow();
							Set(mainWindow, "_lyricResult", result);
							Set(mainWindow, "_songKey", LyricsService.SongKey("QA " + entry.Mode, "Native Renderer", "", duration));
							if (entry.Mode == "Plain")
							{
								Set(mainWindow, "_plainLyrics", result.PlainText ?? "");
								Invoke(mainWindow, "ShowPlainLyrics");
								if (mainWindow.PlainLyricsReader.Visibility != Visibility.Visible || string.IsNullOrEmpty(mainWindow.PlainLyricsText.Text))
								{
									throw new InvalidOperationException("Plain text hidden");
								}
							}
							else
							{
								Set(mainWindow, "_lines", result.Lines);
								int num = -1;
								for (int num2 = 1; num2 < result.Lines.Count - 1; num2++)
								{
									if (string.IsNullOrWhiteSpace(result.Lines[num2 - 1].Text) || string.IsNullOrWhiteSpace(result.Lines[num2].Text) || string.IsNullOrWhiteSpace(result.Lines[num2 + 1].Text))
									{
										continue;
									}
									if (entry.Mode == "Word")
									{
										IReadOnlyList<LyricWord>? words = result.Lines[num2].Words;
										if (words == null || words.Count <= 0)
										{
											continue;
										}
									}
									num = num2;
									break;
								}
								if (num < 0)
								{
									throw new InvalidOperationException("No complete three-line preview candidate");
								}
								LyricLine lyricLine = result.Lines[num];
								TimeSpan position = ((entry.Mode == "Word") ? ((lyricLine.Words ?? throw new InvalidOperationException("Missing timed words"))[0].Start + TimeSpan.FromMilliseconds(20L)) : (lyricLine.Time + TimeSpan.FromMilliseconds(20L)));
								TimeSpan duration2 = TimeSpan.FromSeconds(Math.Max(600.0, position.TotalSeconds + 60.0));
								MediaController mediaController = typeof(MainWindow).GetField("_media", Fields)?.GetValue(mainWindow) as MediaController ?? throw new InvalidOperationException("Missing media controller");
								DateTimeOffset utcNow = DateTimeOffset.UtcNow;
								mediaController.Clock.Update(new PlaybackClock(position, duration2, utcNow, Playing: false, Valid: true), 1.0, PrecisionPlaybackClock.Stamp(), utcNow, newTrack: true);
								Invoke(mainWindow, "UpdateLyrics");
								if (!mainWindow.SynchronizedContextVisible)
								{
									throw new InvalidOperationException("3-line layout missing");
								}
								if (mainWindow.SynchronizedActiveText != lyricLine.Text)
								{
									throw new InvalidOperationException("Full active lyric hidden or incomplete");
								}
							}
							if (!mainWindow.LyricsRendererVisible)
							{
								throw new InvalidOperationException("No rendered WPF lyrics");
							}
							FrameworkElement frameworkElement = (FrameworkElement)mainWindow.Content;
							frameworkElement.Measure(new Size(980.0, 380.0));
							frameworkElement.Arrange(new Rect(0.0, 0.0, 980.0, 380.0));
							frameworkElement.UpdateLayout();
							RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(980, 380, 96.0, 96.0, PixelFormats.Pbgra32);
							renderTargetBitmap.Render(frameworkElement);
							PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder();
							pngBitmapEncoder.Frames.Add(BitmapFrame.Create(renderTargetBitmap));
							string text = Path.Combine(SettingsStore.DirectoryPath, "v6-qa-" + entry.Mode.ToLowerInvariant() + ".png");
							using (FileStream stream = File.Create(text))
							{
								pngBitmapEncoder.Save(stream);
							}
							list.Add("PASS: " + entry.Mode + (local ? " local fixture" : " online provider") + " -> native WPF -> PNG, cues=" + result.Lines.Count + " bytes=" + new FileInfo(text).Length);
						}
						finally
						{
							if (cts != null)
							{
								((IDisposable)cts).Dispose();
							}
						}
					}
					catch (Exception ex)
					{
						flag = false;
						list.Add("FAIL: " + entry.Mode + " " + ex.GetType().Name + " " + ex.Message);
					}
				}
			}
			finally
			{
				if (source != null)
				{
					((IDisposable)source).Dispose();
				}
			}
		}
		catch (Exception ex2)
		{
			flag = false;
			list.Add("FAIL: " + ex2.GetType().Name + " " + ex2.Message);
		}
		list.Add("RESULT=" + (flag ? "PASS" : "FAIL"));
		Directory.CreateDirectory(SettingsStore.DirectoryPath);
		File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "v6-overlay-e2e.txt"), list);
		return flag;
	}
}