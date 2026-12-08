using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using NAudio.Wave;

namespace CharliVision;

// Offline QA uses the exact supplied WAV PCM and the real DSP and animation
// methods. The sample-clock ticks are NOT display-present or loopback telemetry.
internal static class HyperPulseOfflineQa
{
    internal static int Run(string audioFolder, bool candidate)
    {
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        string label = candidate ? "candidate" : "baseline";
        string output = Path.Combine(SettingsStore.DirectoryPath, "offline-" + label + ".csv");
        try
        {
            using var csv = new StreamWriter(output);
            csv.WriteLine("case,time_ms,bass,mid,high,max_height,saturation_fraction,frame_ms,processing_ms,measurement_kind");
            var files = Directory.GetFiles(audioFolder, "*.wav").OrderBy(x => x).ToArray();
            if (files.Length != 9) throw new InvalidDataException("Expected nine supplied test signals");
            foreach (string file in files)
            {
                using var reader = new WaveFileReader(file);
                var input = reader.ToSampleProvider();
                int rate = input.WaveFormat.SampleRate, channels = input.WaveFormat.Channels;
                int step = Math.Max(1, rate / 60);
                var buffer = new float[step * channels];
                using var audio = new AudioEngine();
                var visual = new VinylVisual();
                typeof(AudioEngine).GetProperty("HyperPulseEnabled")?.SetValue(audio, candidate);
                typeof(VinylVisual).GetProperty("HyperPulseEnabled")?.SetValue(visual, candidate);
                MethodInfo? stereo = typeof(AudioEngine).GetMethod("ProcessInterleavedSamplesForTest", BindingFlags.NonPublic | BindingFlags.Instance);
                visual.SetTrack(true, null, false);
                long elapsed = 0;
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (count % channels != 0) throw new InvalidDataException("Unaligned WAV frame");
                    var sw = Stopwatch.StartNew();
                    int frames = count / channels;
                    if (stereo != null && candidate)
                    {
                        stereo.Invoke(audio, new object[] { count == buffer.Length ? buffer : buffer.Take(count).ToArray(), channels, rate });
                    }
                    else
                    {
                        var mono = new float[frames];
                        for (int i = 0; i < frames; i++)
                        {
                            for (int c = 0; c < channels; c++) mono[i] += buffer[i * channels + c];
                            mono[i] /= channels;
                        }
                        audio.ProcessMonoSamplesForTest(mono, rate);
                    }
                    double dt = frames / (double)rate;
                    visual.Tick(dt, audio.Snapshot());
                    elapsed += frames;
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
                    sw.Stop();
                    csv.WriteLine(FormattableString.Invariant(
                        $"{Path.GetFileNameWithoutExtension(file)},{1000.0 * elapsed / rate:F4},{bass:F6},{mid:F6},{high:F6},{max:F6},{saturated / 92.0:F6},{dt * 1000:F4},{sw.Elapsed.TotalMilliseconds:F4},offline_sample_clock"));
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(SettingsStore.DirectoryPath, "offline-" + label + "-error.txt"), ex.ToString());
            return 1;
        }
    }
}
