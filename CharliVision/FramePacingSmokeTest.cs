using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CharliVision;

public static class FramePacingSmokeTest
{
	public static void RunBlocking(Application application, string mode)
	{
		DispatcherFrame frame = new DispatcherFrame();
		Start(application, frame, mode);
		Dispatcher.PushFrame(frame);
	}

	private static void Start(Application application, DispatcherFrame frame, string mode)
	{
		List<string> log = new List<string>
		{
			"CHARLI VISION — WPF FRAME PACING MEASUREMENT",
			DateTimeOffset.Now.ToString("u"),
			"Measurement = UI render callback spacing, not GPU present timestamps.",
			"Test uses a separate visible WPF window and deterministic test art."
		};
		FramePacingStats stats = new FramePacingStats();
		bool nativeMode = mode == "Native";
		log.Add("WPF_TIER=" + (RenderCapability.Tier >> 16));
		FramePacingStats compositorCallbacks = new FramePacingStats();
		VinylQuality quality = ((!(mode == "Light")) ? ((mode == "Balanced") ? VinylQuality.Balanced : VinylQuality.Cinematic) : VinylQuality.UltraLight);
		log.Add("QUALITY=" + quality);
		VinylVisual vinyl = new VinylVisual
		{
			Width = 350.0,
			Height = 350.0,
			CenterTransparent = true,
			CoverRotates = true
		};
		vinyl.SetQuality(quality);
		if (mode == "Linear")
		{
			RenderOptions.SetBitmapScalingMode(vinyl, BitmapScalingMode.LowQuality);
		}
		vinyl.SetTrack(playing: true, MakeTestArt(), changed: true);
		UIElement display = vinyl;
		RotateTransform rotateTransform = null;
		if (nativeMode)
		{
			vinyl.Measure(new Size(350.0, 350.0));
			vinyl.Arrange(new Rect(0.0, 0.0, 350.0, 350.0));
			RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(350, 350, 96.0, 96.0, PixelFormats.Pbgra32);
			renderTargetBitmap.Render(vinyl);
			renderTargetBitmap.Freeze();
			rotateTransform = new RotateTransform();
			Image image = new Image
			{
				Width = 350.0,
				Height = 350.0,
				Source = renderTargetBitmap,
				RenderTransformOrigin = new Point(0.5, 0.5),
				RenderTransform = rotateTransform,
				CacheMode = new BitmapCache()
			};
			display = image;
			log.Add("NATIVE_COMPARATOR=static full-disc bitmap; audio bars do not update");
		}
		Window window = new Window
		{
			Title = "CHARLI VISION - Vinyl Frame Diagnostics",
			Width = 390.0,
			Height = 390.0,
			ResizeMode = ResizeMode.NoResize,
			Background = new SolidColorBrush(Color.FromRgb(8, 15, 22)),
			Topmost = true,
			ShowInTaskbar = true,
			WindowStartupLocation = WindowStartupLocation.CenterScreen,
			Content = new Grid
			{
				Children = { display }
			}
		};
		long first = Stopwatch.GetTimestamp();
		long prior = first;
		TimeSpan cpuAtStart = Process.GetCurrentProcess().TotalProcessorTime;
		if (nativeMode)
		{
			rotateTransform?.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0.0, 12000.0, TimeSpan.FromSeconds(60L))
			{
				RepeatBehavior = RepeatBehavior.Forever
			}, HandoffBehavior.SnapshotAndReplace);
		}
		FramePacingScheduler scheduler = new FramePacingScheduler();
		double targetMs;
		if (mode == "High")
		{
			targetMs = 5.555555555555555;
		}
		else
		{
			targetMs = ((mode == "Smooth") ? 8.333333333333334 : 16.666666666666668);
		}
		long renderUpdates = 0L;
		bool done = false;
		EventHandler callback = null;
		DispatcherTimer timer = null;
		callback = (object? _, EventArgs _) =>
		{
			if (!done)
			{
				long timestamp = Stopwatch.GetTimestamp();
				compositorCallbacks.AddFrame(timestamp, 5.555555555555555);
				double monotonicSeconds = (double)(timestamp - first) / (double)Stopwatch.Frequency;
				if (nativeMode)
				{
					stats.AddFrame(timestamp, 5.555555555555555);
					renderUpdates++;
				}
				else if (scheduler.ShouldUpdate(monotonicSeconds, targetMs))
				{
					stats.AddFrame(timestamp, targetMs);
					double dt = (double)(timestamp - prior) / (double)Stopwatch.Frequency;
					prior = timestamp;
					vinyl.Tick(dt, null);
					renderUpdates++;
				}
			}
		};
		List<string> checkpoints = new List<string>();
		DispatcherTimer monitor = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(10L)
		};
		if (mode == "Long")
		{
			monitor.Tick += (object? _, EventArgs _) =>
			{
				FramePacingSample sample = stats.GetSample();
				using Process process = Process.GetCurrentProcess();
				checkpoints.Add($"T+{(double)(Stopwatch.GetTimestamp() - first) / (double)Stopwatch.Frequency:F0}s p95={sample.P95Ms:F2}ms RAM={(double)process.WorkingSet64 / 1048576.0:F1}MB missed={sample.EstimatedMisses}");
			};
			monitor.Start();
		}
		timer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds((mode == "Long") ? 125 : 6)
		};
		timer.Tick += (object? _, EventArgs _) =>
		{
			if (!done)
			{
				done = true;
				timer.Stop();
				monitor.Stop();
				CompositionTarget.Rendering -= callback;
				if (mode == "Long")
				{
					log.AddRange(checkpoints);
				}
				FramePacingSample sample = stats.GetSample();
				FramePacingSample sample2 = compositorCallbacks.GetSample();
				log.Add("RAW_CALLBACKS=" + sample2.Samples);
				log.Add("RAW_CALLBACK_P50_MS=" + sample2.MedianMs.ToString("F2"));
				log.Add("RAW_CALLBACK_P95_MS=" + sample2.P95Ms.ToString("F2"));
				log.Add("RENDER_UPDATES=" + renderUpdates);
				log.Add("MEASURED_UI_CALLBACKS=" + sample.Samples);
				log.Add("MEAN_MS=" + sample.MeanMs.ToString("F2"));
				log.Add("P50_MS=" + sample.MedianMs.ToString("F2"));
				log.Add("P95_MS=" + sample.P95Ms.ToString("F2"));
				log.Add("P99_MS=" + sample.P99Ms.ToString("F2"));
				log.Add("MAX_MS=" + sample.MaxMs.ToString("F2"));
				log.Add("ESTIMATED_BUDGET_MISSES=" + sample.EstimatedMisses);
				log.Add("VINYL_ONRENDER_MS=" + vinyl.LastRenderMs.ToString("F3"));
				Process currentProcess = Process.GetCurrentProcess();
				log.Add("RAM_MB=" + ((double)currentProcess.WorkingSet64 / 1048576.0).ToString("F1"));
				log.Add("CPU_ONE_CORE_PERCENT=" + ((currentProcess.TotalProcessorTime - cpuAtStart).TotalSeconds / Math.Max(0.1, (double)(Stopwatch.GetTimestamp() - first) / (double)Stopwatch.Frequency) * 100.0).ToString("F1"));
				bool flag = sample.Samples >= 25 && (nativeMode || vinyl.LastRenderMs > 0.0);
				try
				{
					window.UpdateLayout();
					RenderTargetBitmap renderTargetBitmap2 = new RenderTargetBitmap(350, 350, 96.0, 96.0, PixelFormats.Pbgra32);
					renderTargetBitmap2.Render(display);
					PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder
					{
						Frames = { BitmapFrame.Create(renderTargetBitmap2) }
					};
					string text = Path.Combine(SettingsStore.DirectoryPath, "ultimate-vinyl-frame-preview.png");
					Directory.CreateDirectory(SettingsStore.DirectoryPath);
					using (FileStream stream = File.Create(text))
					{
						pngBitmapEncoder.Save(stream);
					}
					log.Add("SCREENSHOT=" + text);
				}
				catch (Exception ex)
				{
					log.Add("SCREENSHOT_ERROR=" + ex.Message);
				}
				log.Add("RESULT=" + (flag ? "PASS" : "INSUFFICIENT_VISIBLE_FRAMES"));
				try
				{
					Directory.CreateDirectory(SettingsStore.DirectoryPath);
					File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "ultimate-frame-test-" + mode + ".txt"), log);
				}
				catch
				{
				}
				frame.Continue = false;
				window.Close();
				application.Shutdown((!flag) ? 2 : 0);
			}
		};
		window.Closed += (object? _, EventArgs _) =>
		{
			if (!done)
			{
				done = true;
				timer?.Stop();
				monitor.Stop();
				CompositionTarget.Rendering -= callback;
				log.Add("RESULT=CLOSED_EARLY");
				try
				{
					Directory.CreateDirectory(SettingsStore.DirectoryPath);
					File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "ultimate-frame-test-" + mode + ".txt"), log);
				}
				catch
				{
				}
				frame.Continue = false;
				application.Shutdown(2);
			}
		};
		window.Show();
		window.Activate();
		CompositionTarget.Rendering += callback;
		timer.Start();
	}

	private static BitmapSource MakeTestArt()
	{
		DrawingVisual drawingVisual = new DrawingVisual();
		using (DrawingContext drawingContext = drawingVisual.RenderOpen())
		{
			drawingContext.DrawRectangle(new SolidColorBrush(Color.FromRgb(12, 38, 65)), null, new Rect(0.0, 0.0, 256.0, 256.0));
			Pen pen = new Pen(new SolidColorBrush(Color.FromRgb(65, 211, 225)), 15.0);
			pen.Freeze();
			drawingContext.DrawLine(pen, new Point(10.0, 236.0), new Point(240.0, 20.0));
			drawingContext.DrawEllipse(new SolidColorBrush(Color.FromRgb(226, 108, 72)), null, new Point(128.0, 128.0), 60.0, 60.0);
		}
		RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(256, 256, 96.0, 96.0, PixelFormats.Pbgra32);
		renderTargetBitmap.Render(drawingVisual);
		renderTargetBitmap.Freeze();
		return renderTargetBitmap;
	}
}
