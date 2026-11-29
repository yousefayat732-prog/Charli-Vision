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

	public static bool Run()
	{
		List<string> list = new List<string>
		{
			"CHARLI VISION — V6 NATIVE WPF LYRICS E2E",
			DateTimeOffset.Now.ToString("u"),
			"Actual public LRCLIB transport and native WPF controls;",
			"test clock is synthetic, not a claim of real Spotify playback."
		};
		bool flag = true;
		try
		{
			LyricsService source = new LyricsService();
			try
			{
				(string, string, string, string, double)[] array = new (string, string, string, string, double)[3]
				{
					("Word", "Yellow", "Coldplay", "Parachutes", 0.0),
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
							LyricResult result = Task.Run(() => source.GetAsync(entry.Title, entry.Artist, entry.Album, duration, cts.Token)).GetAwaiter().GetResult();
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
							list.Add("PASS: " + entry.Mode + " online provider -> native visible WPF -> PNG, cues=" + result.Lines.Count + " bytes=" + new FileInfo(text).Length);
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
