using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharliVision;

public static class LocalAlignmentSmokeTest
{
	public static bool Run()
	{
		List<string> list = new List<string>
		{
			"CHARLI VISION — LOCAL ALIGNMENT REAL END-TO-END TEST",
			DateTimeOffset.Now.ToString("u"),
			"User-owned Windows-generated speech WAV; never Spotify-protected audio."
		};
		bool flag = false;
		try
		{
			if (!LocalAlignmentService.TryGetConfig(out LocalAlignmentService.EnvironmentConfig? result) || result is null)
			{
				throw new InvalidOperationException("Local AI environment not configured");
			}
			string? directoryName = Path.GetDirectoryName(result.Worker) ?? throw new InvalidDataException("Missing worker directory");
			string audio = Path.Combine(directoryName, "tests", "demo-voice.wav");
			string text = Path.Combine(directoryName, "tests", "demo-voice.txt");
			if (!File.Exists(audio) || !File.Exists(text))
			{
				throw new FileNotFoundException("Owned test WAV/TXT not available");
			}
			CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6L));
			try
			{
				LocalAlignmentService.Preview result2 = Task.Run(() => LocalAlignmentService.AlignAsync(audio, text, "en", null, timeout.Token)).GetAwaiter().GetResult();
				IReadOnlyList<LyricLine> readOnlyList = WordLyricsParser.ParseLyricsfile(result2.ToLyricsfile());
				list.Add("WORKER=Local CTC CPU");
				list.Add($"WORDS={result2.MatchedWords}/{result2.SourceWords}");
				list.Add($"LINES={result2.Lines.Count}");
				list.Add($"COVERAGE={result2.Coverage}");
				list.Add($"UNCERTAIN_LINES={result2.UncertainLines.Count}");
				list.Add("YAML_ROUNDTRIP_LINES=" + readOnlyList.Count);
				AlignmentPreviewWindow alignmentPreviewWindow = new AlignmentPreviewWindow(result2, AlbumPalette.Default);
				try
				{
					alignmentPreviewWindow.Show();
					TimeSpan position = (readOnlyList.FirstOrDefault((LyricLine x) =>
					{
						IReadOnlyList<LyricWord>? words = x.Words;
						return words != null && words.Count > 0;
					}) ?? throw new InvalidDataException("No actual word timing")).Words?[0].Start + TimeSpan.FromMilliseconds(170L) ?? throw new InvalidDataException("Missing timed words");
					alignmentPreviewWindow.RenderAt(position);
					bool flag2 = alignmentPreviewWindow.CurrentWordIndex == 0;
					list.Add("WPF_KARAOKE_HIGHLIGHT=" + flag2);
					alignmentPreviewWindow.UpdateLayout();
					int pixelWidth = Math.Max(640, (int)Math.Ceiling(alignmentPreviewWindow.ActualWidth));
					int pixelHeight = Math.Max(320, (int)Math.Ceiling(alignmentPreviewWindow.ActualHeight));
					RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96.0, 96.0, PixelFormats.Pbgra32);
					renderTargetBitmap.Render(alignmentPreviewWindow);
					PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder();
					pngBitmapEncoder.Frames.Add(BitmapFrame.Create(renderTargetBitmap));
					string text2 = Path.Combine(SettingsStore.DirectoryPath, "alignment-karaoke-preview.png");
					using (FileStream stream = File.Create(text2))
					{
						pngBitmapEncoder.Save(stream);
					}
					list.Add("SCREENSHOT=" + text2);
					flag = flag2 && readOnlyList.Count == result2.Lines.Count && result2.MatchedWords >= 5 && result2.HasWordTiming;
				}
				finally
				{
					alignmentPreviewWindow.Close();
				}
			}
			finally
			{
				if (timeout != null)
				{
					((IDisposable)timeout).Dispose();
				}
			}
		}
		catch (Exception ex)
		{
			list.Add("FAILED=" + ex.GetType().Name + ": " + ex.Message);
			SettingsStore.Log(ex);
		}
		list.Add("RESULT=" + (flag ? "PASS" : "FAIL"));
		try
		{
			Directory.CreateDirectory(SettingsStore.DirectoryPath);
			File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "alignment-selftest.txt"), list);
		}
		catch
		{
		}
		return flag;
	}
}
