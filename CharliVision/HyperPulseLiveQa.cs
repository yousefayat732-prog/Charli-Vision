using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using NAudio.CoreAudioApi;
using NAudio.Wave.SampleProviders;

namespace CharliVision;

// QA-only live WASAPI + WPF rendering. The timestamps measure evaluated drawing
// commands, not physical scanout. Playback gain applies only to these test signals.
internal static class HyperPulseLiveQa
{
    private readonly record struct RenderRow(long Stamp, double Time, double Bass, double Mid,
        double High, double Max, double Saturation, double FrameMs, double CpuMs, double Radius, double Rms);
    private readonly record struct CaptureRow(long Stamp, double Peak, double Rms);
    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    internal static async void Run(string audioFolder, bool candidate)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        string label = candidate ? "candidate" : "legacy";
        string root = SettingsStore.DirectoryPath;
        Directory.CreateDirectory(root);
        Window? window = null;
        try
        {
            var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(x => !x.Primary)
                ?? System.Windows.Forms.Screen.PrimaryScreen;
            window = new Window
            {
                Title = "Charli Vision - HYPER PULSE QA - " + label,
                Width = 480, Height = 510,
                Background = new SolidColorBrush(Color.FromRgb(9, 15, 25)),
                ShowActivated = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = (screen?.WorkingArea.Left ?? 0) + 60,
                Top = (screen?.WorkingArea.Top ?? 0) + 60
            };
            window.Show();
            using var enumerator = new MMDeviceEnumerator();
            string? selected = Environment.GetEnvironmentVariable("CHARLI_HYPER_PULSE_QA_ENDPOINT");
            using var defaultEndpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            using var endpoint = string.IsNullOrWhiteSpace(selected)
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                    .FirstOrDefault(d => d.FriendlyName.Contains(selected, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("Requested test audio endpoint unavailable");
            using var renderCsv = new StreamWriter(Path.Combine(root, "live-" + label + ".csv"));
            using var captureCsv = new StreamWriter(Path.Combine(root, "capture-" + label + ".csv"));
            using var report = new StreamWriter(Path.Combine(root, "live-" + label + "-report.txt"));
            report.AutoFlush = true;
            renderCsv.WriteLine("case,time_ms,bass,mid,high,max_height,saturation_fraction,frame_ms,render_cpu_ms,wave_radius_with_glow,capture_rms,render_ticks");
            captureCsv.WriteLine("case,time_ms,peak,rms,capture_ticks");
            report.WriteLine("WASAPI loopback, WPF OnRender completion; NOT independent screen scanout");
            report.WriteLine("Playback gain=0.20; screen=" + screen?.DeviceName + "; source WAVs as supplied");
            report.WriteLine("Endpoint=" + endpoint.FriendlyName + "; is_default=" + (endpoint.ID == defaultEndpoint.ID) + "; mix_format=" + endpoint.AudioClient.MixFormat);
            var files = Directory.GetFiles(audioFolder, "*.wav").OrderBy(x => x).ToArray();
            if (files.Length != 9) throw new InvalidDataException("Expected nine test signals");
            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                using var audio = new AudioEngine { HyperPulseEnabled = candidate, Sensitivity = 1 };
                var capture = new ConcurrentQueue<CaptureRow>();
                audio.QaCaptureObserver = (stamp, peak, rms) => capture.Enqueue(new(stamp, peak, rms));
                var visual = new VinylVisual { HyperPulseEnabled = candidate, SmoothingFactor = 1 };
                window.Content = visual;
                visual.SetTrack(true, null, false);
                var rows = new List<RenderRow>(1000);
                var spectrum = new float[92];
                long start = 0, lastRender = 0, lastTick = Stopwatch.GetTimestamp();
                TimeSpan lastComposition = TimeSpan.MinValue;
                EventHandler ticking = (_, ev) =>
                {
                    if (ev is RenderingEventArgs args && args.RenderingTime == lastComposition) return;
                    if (ev is RenderingEventArgs re) lastComposition = re.RenderingTime;
                    long now = Stopwatch.GetTimestamp();
                    double dt = Math.Clamp(Ms(now - lastTick) / 1000, 0, .25);
                    lastTick = now;
                    audio.SnapshotInto(spectrum);
                    visual.Tick(dt, spectrum);
                };
                visual.QaRendered = stamp =>
                {
                    if (start == 0) return;
                    double bass = 0, mid = 0, high = 0, max = 0;
                    int saturated = 0;
                    for (int b = 0; b < 92; b++)
                    {
                        double hz = 50 * Math.Pow(240.0, (b + .5) / 92);
                        double v = visual.SpectrumValue(b);
                        if (hz < 180) bass = Math.Max(bass, v);
                        else if (hz <= 2500) mid = Math.Max(mid, v);
                        else high = Math.Max(high, v);
                        max = Math.Max(max, v);
                        if (v >= .94) saturated++;
                    }
                    rows.Add(new(stamp, Ms(stamp - start), bass, mid, high, max,
                        saturated / 92.0, lastRender == 0 ? 0 : Ms(stamp - lastRender),
                        visual.LastRenderMs, visual.QaWaveMaxRadius, audio.LastRms));
                    lastRender = stamp;
                };
                CompositionTarget.Rendering += ticking;
                try
                {
                    audio.StartForQa(endpoint);
                    if (!audio.Available) throw new InvalidOperationException("WASAPI loopback unavailable");
                    await Task.Delay(450);
                    if (capture.Any(x => x.Peak > .002))
                        throw new InvalidOperationException("Other audio detected; controlled test aborted without pausing user audio");
                    using var reader = new WaveFileReader(file);
                    using var player = new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 60);
                    var volume = new VolumeSampleProvider(reader.ToSampleProvider()) { Volume = .20f };
                    player.Init(volume.ToWaveProvider());
                    var process = Process.GetCurrentProcess();
                    TimeSpan cpu = process.TotalProcessorTime;
                    start = Stopwatch.GetTimestamp();
                    player.Play();
                    Task? evidence = null;
                    if (name == "08_mixed_rhythm")
                    {
                        var p1 = visual.PointToScreen(new System.Windows.Point(0, 0));
                        var p2 = visual.PointToScreen(new System.Windows.Point(visual.ActualWidth, visual.ActualHeight));
                        int x = (int)Math.Round(p1.X), y = (int)Math.Round(p1.Y);
                        int w = Math.Max(1, (int)Math.Round(p2.X - p1.X)), h = Math.Max(1, (int)Math.Round(p2.Y - p1.Y));
                        evidence = CaptureEvidence(root, label, x, y, w, h);
                    }
                    await Task.Delay(reader.TotalTime + TimeSpan.FromMilliseconds(350));
                    player.Stop();
                    long finish = Stopwatch.GetTimestamp();
                    long clipStart = start;
                    start = 0;
                    if (evidence != null)
                    {
                        try { await evidence; }
                        catch (Exception ex) { report.WriteLine("Evidence capture failed: " + ex.Message); }
                    }
                    process.Refresh();
                    report.WriteLine(FormattableString.Invariant(
                        $"{name}: render_frames={rows.Count}, capture_blocks={capture.Count}, cpu_ms={(process.TotalProcessorTime-cpu).TotalMilliseconds:F2}, elapsed_ms={Ms(finish-clipStart):F2}, working_set_bytes={process.WorkingSet64}, peak_working_set_bytes={process.PeakWorkingSet64}, private_bytes={process.PrivateMemorySize64}, dpi={VisualTreeHelper.GetDpi(visual).PixelsPerInchX:F1}"));
                    if (rows.Count < 20) throw new InvalidOperationException("Too few actual WPF renders");
                    foreach (var r in rows)
                        renderCsv.WriteLine(FormattableString.Invariant($"{name},{r.Time:F4},{r.Bass:F6},{r.Mid:F6},{r.High:F6},{r.Max:F6},{r.Saturation:F6},{r.FrameMs:F4},{r.CpuMs:F4},{r.Radius:F4},{r.Rms:F8},{r.Stamp}"));
                    foreach (var c in capture)
                        captureCsv.WriteLine(FormattableString.Invariant($"{name},{Ms(c.Stamp-clipStart):F4},{c.Peak:F8},{c.Rms:F8},{c.Stamp}"));
                    renderCsv.Flush(); captureCsv.Flush();
                }
                finally
                {
                    start = 0;
                    CompositionTarget.Rendering -= ticking;
                    visual.QaRendered = null;
                    audio.QaCaptureObserver = null;
                    audio.Stop();
                }
                await Task.Delay(150);
            }
            report.WriteLine("COMPLETE: all nine playback cases");
            window.Close();
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(root, "live-" + label + "-error.txt"), ex.ToString());
            window?.Close();
            Application.Current.Shutdown(1);
        }
    }

    private static Task CaptureEvidence(string root, string label, int x, int y, int width, int height) =>
        Task.Run(async () =>
        {
            string folder = Path.Combine(root, "motion-" + label);
            Directory.CreateDirectory(folder);
            await Task.Delay(450);
            for (int i = 0; i < 30; i++)
            {
                using var bitmap = new System.Drawing.Bitmap(width, height);
                using var graphics = System.Drawing.Graphics.FromImage(bitmap);
                graphics.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(width, height));
                bitmap.Save(Path.Combine(folder, $"{i:D3}.png"), System.Drawing.Imaging.ImageFormat.Png);
                await Task.Delay(90);
            }
            // Screen captures are genuine; the GIF assembles those frames only.
            var encoder = new GifBitmapEncoder();
            foreach (string file in Directory.GetFiles(folder, "*.png").OrderBy(f => f))
            {
                var decoder = BitmapDecoder.Create(new Uri(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var meta = new BitmapMetadata("gif");
                meta.SetQuery("/grctlext/Delay", (ushort)10);
                meta.SetQuery("/grctlext/Disposal", (byte)2);
                encoder.Frames.Add(BitmapFrame.Create(decoder.Frames[0], null, meta, null));
            }
            using var output = File.Create(Path.Combine(root, "motion-" + label + ".gif"));
            encoder.Save(output);
        });
}
