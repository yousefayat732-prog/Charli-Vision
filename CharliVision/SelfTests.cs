using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Resources;
using Velopack;

namespace CharliVision;

public static class SelfTests
{
	private sealed class StubLyricsHttp : HttpMessageHandler
	{
		private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handle;

		public int Calls;

		public StubLyricsHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle)
		{
			_handle = handle;
		}

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
		{
			Interlocked.Increment(ref Calls);
			return await _handle(request, ct);
		}

		public static HttpResponseMessage Json(string json)
		{
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(json, Encoding.UTF8, "application/json")
			};
		}
	}

	public static bool Run()
	{
		List<string> report = new List<string> { "Charli Vision Chromatic Lyrics self-tests (no user music data): " + DateTimeOffset.Now.ToString("u") };
		int failed = 0;
        Check("OMNISYNC automatic retries stop after three attempts and can be reset", () =>
        {
            var host = new MainWindow();
            var type = typeof(MainWindow); const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var settings = (AppSettings)(type.GetField("_settings", flags)?.GetValue(host) ?? throw new InvalidOperationException("Settings unavailable"));
            settings.OmniEnabled = true; settings.OmniAutomaticAi = true; settings.GenesisEnabled = true; settings.AutoLyricsSearch = true;
            settings.OmniMusicFolders = new List<string> { Path.GetTempPath() };
            string id = "retry-test";
            void Set(string field, object value) => (type.GetField(field, flags) ?? throw new InvalidOperationException(field)).SetValue(host, value);
            Set("_displayKey", id); Set("_omniIdentity", id); Set("_omniAttempts", 3); Set("_omniRetryAfter", DateTimeOffset.MinValue);
            var state = new TrackState("Sample Song", "Sample Artist", "Sample Album", true, null, TimeSpan.FromSeconds(180));
            var method = type.GetMethod("TryOmniUpgradeAsync", flags) ?? throw new InvalidOperationException("Retry method unavailable");
            ((Task)(method.Invoke(host, new object[] { state, id, CancellationToken.None }) ?? throw new InvalidOperationException())).GetAwaiter().GetResult();
            if (!host.OmniStatus.Contains("drei Versuchen", StringComparison.Ordinal)) return false;
            if ((DateTimeOffset)(type.GetField("_omniRetryAfter", flags)?.GetValue(host) ?? DateTimeOffset.MinValue) != DateTimeOffset.MaxValue) return false;
            host.RetryOmni();
            if ((int)(type.GetField("_omniAttempts", flags)?.GetValue(host) ?? -1) != 0) return false;
            settings.GenesisProfile = "Gaming";
            ((Task)(method.Invoke(host, new object[] { state, id, CancellationToken.None }) ?? throw new InvalidOperationException())).GetAwaiter().GetResult();
            return host.OmniStatus.Contains("Gaming-Schutz", StringComparison.Ordinal) &&
                   (int)(type.GetField("_omniAttempts", flags)?.GetValue(host) ?? -1) == 0;
        });
        Check("GENESIS CUDA integrity rejects missing, additional and modified DLLs", () => Task.Run(async () =>
        {
            string root=Path.Combine(Path.GetTempPath(),"cv-cuda-qa-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            byte[] data=Encoding.UTF8.GetBytes("synthetic QA DLL bytes");
            var expected=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){{"test.dll",Convert.ToHexString(SHA256.HashData(data))}};
            string path=Path.Combine(root,"test.dll");
            async Task<bool> Reject()
            {
                try{await GenesisCudaIntegrity.VerifyFilesAsync(root,expected,CancellationToken.None);return false;}
                catch(InvalidDataException){return true;}
            }
            try
            {
                File.WriteAllBytes(path,data);
                await GenesisCudaIntegrity.VerifyFilesAsync(root,expected,CancellationToken.None);
                data[0]^=1;File.WriteAllBytes(path,data);
                if(!await Reject())return false;
                data[0]^=1;File.WriteAllBytes(path,data);
                File.WriteAllBytes(Path.Combine(root,"extra.dll"),data);
                if(!await Reject())return false;
                File.Delete(Path.Combine(root,"extra.dll"));File.Delete(path);
                return await Reject();
            }
            finally{Directory.Delete(root,true);}
        }).GetAwaiter().GetResult());
        Check("GENESIS gaming protection rechecks queued jobs before starting work", () => Task.Run(async () =>
        {
            int fullscreen=0, calls=0;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var held=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var first=GenesisJobs.RunWithProbe(new GenesisOptions(GamingProtection:false),async ct=>{
                entered.TrySetResult(true);
                return await held.Task.WaitAsync(ct);
            },timeout.Token,()=>false);
            await entered.Task.WaitAsync(timeout.Token);
            var second=GenesisJobs.RunWithProbe(new GenesisOptions(),ct=>{
                Interlocked.Increment(ref calls);return Task.FromResult(true);
            },timeout.Token,()=>Volatile.Read(ref fullscreen)==1);
            Volatile.Write(ref fullscreen,1);
            held.TrySetResult(true);
            await first;
            try{await second;return false;}
            catch(InvalidOperationException ex) when(ex.Message.Contains("Gaming-Schutz",StringComparison.Ordinal)){}
            Volatile.Write(ref fullscreen,0);
            bool next=await GenesisJobs.RunWithProbe(new GenesisOptions(),ct=>Task.FromResult(true),timeout.Token,()=>false);
            return calls==0 && next;
        }).GetAwaiter().GetResult());
        Check("GENESIS gaming protection cancels active work and releases gate", () => Task.Run(async () =>
        {
            int fullscreen=0;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var active=GenesisJobs.RunWithProbe(new GenesisOptions(),async ct=>{
                entered.TrySetResult(true);
                await Task.Delay(Timeout.Infinite,ct);
                return true;
            },timeout.Token,()=>Volatile.Read(ref fullscreen)==1);
            await entered.Task.WaitAsync(timeout.Token);
            Volatile.Write(ref fullscreen,1);
            try{await active;return false;}
            catch(OperationCanceledException) when(!timeout.IsCancellationRequested){}
            Volatile.Write(ref fullscreen,0);
            return await GenesisJobs.RunWithProbe(new GenesisOptions(),ct=>Task.FromResult(true),timeout.Token,()=>false);
        }).GetAwaiter().GetResult());
        Check("Playback clock: two-hour simulated timeline has no cumulative drift", () =>
        {
            var clock = new PrecisionPlaybackClock();
            long startTicks = PrecisionPlaybackClock.Stamp(), frequency = Stopwatch.Frequency;
            var startUtc = DateTimeOffset.UtcNow;
            var duration = TimeSpan.FromSeconds(8000);
            double maximumErrorMs = 0;
            for (int second = 0; second <= 7200; second += 5)
            {
                double sourceSeconds = second == 0 ? 0 : second - .2;
                var sample = new PlaybackClock(TimeSpan.FromSeconds(sourceSeconds), duration, startUtc.AddSeconds(sourceSeconds), Playing: true, Valid: true);
                clock.Update(sample, 1, startTicks + second * frequency, startUtc.AddSeconds(second), newTrack: second == 0);
                for (int offset = 0; offset < 5 && second + offset <= 7200; offset++)
                {
                    var position = clock.Estimated(startTicks + (second + offset) * frequency);
                    if (!position.HasValue) return false;
                    maximumErrorMs = Math.Max(maximumErrorMs, Math.Abs(position.Value.TotalMilliseconds - (second + offset) * 1000.0));
                }
            }
            return maximumErrorMs <= 100;
        });
        Check("Lyrics animation settings buttons select all three modes", () =>
        {
            var host = new MainWindow();
            var settings = (AppSettings)(typeof(MainWindow).GetField("_settings", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(host) ?? throw new InvalidOperationException("Settings unavailable"));
            var keyWindow = new Window();
            new WindowInteropHelper(keyWindow).EnsureHandle();
            using var hotkeys = new HotkeyManager(keyWindow, settings, _ => { }, _ => { });
            var dialog = new SettingsWindow(host, settings, hotkeys, suppressPersistenceForQa: true);
            var select = typeof(SettingsWindow).GetMethod("Select", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Settings navigation unavailable");
            select.Invoke(dialog, new object[] { "Lyrics" });
            static IEnumerable<System.Windows.Controls.Button> Buttons(DependencyObject parent)
            {
                foreach (object child in LogicalTreeHelper.GetChildren(parent))
                {
                    if (child is System.Windows.Controls.Button button) yield return button;
                    if (child is DependencyObject node) foreach (var nested in Buttons(node)) yield return nested;
                }
            }
            foreach (var item in new[] { (Label: "Liquid-Welle", Value: "Liquid"), (Label: "Pulse", Value: "Pulse"), (Label: "Klassisch", Value: "Classic") })
            {
                var button = Buttons(dialog).FirstOrDefault(x => x.Content is string label && label == item.Label);
                if (button == null) return false;
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                if (settings.LyricsAnimationMode != item.Value) return false;
            }
            return true;
        });
        Check("Liquid text handles Arabic and emoji without splitting grapheme clusters", () =>
        {
            foreach (string text in new[] { "سلام", "A👩‍🎤B", "e\u0301lan" })
            {
                var canvas = new Canvas(); var motion = new LyricMotion(canvas);
                motion.Configure(570, 1, false, .5);
                var lines = new[] { new LyricLine(TimeSpan.Zero, text, new[] { new LyricWord(TimeSpan.Zero, TimeSpan.FromSeconds(2), text) }) };
                motion.Show(lines, 0, 0, 0); motion.SetAnimationMode("Liquid"); motion.SetPlayback(TimeSpan.FromSeconds(.7), true);
                var row = (TextBlock)canvas.Children[0]; var run = (Run)row.Inlines.FirstInline;
                if (row.Text != text || run.TextEffects.Count != System.Globalization.StringInfo.ParseCombiningCharacters(text).Length) return false;
                motion.SetPlayback(TimeSpan.FromSeconds(2), true);
                if (run.TextEffects.Count != 0) return false;
            }
            return true;
        });
        Check("Liquid animation precomputed phase preserves the wave curve", () =>
        {
            foreach (int count in new[] { 1, 2, 5, 30 })
            for (int i = 0; i < count; i++)
            for (int sample = 0; sample <= 20; sample++)
            {
                double p = sample / 20.0, phase = count > 1 ? 2 * Math.PI * .45 * i / (count - 1) : 0;
                double fast = WordMotionCurve.WavePrepared(Math.Sin(Math.PI * p), Math.Sin(2 * Math.PI * p), Math.Cos(2 * Math.PI * p), Math.Sin(phase), Math.Cos(phase));
                if (Math.Abs(fast - WordMotionCurve.Wave(p, i, count)) > 1e-10) return false;
            }
            return true;
        });
        Check("GENESIS cache identity changes with model revisions and installed models", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "vision-model-state-" + Guid.NewGuid().ToString("N"));
            try
            {
                string refs = Path.Combine(root, "asr-models", "models--example", "refs");
                Directory.CreateDirectory(refs);
                string current = Path.Combine(refs, "main");
                File.WriteAllText(current, "revision-a");
                string? first = GenesisTranscription.ModelStateFingerprint(root);
                File.WriteAllText(current, "revision-b");
                string? second = GenesisTranscription.ModelStateFingerprint(root);
                string model = Path.Combine(root, "asr-models", "models--second", "snapshots", "revision-c");
                Directory.CreateDirectory(model); File.WriteAllText(Path.Combine(model, "model.bin"), "model");
                string? third = GenesisTranscription.ModelStateFingerprint(root);
                return first != null && second != null && third != null && first != second && second != third && third == GenesisTranscription.ModelStateFingerprint(root);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        Check("Updater rejects downgrades and preview targets from RC2 and Stable", () =>
        {
            return !VisionUpdateService.IsNewer("12.1.0-rc.2", "3.0.0") &&
                   !VisionUpdateService.IsNewer("12.2.0", "12.1.0") &&
                   !VisionUpdateService.IsNewer("12.2.0", "12.3.0-rc.1") &&
                   !VisionUpdateService.IsNewer("12.2.0", "12.2.0") &&
                   VisionUpdateService.IsNewer("12.1.0-rc.2", "12.2.0") &&
                   VisionUpdateService.IsNewer("12.2.0-rc.1", "12.2.0");
        });
        Check("Lyrics: alternative metadata results survive a cache restart", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "vision-alt-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                string key = LyricsService.SongKey("Example Song", "Example Artist", "Album", TimeSpan.FromSeconds(180));
                var result = new LyricResult(new[] { new LyricLine(TimeSpan.FromSeconds(1), "Sample line") }, "line", true, "LRCLIB (alternative Metadaten)", "Line");
                new PersistentLyricsCache(root).Write(key, result);
                var loaded = new PersistentLyricsCache(root).Read(key);
                return loaded?.Quality == "Line" && loaded.Lines.Count == 1 && loaded.Lines[0].Text == "Sample line";
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        Check("Lyrics metadata rejects conflicting featured artists without rejecting missing collaborator metadata", () =>
        {
            using var matching = JsonDocument.Parse("{\"trackName\":\"Test Song\",\"artistName\":\"Artist Alpha & Guest Beta\",\"duration\":180}");
            using var wrong = JsonDocument.Parse("{\"trackName\":\"Test Song\",\"artistName\":\"Artist Alpha, Guest Gamma\",\"duration\":180}");
            using var incomplete = JsonDocument.Parse("{\"trackName\":\"Test Song\",\"artistName\":\"Artist Alpha\",\"duration\":180}");
            return LyricsService.MetadataMatches(matching.RootElement, "Test Song", "Artist Alpha, Guest Beta", "", TimeSpan.FromSeconds(180)) &&
                   !LyricsService.MetadataMatches(wrong.RootElement, "Test Song", "Artist Alpha, Guest Beta", "", TimeSpan.FromSeconds(180)) &&
                   LyricsService.MetadataMatches(incomplete.RootElement, "Test Song", "Artist Alpha, Guest Beta", "", TimeSpan.FromSeconds(180));
        });
        Check("Lyrics: provider outages are distinct from missing results with LRCLIB disabled", () =>
        {
            foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable })
            {
                using var transport = new StubLyricsHttp((req, ct) => Task.FromResult(new HttpResponseMessage(status)));
                using var service = new LyricsService(transport);
                service.ConfigureOmni(new AppSettings { OmniLrclib = false, OmniBetter = false, OmniOvh = true });
                var result = Task.Run(() => service.GetAsync("Sample Original", "Sample Singer", "", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
                bool error = result.Status.Contains("nicht erreichbar", StringComparison.OrdinalIgnoreCase);
                if (error != (status == HttpStatusCode.ServiceUnavailable)) return false;
            }
            return true;
        });
        Check("Lyrics animation mode follows profiles while older profiles preserve current setting", () =>
        {
            var source = new AppSettings { LyricsAnimationMode = "Liquid" };
            var profile = VisionProfiles.Capture(source);
            var target = new AppSettings { LyricsAnimationMode = "Pulse" };
            VisionProfiles.Apply(target, profile);
            if (target.LyricsAnimationMode != "Liquid") return false;
            target.LyricsAnimationMode = "Pulse";
            VisionProfiles.Apply(target, profile with { LyricsAnimationMode = null });
            return target.LyricsAnimationMode == "Pulse";
        });
        Check("Lyrics animation modes persist and handle Unicode across color modes", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "vision-animation-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                string file = Path.Combine(root, "settings.json");
                SettingsStore.SaveTo(file, new AppSettings { LyricsAnimationMode = "Liquid" });
                if (SettingsStore.LoadFrom(file).LyricsAnimationMode != "Liquid") return false;
                foreach (var color in new[] { "White", "Black" })
                {
                    var canvas = new Canvas(); var motion = new LyricMotion(canvas);
                    motion.Configure(570, 1, false, .5);
                    motion.ConfigureBlack(BlackInkOptions.From(new AppSettings { LyricsTextColor = color }), Colors.CornflowerBlue);
                    var lines = new[] { new LyricLine(TimeSpan.Zero, "e\u0301lan", new[] { new LyricWord(TimeSpan.Zero, TimeSpan.FromSeconds(2), "e\u0301lan") }) };
                    motion.Show(lines, 0, 0, 0); motion.SetAnimationMode("Liquid"); motion.SetPlayback(TimeSpan.FromSeconds(.7), true);
                    var run = (Run)((TextBlock)canvas.Children[0]).Inlines.FirstInline;
                    if (run.TextEffects.Count != 4) return false;
                    motion.SetAnimationMode("Pulse"); motion.SetPlayback(TimeSpan.FromSeconds(2), true);
                    if (run.TextEffects.Count != 0) return false;
                    motion.Clear();
                }
                return true;
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        Check("Lyrics animation modes switch and clear per-character effects", () =>
        {
            var canvas = new Canvas();
            var motion = new LyricMotion(canvas);
            motion.Configure(570, 1, false, .5);
            var lines = new[] { new LyricLine(TimeSpan.Zero, "Welle", new[] { new LyricWord(TimeSpan.Zero, TimeSpan.FromSeconds(2), "Welle") }) };
            motion.Show(lines, 0, 0, 0);
            var text = (TextBlock)canvas.Children[0];
            var run = (Run)text.Inlines.FirstInline;
            motion.SetAnimationMode("Liquid");
            motion.SetPlayback(TimeSpan.FromSeconds(.6), true);
            bool wave = run.TextEffects.Count == 5 && run.TextEffects.Select(effect => effect.Transform.Value.OffsetY).Distinct().Count() > 1;
            Capture("liquid");
            motion.SetAnimationMode("Pulse");
            motion.SetPlayback(TimeSpan.FromSeconds(1), true);
            bool pulse = run.TextEffects.Count == 1 && run.TextEffects[0].Transform.Value.OffsetY < 0;
            Capture("pulse");
            motion.SetPlayback(TimeSpan.FromSeconds(1), false);
            bool reduced = run.TextEffects.Count == 0;
            motion.SetAnimationMode("Classic");
            motion.SetPlayback(TimeSpan.FromSeconds(.5), true);
            bool classic = run.TextEffects.Count == 1;
            Capture("classic");
            motion.Clear();
            return wave && pulse && reduced && classic && WordMotionCurve.NormalizeMode("unknown") == "Classic";
            void Capture(string name)
            {
                if (Environment.GetEnvironmentVariable("CHARLI_FINALITY_CAPTURE") != "1") return;
                canvas.Width = 570; canvas.Height = 308;
                canvas.Measure(new Size(570, 308)); canvas.Arrange(new Rect(0, 0, 570, 308)); canvas.UpdateLayout();
                var bitmap = new RenderTargetBitmap(570, 308, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(canvas);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                Directory.CreateDirectory(SettingsStore.DirectoryPath);
                using var file = File.Create(Path.Combine(SettingsStore.DirectoryPath, "animation-" + name + ".png"));
                encoder.Save(file);
            }
        });
        Check("Lyrics: unauthorized or forbidden provider pauses requests and preserves fallback", () =>
        {
            foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
            {
                int blockedCalls = 0;
                using var transport = new StubLyricsHttp((req, ct) =>
                {
                    if (req.RequestUri?.Host == "lrclib.net")
                    {
                        blockedCalls++;
                        return Task.FromResult(new HttpResponseMessage(status));
                    }
                    return Task.FromResult(StubLyricsHttp.Json("{\"lyrics\":\"Fallback text\"}"));
                });
                using var service = new LyricsService(transport);
                service.ConfigureOmni(new AppSettings { OmniLrclib = true, OmniBetter = false, OmniOvh = true });
                var first = Task.Run(() => service.GetAsync("Example One", "Sample Singer", "", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
                var second = Task.Run(() => service.GetAsync("Example Two", "Sample Singer", "", TimeSpan.FromSeconds(181), CancellationToken.None)).GetAwaiter().GetResult();
                if (blockedCalls != 1 || first.Quality != "Plain" || second.Quality != "Plain") return false;
            }
            return true;
        });
        Check("Lyrics: unavailable message distinguishes provider errors and instrumental tracks", () =>
        {
            string retry = MainWindow.UnavailableLyricsMessage("Lyrics-Anbieter derzeit nicht erreichbar / Rate-Limit", true);
            string manual = MainWindow.UnavailableLyricsMessage("Lyrics-Anbieter derzeit nicht erreichbar", false);
            string missing = MainWindow.UnavailableLyricsMessage("Kein ausreichend passender Liedtext gefunden", true);
            return retry.Contains("Erneuter Versuch", StringComparison.Ordinal) &&
                   !manual.Contains("Erneuter Versuch", StringComparison.Ordinal) &&
                   missing.Contains("Keine passenden Lyrics", StringComparison.Ordinal) &&
                   MainWindow.UnavailableLyricsMessage("Instrumentaltitel", true).Contains("kein Gesang", StringComparison.Ordinal);
        });
        Check("Lyrics: Better Lyrics recovers after temporary authorization failure", () =>
        {
            int calls = 0;
            using var transport = new StubLyricsHttp((req, ct) =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage(calls == 1 ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound));
            });
            using var service = new LyricsService(transport);
            service.ConfigureOmni(new AppSettings { OmniLrclib = false, OmniBetter = true, OmniOvh = false });
            Task.Run(() => service.GetAsync("Example One", "Sample Singer", "", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
            Task.Run(() => service.GetAsync("Example Two", "Sample Singer", "", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
            var ineligible = Task.Run(() => service.GetAsync("Example Without Duration", "Sample Singer", "", null, CancellationToken.None)).GetAwaiter().GetResult();
            var field = typeof(LyricsService).GetField("_betterLyricsRetryAfter", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var deadline = (DateTimeOffset)field.GetValue(service)!;
            if (calls != 1 || ineligible.Status.Contains("nicht erreichbar", StringComparison.OrdinalIgnoreCase) || deadline <= DateTimeOffset.UtcNow || deadline > DateTimeOffset.UtcNow.AddHours(1.1)) return false;
            field.SetValue(service, DateTimeOffset.UtcNow.AddSeconds(-1));
            Task.Run(() => service.GetAsync("Example Three", "Sample Singer", "", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
            return calls == 2;
        });
        Check("Lyrics: Better Lyrics cache miss does not disable later cached songs", () =>
        {
            int calls = 0;
            using var transport = new StubLyricsHttp((req, ct) =>
            {
                calls++;
                if (calls == 1)
                {
                    var miss = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    miss.Headers.TryAddWithoutValidation("x-auth-mode", "cache");
                    miss.Headers.TryAddWithoutValidation("x-cache-status", "MISS");
                    return Task.FromResult(miss);
                }
                return Task.FromResult(StubLyricsHttp.Json(JsonSerializer.Serialize(new {
                    ttml = "<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"1.000\" end=\"2.000\"><span begin=\"1.000\" end=\"2.000\">Timed lyric</span></p></div></body></tt>"
                })));
            });
            using var service = new LyricsService(transport);
            service.ConfigureOmni(new AppSettings { OmniLrclib = false, OmniBetter = true, OmniOvh = false });
            var missing = Task.Run(() => service.GetAsync("Uncached Song", "Sample Singer", "", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
            var cached = Task.Run(() => service.GetAsync("Cached Song", "Sample Singer", "", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
            return calls == 2 && missing.Quality == "Keine" && !missing.Status.Contains("nicht erreichbar", StringComparison.OrdinalIgnoreCase) && cached.Quality == "Word";
        });
        Check("Lyrics: forced refresh retains better in-memory lyrics after provider failure", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "vision-lyrics-refresh-" + Guid.NewGuid().ToString("N"));
            bool available = true;
            try
            {
                using var transport = new StubLyricsHttp((req, ct) =>
                {
                    if (available && req.RequestUri?.AbsolutePath == "/api/get")
                        return Task.FromResult(StubLyricsHttp.Json("{\"trackName\":\"Refresh Example\",\"artistName\":\"Test Artist\",\"albumName\":\"Test Album\",\"duration\":180,\"syncedLyrics\":\"[00:01.00]Sample line\"}"));
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                });
                using var service = new LyricsService(transport, new LyricsLibrary(root));
                var first = Task.Run(() => service.GetAsync("Refresh Example", "Test Artist", "Test Album", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
                available = false;
                var refresh = Task.Run(() => service.GetAsync("Refresh Example", "Test Artist", "Test Album", TimeSpan.FromSeconds(180), CancellationToken.None, force: true)).GetAwaiter().GetResult();
                var cached = Task.Run(() => service.GetAsync("Refresh Example", "Test Artist", "Test Album", TimeSpan.FromSeconds(180), CancellationToken.None)).GetAwaiter().GetResult();
                return first.Quality == "Line" && refresh.Quality == "Line" && cached.Quality == "Line" && cached.Lines[0].Text == "Sample line";
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        Check("Lyrics: rate-limit cooldown honors Retry-After and rejects expired deadlines", () =>
        {
            var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var duration = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
            var future = new System.Net.Http.Headers.RetryConditionHeaderValue(now.AddMinutes(3));
            var past = new System.Net.Http.Headers.RetryConditionHeaderValue(now.AddMinutes(-1));
            return LyricsService.RateLimitDeadline(duration, now) == now.AddSeconds(5)
                && LyricsService.RateLimitDeadline(future, now) == now.AddMinutes(3)
                && LyricsService.RateLimitDeadline(past, now) == now.AddSeconds(60)
                && LyricsService.RateLimitDeadline(null, now) == now.AddSeconds(60);
        });
        Check("INFINITY: optional daily backup is due only after its retention interval", () =>
        {
            string root=Path.Combine(Path.GetTempPath(),"vision-daily-backup-"+Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                if(!VisionDataBackup.IsDailyBackupDue(root,DateTime.UtcNow))return false;
                File.WriteAllText(Path.Combine(root,"settings.json"),"{}");
                string file=VisionDataBackup.Create(root);
                if(VisionDataBackup.IsDailyBackupDue(root,DateTime.UtcNow))return false;
                File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-2));
                return VisionDataBackup.IsDailyBackupDue(root,DateTime.UtcNow);
            }
            finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        });
        Check("INFINITY: TTML word timestamps and unsaved editor draft roundtrip", () =>
        {
            string root=Path.Combine(Path.GetTempPath(),"vision-draft-"+Guid.NewGuid().ToString("N"));
            string key=new string('A',24);
            try
            {
                var r=new LyricResult(new[] {new LyricLine(TimeSpan.FromSeconds(1),"test cue",new[]{
                    new LyricWord(TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(1.4),"test "),
                    new LyricWord(TimeSpan.FromSeconds(1.4),TimeSpan.FromSeconds(2),"cue")})},"",true,"Local","Word");
                var xml=LyricsEditorFiles.ExportTtml(r);
                var imported=LyricsEditorFiles.ImportTtml(xml);
                if(imported.Lines[0].Words?[1].End!=TimeSpan.FromSeconds(2))return false;
                LyricsEditorFiles.SaveDraft(root,key,"Word",LyricsEditorDocument.Export(imported));
                if(LyricsEditorFiles.LoadDraft(root,key)?.Mode!="Word")return false;
                LyricsEditorFiles.ClearDraft(root,key);
                return LyricsEditorFiles.LoadDraft(root,key)==null;
            }
            finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        });
        Check("INFINITY: Smart Contrast requires stable desktop luminance and avoids threshold flicker", () =>
        {
            var c=new SmartDesktopContrast();
            if(c.Observe(.9) || c.Observe(.9) || !c.Observe(.9) || c.Mode!="Black")return false;
            for(int i=0;i<10;i++)if(c.Observe(.36))return false;
            if(c.Observe(.05) || c.Observe(.05) || !c.Observe(.05) || c.Mode!="White")return false;
            return c.Reset() && c.Mode=="Auto" && SmartDesktopContrast.Luminance(0)==0 && Math.Abs(SmartDesktopContrast.Luminance(0xffffff)-1)<.00001;
        });
        Check("INFINITY: multi-monitor placement preserves relative position with negative coordinates", () =>
        {
            var area=new System.Drawing.Rectangle(-1920,0,1920,1040);
            var bounds=DesktopGeometry.Fit(area,980,380,.25,.75);
            var pos=DesktopGeometry.Relative(area,bounds);
            var other=DesktopGeometry.Fit(new System.Drawing.Rectangle(0,0,2560,1400),1470,570,pos.X,pos.Y);
            return bounds.Left==-1685 && bounds.Top==495 && Math.Abs(pos.X-.25)<.001 &&
                Math.Abs(pos.Y-.75)<.001 && other.Left>=0 && other.Right<=2560 && other.Bottom<=1400;
        });
        Check("INFINITY: audio band attack and release are bounded, time-based and continuous", () =>
        {
            float attack=AudioEngine.SmoothBand(0,1,.025);
            float release=AudioEngine.SmoothBand(1,0,.025);
            float first=AudioEngine.SmoothBand(0,1,.01);
            float second=AudioEngine.SmoothBand(first,1,.015);
            return attack>.5f && attack<1 && release>.5f && release<1 &&
                Math.Abs(attack-second)<.00001 && AudioEngine.SmoothBand(float.NaN,double.NaN,.1)==0 &&
                AudioEngine.SmoothBand(1,0,.13)<release;
        });
        Check("INFINITY: named profiles roundtrip, rename, duplicate, import and export without changing private settings", () =>
        {
            string root=Path.Combine(Path.GetTempPath(),"vision-named-profile-"+Guid.NewGuid().ToString("N"));
            try
            {
                var s=new AppSettings { RenderProfile="High Refresh", WhiteInkAccent=.91, LyricsSpacing=22, Left=77, AutoStart=true };
                NamedVisionProfiles.Create(root,"Original",s);
                NamedVisionProfiles.Duplicate(root,"Original","Copy");
                NamedVisionProfiles.Rename(root,"Copy","Renamed");
                string exported=Path.Combine(root,"export.json");
                NamedVisionProfiles.Export(root,"Renamed",exported);
                NamedVisionProfiles.Import(root,exported,"Imported");
                s.Left=99; s.AutoStart=false; s.WhiteInkAccent=.1;
                NamedVisionProfiles.Load(root,"Imported",s);
                if(s.Left!=99 || s.AutoStart || s.WhiteInkAccent!=.91 || s.LyricsSpacing!=22 || NamedVisionProfiles.List(root).Length!=3) return false;
                try { NamedVisionProfiles.Create(root,"../escape",s); return false; } catch(ArgumentException) { }
                NamedVisionProfiles.ResetAppearance(s);
                return s.Left==99 && !s.AutoStart && s.WhiteInkAccent==.8;
            }
            finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
        });
        Check("INFINITY: stable update supersedes matching release candidate but preview never enters stable channel", () =>
            VisionUpdateService.IsNewer("3.0.0-rc.1","3.0.0") &&
            !VisionUpdateService.IsNewer("3.0.0","3.0.0-rc.1") &&
            !VisionUpdateService.IsNewer("3.0.0-rc.1","1.7.4"));
        Check("INFINITY: profile slots roundtrip without changing sensitive settings", () =>
        {
            string root=Path.Combine(Path.GetTempPath(),"vision-profile-test-"+Guid.NewGuid().ToString("N"));
            try
            {
                var s=new AppSettings { LyricsScale=1.2, AutoStart=true, Left=42, GlobalHotkeysEnabled=true };
                VisionProfiles.Preset(s,"Gaming");
                VisionProfiles.Save(root,1,s);
                VisionProfiles.Preset(s,"Cinema");
                s.LyricsScale=.8;
                VisionProfiles.Load(root,1,s);
                return s.GamingMode && s.RenderProfile=="High Refresh" && s.AutoStart && s.Left==42 &&
                    s.GlobalHotkeysEnabled && Math.Abs(s.LyricsScale-1.2)<1e-9;
            }
            finally {if(Directory.Exists(root)) Directory.Delete(root,true);}
        });
        Check("INFINITY: persistent cache rejects broken cues and respects expiration", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "vision-cache-test-" + Guid.NewGuid().ToString("N"));
            string key = new string('A', 24);
            try
            {
                var cache = new PersistentLyricsCache(root);
                cache.Configure(10, 1);
                var good = new LyricResult(new[] { new LyricLine(TimeSpan.Zero, "original sample") }, "test", true, "LRCLIB", "Line");
                cache.Write(key, good);
                if (cache.Read(key)?.Lines.Count != 1) return false;
                var broken = good with { Lines = new[] { new LyricLine(TimeSpan.FromSeconds(2), "a"), new LyricLine(TimeSpan.FromSeconds(1), "b") } };
                if (PersistentLyricsCache.Eligible(broken)) return false;
                File.WriteAllText(Path.Combine(root, key + ".json"), "{broken");
                if (cache.Read(key) != null) return false;
                cache.Write(key, good);
                return cache.Read(key) != null;
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        Check("INFINITY: adaptive rendering preserves visible lyric budget and throttles decorations", () =>
        {
            var high = RenderPolicy.Evaluate("High Refresh", false, false, true, true, 180, 2);
            var hidden = RenderPolicy.Evaluate("High Refresh", true, true, true, false, 180, 2);
            var adaptive = RenderPolicy.Evaluate("Adaptive", false, false, true, false, 144, 2);
            var paused = RenderPolicy.Evaluate("Adaptive", false, false, false, false, 144, 2);
            return Math.Abs(high.LyricsMs - 1000.0 / 180) < .001 && high.DecorationMs >= 33 &&
                hidden.LyricsMs == 50 && Math.Abs(adaptive.LyricsMs - 1000.0 / 144) < .001 && paused.LyricsMs >= 33;
        });
        Check("INFINITY: settings recover last known good without erasing corrupt data", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "vision-settings-test-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "settings.json");
            try
            {
                SettingsStore.SaveTo(path, new AppSettings { Scale = 1.15 });
                SettingsStore.SaveTo(path, new AppSettings { Scale = 1.25 });
                if (Math.Abs(SettingsStore.LoadFrom(path).Scale - 1.25) > 1e-9) return false;
                File.WriteAllText(path, "{invalid");
                if (Math.Abs(SettingsStore.LoadFrom(path).Scale - 1.15) > 1e-9) return false;
                SettingsStore.SaveTo(path, new AppSettings { Scale = 1.3 });
                return Math.Abs(SettingsStore.LoadFrom(path).Scale - 1.3) < 1e-9 &&
                    Directory.GetFiles(root, "settings.json.corrupt-*").Length == 1;
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        Check("INFINITY: verified backup and non-destructive staged restore", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "vision-backup-test-" + Guid.NewGuid().ToString("N"));
            string data = Path.Combine(root, "source");
            string restored = Path.Combine(root, "restored");
            try
            {
                Directory.CreateDirectory(Path.Combine(data, "Lyrics"));
                File.WriteAllText(Path.Combine(data, "settings.json"), "{\"Scale\":1.1}");
                File.WriteAllText(Path.Combine(data, "Lyrics", "sample.lrc"), "[00:00.10]original test");
                File.WriteAllText(Path.Combine(data, "unrelated.txt"), "must not be included");
                string zip = VisionDataBackup.Create(data);
                if (VisionDataBackup.Verify(zip).Files.Length != 2) return false;
                VisionDataBackup.RestoreToNewDirectory(zip, restored);
                if (File.ReadAllText(Path.Combine(restored, "settings.json")) != "{\"Scale\":1.1}" ||
                    File.Exists(Path.Combine(restored, "unrelated.txt"))) return false;
                try { VisionDataBackup.RestoreToNewDirectory(zip, restored); return false; } catch (IOException) { }
                using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Update))
                {
                    archive.GetEntry("settings.json")!.Delete();
                    using var writer = new StreamWriter(archive.CreateEntry("settings.json").Open());
                    writer.Write("{\"Scale\":1.2}");
                }
                try { VisionDataBackup.Verify(zip); return false; } catch (InvalidDataException) { return true; }
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        Check("INFINITY: duration-aware word lift stays monotonic and lands continuously", () =>
        {
            foreach (double duration in new[] { .08, .5, 1.5, 4.0 })
            {
                double last = 0;
                for (int i = 0; i <= 100; i++)
                {
                    double lift = WordMotionCurve.Lift(i / 100.0, duration);
                    if (lift < last || !double.IsFinite(lift)) return false;
                    last = lift;
                }
                if (Math.Abs(last - WordMotionCurve.Landing(0, duration)) > 1e-9 ||
                    WordMotionCurve.Landing(WordMotionCurve.LandingMs(duration), duration) != 0) return false;
            }
            return WordMotionCurve.Peak(4) > WordMotionCurve.Peak(.08) &&
                   WordMotionCurve.LandingMs(4) > WordMotionCurve.LandingMs(.08);
        });
		IReadOnlyList<LyricLine> lines = LyricsService.ParseLrc("[ar:Example Artist]\n[00:01.00]Original sample line A\n[00:02.25]Original sample line B\n[00:04.00]\n");
		Check("V1.7.12: white chromatic ink progression, independent options and Auto",()=>{
            var s=new AppSettings{LyricsTextColor="White",WhiteInkAccent=.92,BlackInkAccent=.3};
            var options=BlackInkOptions.From(s);
            if(!options.White||!options.Enabled||options.Accent!=.92||BlackInkOptions.BlackOptions(s).Accent!=.3)return false;
            var c=new Canvas();var motion=new LyricMotion(c);
            motion.Configure(570,1,false,.5);
            motion.ApplyTheme(Colors.White,Colors.White,Colors.Gray);
            motion.ConfigureBlack(options,Color.FromRgb(30,150,210));
            var line=new LyricLine(TimeSpan.Zero,"Long word",new LyricWord[]{
                new LyricWord(TimeSpan.Zero,TimeSpan.FromSeconds(2),"Long "),
                new LyricWord(TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(3),"word")});
            motion.Show(new[]{line},0,0,0);
            var row=(TextBlock)c.Children[0];var run=(Run)row.Inlines.FirstInline;var next=(Run)run.NextInline;
            motion.SetPlayback(TimeSpan.FromSeconds(.4),true);
            if(run.Foreground is not LinearGradientBrush gradient||gradient.GradientStops.Count!=5||
               gradient.GradientStops[0].Color!=Colors.White||gradient.GradientStops[2].Color.R==gradient.GradientStops[2].Color.B||
               next.Foreground is not SolidColorBrush pending||pending.Color.R>=200)return false;
            motion.SetPlayback(TimeSpan.FromSeconds(1.4),true);
            if(run.Foreground!=gradient||gradient.GradientStops[2].Offset<.69)return false;
            motion.SetPlayback(TimeSpan.FromSeconds(2),true);
            if(run.Foreground is not SolidColorBrush done||done.Color!=Colors.White)return false;
            motion.SetPlayback(TimeSpan.FromSeconds(.1),true);
            if(run.Foreground!=gradient)return false;
            motion.ConfigureBlack(options with {AccentEnabled=false,Lift=0},Colors.Blue);
            if(gradient.GradientStops[2].Color.R!=gradient.GradientStops[2].Color.B||run.TextEffects.Count!=0)return false;
            s.LyricsTextColor="Auto";motion.ConfigureBlack(BlackInkOptions.From(s),Colors.Blue);
            return run.Foreground is LinearGradientBrush auto&&auto.GradientStops.Count==2;
        });
        Check("V1.7.12: white settings roundtrip and contrast-safe accent",()=>{
            var s=new AppSettings{WhiteInkTransitions=false,WhiteInkAccent=.3,WhiteInkGlow=.4,WhiteInkLift=.5,WhiteInkContrast=.6};
            var r=System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(s));
            var o=BlackInkOptions.WhiteOptions(s);
            return r!=null&&!r.WhiteInkTransitions&&r.WhiteInkAccent==.3&&r.WhiteInkGlow==.4&&r.WhiteInkLift==.5&&r.WhiteInkContrast==.6
                &&o.AccentColor(Colors.Black).G>100&&new AppSettings().WhiteInkTransitions;
        });
        Check("V1.7.11: chromatic ink gray / accent / black and seek reuse",()=>{
            var c=new Canvas();var motion=new LyricMotion(c);
            motion.Configure(570,1,false,.5);
            motion.ApplyTheme(Colors.Black,Colors.Black,Colors.Gray);
            var options=new BlackInkOptions(true,true,1,.4,1,.5);
            motion.ConfigureBlack(options,Color.FromRgb(255,90,30));
            var lyric=new LyricLine(TimeSpan.Zero,"Long word",new LyricWord[]{
                new LyricWord(TimeSpan.Zero,TimeSpan.FromSeconds(2),"Long "),
                new LyricWord(TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(3),"word")});
            motion.Show(new[]{lyric},0,0,0);
            var row=(TextBlock)c.Children[0];var run=(Run)row.Inlines.FirstInline;var next=(Run)run.NextInline;
            motion.SetPlayback(TimeSpan.FromSeconds(.4),true);
            if(run.Foreground is not LinearGradientBrush gradient || gradient.GradientStops.Count!=5 ||
                next.Foreground is not SolidColorBrush pending || pending.Color.R<120)return false;
            double offset=gradient.GradientStops[2].Offset;var tint=gradient.GradientStops[2].Color;
            motion.SetPlayback(TimeSpan.FromSeconds(1.4),true);
            if(run.Foreground!=gradient || gradient.GradientStops[2].Offset<=offset || tint.R==tint.G)return false;
            motion.SetPlayback(TimeSpan.FromSeconds(2),true);
            if(run.Foreground is not SolidColorBrush done || done.Color!=Colors.Black)return false;
            motion.SetPlayback(TimeSpan.FromSeconds(.1),true);
            if(run.Foreground!=gradient)return false;
            motion.ConfigureBlack(options with {Enabled=false},Colors.White);
            return run.Foreground is LinearGradientBrush white && white.GradientStops.Count==2;
        });
        Check("V1.7.11: native visual contrast, rapid word timing, seeking and dark mode",()=>BlackInkVisualQa.Run());
        Check("V1.7.11: persisted Black Ink controls",()=>{
            var s=new AppSettings{BlackInkAccent=.33,BlackInkGlow=.7,BlackInkLift=.8,BlackInkContrast=.9,BlackInkTransitions=false};
            var restored=System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(s));
            return restored!=null && restored.BlackInkAccent==.33 && restored.BlackInkGlow==.7 &&
                restored.BlackInkLift==.8 && restored.BlackInkContrast==.9 && !restored.BlackInkTransitions &&
                new AppSettings().BlackInkTransitions && BlackInkOptions.Unit(double.NaN,.72)==.72;
        });
        Check("V1.7.10: selectable manual white or black lyrics colors", () => {
    var palette = AlbumPalette.Default;
    return LyricsTextColorMode.Primary("Black",palette,false)==System.Windows.Media.Colors.Black &&
        LyricsTextColorMode.Primary("White",palette,false)==System.Windows.Media.Colors.White &&
        LyricsTextColorMode.Secondary("Black",palette,true).R < 60 &&
        LyricsTextColorMode.Normalize("invalid")=="Auto";
});
Check("V1.7.10: lyrics text choice survives settings serialization", () => {
    var value = new AppSettings { LyricsTextColor="Black" };
    var json=System.Text.Json.JsonSerializer.Serialize(value);
    return System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)?.LyricsTextColor=="Black" &&
        System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")?.LyricsTextColor=="Auto";
});Check("LRC parser: correctly timed 3 cues", () => lines.Count == 3 && lines[0].Time == TimeSpan.FromSeconds(1L) && lines[1].Time == TimeSpan.FromMilliseconds(2250L));
		Check("LRC active line binary search", () => LyricsService.ActiveAt(lines, TimeSpan.FromMilliseconds(1100L)) == 0 && LyricsService.ActiveAt(lines, TimeSpan.FromMilliseconds(2800L)) == 1 && LyricsService.ActiveAt(lines, TimeSpan.FromMilliseconds(50L)) == -1);
		Check("Universal: Enhanced LRC retains actual word starts", () =>
		{
			IReadOnlyList<LyricLine> readOnlyList3 = LyricsService.ParseLrc("[00:01.00]<00:01.10>Hello <00:01.60>future");
			if (readOnlyList3.Count == 1 && !(readOnlyList3[0].Text != "Hello future"))
			{
				IReadOnlyList<LyricWord>? words = readOnlyList3[0].Words;
				if (words != null && words.Count == 2)
				{
					KaraokeWords karaokeWords = new KaraokeWords(new WrapPanel());
					if (!karaokeWords.Setup(readOnlyList3[0]))
					{
						return false;
					}
					karaokeWords.Update(TimeSpan.FromMilliseconds(1700L));
					if (words[0].Start == TimeSpan.FromMilliseconds(1100L) && !words[0].End.HasValue && words[1].Start == TimeSpan.FromMilliseconds(1600L))
					{
						return karaokeWords.CurrentWordIndex == 1;
					}
					return false;
				}
			}
			return false;
		});
		Check("Universal: malformed Enhanced LRC rejects wrong word times", () =>
		{
			IReadOnlyList<LyricLine> readOnlyList3 = LyricsService.ParseLrc("[00:04.00]Unmarked <00:05.00>partial <00:03.00>earlier");
			return readOnlyList3.Count == 1 && readOnlyList3[0].Words == null && readOnlyList3[0].Text == "Unmarked partial earlier";
		});
		Check("Universal: exported Enhanced LRC reimports as Word quality", () =>
		{
			string text = Path.Combine(Path.GetTempPath(), "CVEnhanced-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(text);
			try
			{
				LyricsLibrary lyricsLibrary = new LyricsLibrary(text);
				LocalAlignmentService.Preview preview = new LocalAlignmentService.Preview("demo.wav", "demo.txt", "en", 5000L, 1.0, 2, 2, Array.Empty<int>(), new LocalAlignmentService.Line[1]
				{
					new LocalAlignmentService.Line("Hello future", 1200L, new LocalAlignmentService.Word[2]
					{
						new LocalAlignmentService.Word("Hello ", 1200L, 1800L, 0.98),
						new LocalAlignmentService.Word("future", 1800L, 2600L, 0.92)
					})
				});
				string key = LyricsService.SongKey("Own Enhanced", "Own Artist", "Album", TimeSpan.FromSeconds(5L));
				lyricsLibrary.Import(key, preview.ToEnhancedLrc());
				LyricsService service = new LyricsService(null, lyricsLibrary);
				try
				{
					LyricResult result2 = Task.Run(() => service.GetAsync("Own Enhanced", "Own Artist", "Album", TimeSpan.FromSeconds(5L), CancellationToken.None)).GetAwaiter().GetResult();
					int result3;
					if (result2.Quality == "Word" && result2.Synchronized)
					{
						IReadOnlyList<LyricWord>? words = result2.Lines[0].Words;
						result3 = ((words != null && words.Count == 2) ? 1 : 0);
					}
					else
					{
						result3 = 0;
					}
					return (byte)result3 != 0;
				}
				finally
				{
					if (service != null)
					{
						((IDisposable)service).Dispose();
					}
				}
			}
			finally
			{
				try
				{
					Directory.Delete(text, recursive: true);
				}
				catch
				{
				}
			}
		});
		Check("Instrumental break cue keeps empty content", () => LyricsService.ActiveAt(lines, TimeSpan.FromSeconds(4L)) == 2 && lines[2].Text == "");
		Check("Invalid LRC metadata is not displayed", () => LyricsService.ParseLrc("[ar:Ignored]\n[not-a-time]not a cue").Count == 0);
		Check("V10: positive private cache survives a new instance; invalid and failed entries rejected", () =>
		{
			string text = Path.Combine(Path.GetTempPath(), "cv-v10-cache-" + Guid.NewGuid().ToString("N"));
			try
			{
				PersistentLyricsCache persistentLyricsCache = new PersistentLyricsCache(text);
				string key = LyricsService.SongKey("Test Track", "Test Artist", "Test Album", TimeSpan.FromSeconds(180L));
				LyricResult lyricResult = new LyricResult(new LyricLine[1]
				{
					new LyricLine(TimeSpan.FromSeconds(3L), "Test cue")
				}, "valid", Synchronized: true, "LRCLIB", "Line");
				persistentLyricsCache.Write(key, lyricResult);
				LyricResult? lyricResult2 = new PersistentLyricsCache(text).Read(key);
				persistentLyricsCache.Write(key, LyricResult.Unavailable("temporary failure"));
				persistentLyricsCache.Write(key, lyricResult with
				{
					Source = "LRCLIB (ähnliche Version)"
				});
				return lyricResult2 is not null && lyricResult2.Lines.Count == 1 && lyricResult2.Lines[0].Text == "Test cue" && persistentLyricsCache.Read(key)?.Source == "LRCLIB" && persistentLyricsCache.Read("../outside") == null && persistentLyricsCache.Read(LyricsService.SongKey("Other", "Test Artist", "Test Album", TimeSpan.FromSeconds(180L))) == null;
			}
			finally
			{
				if (Directory.Exists(text))
				{
					Directory.Delete(text, recursive: true);
				}
			}
		});
		Check("V10: persistent cache supports restart with no HTTP request", () =>
		{
			string text = Path.Combine(Path.GetTempPath(), "cv-v10-offline-" + Guid.NewGuid().ToString("N"));
			try
			{
				PersistentLyricsCache persistentLyricsCache = new PersistentLyricsCache(text);
				string key = LyricsService.SongKey("Offline Sample", "Sample Singer", "Sample Album", TimeSpan.FromSeconds(180L));
				persistentLyricsCache.Write(key, new LyricResult(new LyricLine[1]
				{
					new LyricLine(TimeSpan.FromSeconds(1L), "Offline cue")
				}, "valid", Synchronized: true, "LRCLIB", "Line"));
				StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
				LyricsService service = new LyricsService(stubLyricsHttp, new LyricsLibrary(Path.Combine(text, "imports")), persistentLyricsCache);
				try
				{
					return Task.Run(() => service.GetAsync("Offline Sample", "Sample Singer", "Sample Album", TimeSpan.FromSeconds(180L), CancellationToken.None)).GetAwaiter().GetResult()
						.Quality == "Line" && service.LastCacheHit && stubLyricsHttp.Calls == 0;
				}
				finally
				{
					if (service != null)
					{
						((IDisposable)service).Dispose();
					}
				}
			}
			finally
			{
				if (Directory.Exists(text))
				{
					Directory.Delete(text, recursive: true);
				}
			}
		});
		Check("V6: playback timeline arriving after metadata retries the right recording", () => MediaController.NeedsDurationRefresh(null, TimeSpan.FromSeconds(187L)) && !MediaController.NeedsDurationRefresh(TimeSpan.FromSeconds(187L), TimeSpan.FromMilliseconds(187700L)) && MediaController.NeedsDurationRefresh(TimeSpan.FromSeconds(187L), TimeSpan.FromSeconds(221L)));
		Check("OMNISYNC: live QA waits for two hours and distinct tracks",()=>!LiveAcceptance.ShouldFinish(3600,30,3607)&&!LiveAcceptance.ShouldFinish(7200,29,7207)&&LiveAcceptance.ShouldFinish(7200,30,7207)&&LiveAcceptance.ShouldFinish(7100,24,14400)&&!LiveAcceptance.MeetsTarget(7100,30)&&!LiveAcceptance.MeetsTarget(1800,30)&&!LiveAcceptance.MeetsTarget(double.PositiveInfinity,30)&&!LiveAcceptance.MeetsTarget(double.NaN,30));

        Check("V6: automatic retries back off without network flooding", () => LyricsRecoveryPolicy.Delay(1, "Rate-Limit") == TimeSpan.FromSeconds(65L) && LyricsRecoveryPolicy.Delay(2, "ProviderError") == TimeSpan.FromSeconds(130L) && LyricsRecoveryPolicy.Delay(7, "Kein ausreichend passender Liedtext gefunden") == TimeSpan.FromMinutes(5L));
		Check("V6: before first real timestamp the next real line is visible", () =>
		{
			MainWindow mainWindow = new MainWindow();
			LyricLine[] value = new LyricLine[3]
			{
				new LyricLine(TimeSpan.FromSeconds(3L), ""),
				new LyricLine(TimeSpan.FromSeconds(7L), "Upcoming genuine line"),
				new LyricLine(TimeSpan.FromSeconds(12L), "Next genuine line")
			};
			typeof(MainWindow).GetField("_lines", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(mainWindow, value);
			typeof(MainWindow).GetMethod("UpdateLyrics", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(mainWindow, null);
			return mainWindow.TitleRegion.Visibility == Visibility.Visible && mainWindow.SynchronizedActiveText == "" && mainWindow.LyricsRendererVisible;
		});
		Check("V5: same metadata with different duration is a new lyrics track", () =>
		{
			TrackState trackState = new TrackState("One Song", "Same Artist", "Same Album", Playing: true, null, TimeSpan.FromSeconds(188L));
			TrackState state = trackState with
			{
				Duration = TimeSpan.FromSeconds(232L)
			};
			return MainWindow.IdentityForLyrics(trackState) != MainWindow.IdentityForLyrics(state);
		});
		Check("V5: missing playback duration cannot justify another album", () =>
		{
			using JsonDocument jsonDocument3 = JsonDocument.Parse("{\"trackName\":\"One Song\",\"artistName\":\"Same Artist\",\"albumName\":\"Live Album\",\"syncedLyrics\":\"[00:01]Hello\"}");
			return !LyricsService.MetadataMatches(jsonDocument3.RootElement, "One Song", "Same Artist", "Studio Album", null);
		});
		Check("V5: verified duration can match compilation recording", () =>
		{
			using JsonDocument jsonDocument3 = JsonDocument.Parse("{\"trackName\":\"One Song\",\"artistName\":\"Same Artist\",\"albumName\":\"Compilation\",\"duration\":200}");
			return LyricsService.MetadataMatches(jsonDocument3.RootElement, "One Song", "Same Artist", "Original Album", TimeSpan.FromSeconds(200L));
		});
		Check("V5: plain reader estimates navigation without lyric timecodes", () =>
		{
			double num3 = PlainLyricsNavigator.Target(600.0, TimeSpan.FromSeconds(2L), TimeSpan.FromSeconds(180L), 0.0);
			double num4 = PlainLyricsNavigator.Target(600.0, TimeSpan.FromSeconds(95L), TimeSpan.FromSeconds(180L), 0.0);
			double num5 = PlainLyricsNavigator.Target(600.0, TimeSpan.FromSeconds(180L), TimeSpan.FromSeconds(180L), 0.0);
			return num3 == 0.0 && num4 > 220.0 && num4 < 400.0 && num5 == 600.0;
		});
		Check("V5: plain reader seeks immediately and smooths small changes", () =>
		{
			double num3 = PlainLyricsNavigator.Smooth(10.0, 520.0, 600.0, 0.06);
			double num4 = PlainLyricsNavigator.Smooth(100.0, 145.0, 600.0, 0.08);
			double num5 = PlainLyricsNavigator.Target(600.0, null, TimeSpan.Zero, 10.0);
			return num3 == 520.0 && num4 > 100.0 && num4 < 145.0 && num5 == 120.0;
		});
		Check("V5: performance autopilot is strictly opt-in", () => !new AppSettings().PerformanceAutopilot);
		Check("V5: disabled autopilot does not change legacy JSON layout", () =>
		{
			string text = JsonSerializer.Serialize(new AppSettings());
			string text2 = JsonSerializer.Serialize(new AppSettings
			{
				PerformanceAutopilot = true
			});
			return !text.Contains("PerformanceAutopilot", StringComparison.Ordinal) && text2.Contains("\"PerformanceAutopilot\":true", StringComparison.Ordinal);
		});
		Check("V5: high refresh never throttles while occluded unless opted in", () => Math.Abs(MainWindow.FrameBudgetForProfile("High Refresh", fullyOccluded: true, userEnabledAutopilot: false) - 5.555555555555555) < 0.01 && Math.Abs(MainWindow.FrameBudgetForProfile("High Refresh", fullyOccluded: true, userEnabledAutopilot: true) - 50.0) < 0.01 && Math.Abs(MainWindow.FrameBudgetForProfile("High Refresh", fullyOccluded: false, userEnabledAutopilot: true) - 5.555555555555555) < 0.01);
		Check("V5: compositor deadline recalibrates after autopilot profile change", () =>
		{
			FramePacingScheduler framePacingScheduler = new FramePacingScheduler();
			return framePacingScheduler.ShouldUpdate(1.0, 5.555555555555555) && framePacingScheduler.ShouldUpdate(1.05, 50.0) && framePacingScheduler.ShouldUpdate(1.06, 5.555555555555555) && !framePacingScheduler.ShouldUpdate(1.061, 5.555555555555555);
		});
		Check("V5: karaoke glow remains glyph-only and bounded", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel)
			{
				GlowStrength = 1.0
			};
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(3L), "Hello "),
				new LyricWord(TimeSpan.FromSeconds(3L), TimeSpan.FromSeconds(4L), "friend")
			};
			if (!karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(1L), "Hello friend", words)))
			{
				return false;
			}
			karaokeWords.Update(TimeSpan.FromSeconds(2L));
			TextBlock textBlock = (TextBlock)wrapPanel.Children[0];
			DropShadowEffect? dropShadowEffect = textBlock.Effect as DropShadowEffect;
			LinearGradientBrush? linearGradientBrush = textBlock.Foreground as LinearGradientBrush;
			return textBlock.Background == null && dropShadowEffect != null && dropShadowEffect.Opacity <= 0.28 && dropShadowEffect.BlurRadius < 4.0 && linearGradientBrush != null && linearGradientBrush.GradientStops[2].Offset - linearGradientBrush.GradientStops[1].Offset >= 0.17;
		});
		Check("V5: subtitle timing remains source-based, not visual animation", () =>
		{
			KaraokeWords karaokeWords = new KaraokeWords(new WrapPanel())
			{
				GlowStrength = 0.9
			};
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromMilliseconds(2000L), TimeSpan.FromMilliseconds(3000L), "One "),
				new LyricWord(TimeSpan.FromMilliseconds(3000L), TimeSpan.FromMilliseconds(4000L), "two")
			};
			if (!karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(2L), "One two", words)))
			{
				return false;
			}
			karaokeWords.Update(TimeSpan.FromMilliseconds(2950L));
			bool flag = karaokeWords.CurrentWordIndex == 0;
			karaokeWords.Update(TimeSpan.FromMilliseconds(3050L));
			return flag && karaokeWords.CurrentWordIndex == 1;
		});
		Check("Offset calibration", () => LyricsService.ParseLrc("[offset:250]\n[00:01.00]sample")[0].Time == TimeSpan.FromMilliseconds(1250L));
		Check("Multiple time tags share one lyric text", () =>
		{
			IReadOnlyList<LyricLine> readOnlyList3 = LyricsService.ParseLrc("[00:01.00][00:02.00]Original cue");
			return readOnlyList3.Count == 2 && readOnlyList3.All((LyricLine line) => line.Text == "Original cue");
		});
		string originalYaml = string.Join('\n', new string[14]
		{
			"version: '1.0'", "metadata:", "  title: 'Original sample'", "  artist: 'Test'", "lines:", "  - text: 'Hello future'", "    start_ms: 1200", "    words:", "      - text: 'Hello '", "        start_ms: 1200",
			"        end_ms: 1800", "      - text: 'future'", "        start_ms: 1800", "        end_ms: 2600"
		});
		IReadOnlyList<LyricLine> timedWords = WordLyricsParser.ParseLyricsfile(originalYaml);
		Check("Lyricsfile real word stamps parsed", () =>
		{
			if (timedWords.Count == 1)
			{
				IReadOnlyList<LyricWord>? words = timedWords[0].Words;
				if (words != null && words.Count == 2 && words[0].Start == TimeSpan.FromMilliseconds(1200L))
				{
					return words[0].End == TimeSpan.FromMilliseconds(1800L);
				}
			}
			return false;
		});
		Check("Word end times come from source", () => timedWords.Count == 1 && timedWords[0].Words?[1].End == TimeSpan.FromMilliseconds(2600L));
		Check("Invalid Lyricsfile version rejected", () => WordLyricsParser.ParseLyricsfile(originalYaml.Replace("version: '1.0'", "version: '99'")).Count == 0);
		Check("Word mismatch cannot cause false highlighting", () => WordLyricsParser.ParseLyricsfile(originalYaml.Replace("'Hello future'", "'Different words'"))[0].Words == null);
		Check("Line-only Lyricsfile has no invented word timestamps", () => WordLyricsParser.ParseLyricsfile(string.Join('\n', new string[7] { "version: '1.0'", "metadata:", "  title: 'Test'", "  artist: 'Test'", "lines:", "  - text: 'Line only'", "    start_ms: 1000" }))[0].Words == null);
		Check("Unavailable lyrics contain no visible text data", () => LyricResult.Unavailable("not found").Lines.Count == 0);
		Check("WPF karaoke region is blank by default and after clear", () =>
		{
			MainWindow mainWindow = new MainWindow();
			bool flag = mainWindow.TitleRegion.Visibility == Visibility.Collapsed && !mainWindow.LyricsRendererVisible && mainWindow.SynchronizedActiveText == "";
			typeof(MainWindow).GetMethod("ClearLyrics", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(mainWindow, new object[1] { true });
			return flag && mainWindow.TitleRegion.Visibility == Visibility.Collapsed && !mainWindow.LyricsRendererVisible && mainWindow.SynchronizedActiveText == "";
		});
		Check("Seek backwards restores upcoming-word colors", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel);
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(2L), "Hello "),
				new LyricWord(TimeSpan.FromSeconds(2L), TimeSpan.FromSeconds(3L), "future")
			};
			if (karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(1L), "Hello future", words)))
			{
				karaokeWords.Update(TimeSpan.FromSeconds(4L));
				TextBlock textBlock = (TextBlock)wrapPanel.Children[1];
				Brush foreground = textBlock.Foreground;
				karaokeWords.Update(TimeSpan.FromMilliseconds(400L));
				bool result2 = textBlock.Foreground != foreground;
				karaokeWords.Clear();
				return result2;
			}
			return false;
		});
		AlbumPalette red = AlbumPalette.Analyze(Sample(245, 50, 55));
		AlbumPalette blue = AlbumPalette.Analyze(Sample(33, 70, 250));
		AlbumPalette gray = AlbumPalette.Analyze(Sample(130, 130, 130));
		Check("Distinct album colors red/blue", () => red.Accent.R > red.Accent.B && blue.Accent.B > blue.Accent.R);
		Check("Monochrome cover produces neutral palette", () => gray.Monochrome);
		Check("Crossfade endpoints", () => AlbumPalette.Lerp(red, blue, 0.0) == red && AlbumPalette.Lerp(red, blue, 1.0) == blue);
		Check("V7: repeated palette frames reuse frozen word brushes", () =>
		{
			KaraokeWords karaokeWords = new KaraokeWords(new WrapPanel());
			FieldInfo? field = typeof(KaraokeWords).GetField("_pending", BindingFlags.Instance | BindingFlags.NonPublic);
			karaokeWords.ApplyTheme(red);
			object? obj = field?.GetValue(karaokeWords);
			karaokeWords.ApplyTheme(red);
			object? obj2 = field?.GetValue(karaokeWords);
			karaokeWords.HighContrast = true;
			karaokeWords.ApplyTheme(red);
			object? obj3 = field?.GetValue(karaokeWords);
			karaokeWords.ApplyTheme(blue);
			return obj is SolidColorBrush && obj == obj2 && obj != obj3 && obj3 is SolidColorBrush solidColorBrush && solidColorBrush.IsFrozen;
		});
		PlaybackClock paused = new PlaybackClock(TimeSpan.FromSeconds(18L), TimeSpan.FromSeconds(190L), DateTimeOffset.UtcNow.AddSeconds(-9.0), Playing: false, Valid: true);
		PlaybackClock running = new PlaybackClock(TimeSpan.FromSeconds(18L), TimeSpan.FromSeconds(190L), DateTimeOffset.UtcNow.AddSeconds(-2.0), Playing: true, Valid: true);
		Check("Paused timeline does not advance", () => paused.Estimated() == TimeSpan.FromSeconds(18L));
		Check("Playing timeline moves forward from Windows last-update", () => running.Estimated() > TimeSpan.FromSeconds(19L) && running.Estimated() < TimeSpan.FromSeconds(24L));
		Check("Invalid timeline never fabricates position", () => !new PlaybackClock(TimeSpan.Zero, TimeSpan.Zero, DateTimeOffset.MinValue, Playing: true, Valid: false).Estimated().HasValue);
		Check("Precision clock: monotonic time despite changing wall clock", () =>
		{
			PrecisionPlaybackClock precisionPlaybackClock = new PrecisionPlaybackClock();
			long num3 = PrecisionPlaybackClock.Stamp();
			DateTimeOffset utcNow = DateTimeOffset.UtcNow;
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(12L), TimeSpan.FromSeconds(180L), utcNow.AddSeconds(-1.0), Playing: true, Valid: true), 1.0, num3, utcNow, newTrack: true);
			TimeSpan? timeSpan = precisionPlaybackClock.Estimated(num3 + Stopwatch.Frequency / 2);
			return timeSpan.HasValue && Math.Abs(timeSpan.Value.TotalSeconds - 13.5) < 0.025;
		});
		Check("Precision clock: pause freezes and seek resets instantly", () =>
		{
			PrecisionPlaybackClock precisionPlaybackClock = new PrecisionPlaybackClock();
			long num3 = PrecisionPlaybackClock.Stamp();
			DateTimeOffset utcNow = DateTimeOffset.UtcNow;
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(12L), TimeSpan.FromSeconds(180L), utcNow, Playing: true, Valid: true), 1.0, num3, utcNow, newTrack: true);
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(15L), TimeSpan.FromSeconds(180L), utcNow, Playing: false, Valid: true), 1.0, num3 + Stopwatch.Frequency, utcNow, newTrack: true);
			TimeSpan? timeSpan = precisionPlaybackClock.Estimated(num3 + 10 * Stopwatch.Frequency);
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(60L), TimeSpan.FromSeconds(180L), utcNow, Playing: true, Valid: true), 1.0, num3 + 11 * Stopwatch.Frequency, utcNow, newTrack: true);
			TimeSpan? timeSpan2 = precisionPlaybackClock.Estimated(num3 + 11 * Stopwatch.Frequency);
			return timeSpan == TimeSpan.FromSeconds(15L) && timeSpan2 == TimeSpan.FromSeconds(60L);
		});
		Check("Precision clock: playback rate is respected", () =>
		{
			PrecisionPlaybackClock precisionPlaybackClock = new PrecisionPlaybackClock();
			long num3 = PrecisionPlaybackClock.Stamp();
			DateTimeOffset utcNow = DateTimeOffset.UtcNow;
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(8L), TimeSpan.FromSeconds(150L), utcNow, Playing: true, Valid: true), 1.5, num3, utcNow, newTrack: true);
			return precisionPlaybackClock.Estimated(num3 + 2 * Stopwatch.Frequency) == TimeSpan.FromSeconds(11L);
		});
		Check("V1.7.5: drift slews without rewinding and a seek snaps", () =>
		{
			PrecisionPlaybackClock precisionPlaybackClock = new PrecisionPlaybackClock();
			long num3 = PrecisionPlaybackClock.Stamp();
			long frequency = Stopwatch.Frequency;
			DateTimeOffset utcNow = DateTimeOffset.UtcNow;
			TimeSpan duration = TimeSpan.FromMinutes(3L);
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(10L), duration, utcNow, Playing: true, Valid: true), 1.0, num3, utcNow);
			long positionRevision = precisionPlaybackClock.PositionRevision;
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(10.85), duration, utcNow, Playing: true, Valid: true), 1.0, num3 + frequency, utcNow);
			int num4;
			if (precisionPlaybackClock.Estimated(num3 + frequency) == TimeSpan.FromSeconds(11L))
			{
				TimeSpan? timeSpan = precisionPlaybackClock.Estimated(num3 + frequency + frequency / 10);
				TimeSpan timeSpan2 = TimeSpan.FromSeconds(11L);
				if (timeSpan.HasValue && timeSpan.GetValueOrDefault() > timeSpan2 && Math.Abs((precisionPlaybackClock.Estimated(num3 + 2 * frequency) ?? throw new InvalidOperationException("Missing clock sample")).TotalSeconds - 11.85) < 0.001)
				{
					num4 = ((precisionPlaybackClock.PositionRevision == positionRevision) ? 1 : 0);
					goto IL_0126;
				}
			}
			num4 = 0;
			goto IL_0126;
			IL_0126:
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(4L), duration, utcNow, Playing: true, Valid: true), 1.0, num3 + 2 * frequency, utcNow);
			if (num4 != 0 && precisionPlaybackClock.Estimated(num3 + 2 * frequency) == TimeSpan.FromSeconds(4L))
			{
				return precisionPlaybackClock.PositionRevision != positionRevision;
			}
			return false;
		});
		Check("V1.7.5: word-timed lyrics move as one text element through interrupted motion", () =>
		{
			Canvas canvas = new Canvas();
			LyricMotion lyricMotion = new LyricMotion(canvas);
			lyricMotion.Configure(570.0, 1.0, highContrast: false, 0.5);
			LyricLine[] lines2 = new LyricLine[3]
			{
				new LyricLine(TimeSpan.Zero, "First cue"),
				new LyricLine(TimeSpan.FromSeconds(1L), "Second cue", new LyricWord[2]
				{
					new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(2.5), "Second "),
					new LyricWord(TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(3L), "cue")
				}),
				new LyricLine(TimeSpan.FromSeconds(3L), "Third cue")
			};
			lyricMotion.Show(lines2, 0, 0.0, 0.0);
			TextBlock textBlock = (TextBlock)canvas.Children[1];
			TransformGroup transformGroup = (TransformGroup)textBlock.RenderTransform;
			ScaleTransform scaleTransform = (ScaleTransform)transformGroup.Children[0];
			TranslateTransform translateTransform = (TranslateTransform)transformGroup.Children[1];
			double y = translateTransform.Y;
			double scaleX = scaleTransform.ScaleX;
			lyricMotion.Show(lines2, 1, 1.0, 0.25);
			bool flag = lyricMotion.ActiveText == "Second cue" && textBlock.Text == "Second cue" && textBlock.Foreground is SolidColorBrush;
			lyricMotion.SetPlayback(TimeSpan.FromSeconds(1.5), sweep: true);
			Run sungPart = (Run)textBlock.Inlines.FirstInline;
			Run run = (Run)sungPart.NextInline;
			bool flag2 = sungPart.Foreground is LinearGradientBrush && run.Foreground is SolidColorBrush;
			bool flag3 = sungPart.TextEffects.Count == 1 && sungPart.TextEffects[0].Transform is TranslateTransform { Y: <-1.0 } && run.TextEffects.Count == 0;
			double num3 = LiftY();
			lyricMotion.SetPlayback(TimeSpan.FromSeconds(2.35), sweep: true);
			double num4 = LiftY();
			lyricMotion.SetPlayback(TimeSpan.FromSeconds(2.5), sweep: true);
			double num5 = LiftY();
			lyricMotion.SetPlayback(TimeSpan.FromSeconds(2.57), sweep: true);
			double num6 = LiftY();
			lyricMotion.SetPlayback(TimeSpan.FromSeconds(2.65), sweep: true);
			bool flag4 = num4 < num3 && num5 < num4 && num6 > num5 && num6 < 0.0 && LiftY() == 0.0;
			lyricMotion.SetPlayback(TimeSpan.FromSeconds(2L), sweep: false);
			bool flag5 = sungPart.TextEffects.Count == 0;
			lyricMotion.Tick(1.08);
			double y2 = translateTransform.Y;
			bool flag6 = scaleTransform.ScaleX == scaleX;
			lyricMotion.Show(lines2, 2, 1.08, 0.25);
			bool flag7 = translateTransform.Y == y2;
			lyricMotion.Tick(1.33);
			return (((flag & flag2 & flag3 & flag4 & flag5) && sungPart.ReadLocalValue(TextElement.ForegroundProperty) == DependencyProperty.UnsetValue && textBlock == canvas.Children[1] && y > y2) & flag7 & flag6) && scaleTransform.ScaleX == scaleX && translateTransform.Y < y2 && lyricMotion.ActiveText == "Third cue" && canvas.Children.Count == 7;
			double LiftY()
			{
				if (sungPart.TextEffects.Count != 0)
				{
					return sungPart.TextEffects[0].Transform.Value.OffsetY;
				}
				return 0.0;
			}
		});
		Check("Precision clock: stale timeline falls back without false backjump", () =>
		{
			PrecisionPlaybackClock precisionPlaybackClock = new PrecisionPlaybackClock();
			long num3 = PrecisionPlaybackClock.Stamp();
			DateTimeOffset utcNow = DateTimeOffset.UtcNow;
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(22L), TimeSpan.FromSeconds(180L), utcNow, Playing: true, Valid: true), 1.0, num3, utcNow, newTrack: true);
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromSeconds(22L), TimeSpan.FromSeconds(180L), utcNow.AddMinutes(-5.0), Playing: true, Valid: true), 1.0, num3 + 3 * Stopwatch.Frequency, utcNow.AddSeconds(3.0));
			TimeSpan? timeSpan = precisionPlaybackClock.Estimated(num3 + 3 * Stopwatch.Frequency);
			return timeSpan.HasValue && Math.Abs(timeSpan.Value.TotalSeconds - 25.0) < 0.03;
		});
		Check("Lyrics sync: song offsets persist without modifying user settings", () =>
		{
			string text = Path.Combine(Path.GetTempPath(), "CVSync-Test-" + Guid.NewGuid().ToString("N") + ".json");
			try
			{
				string text2 = LyricsSyncSettings.SongKey("Example", "Artist", "Album", TimeSpan.FromSeconds(180L));
				LyricsSyncSettings lyricsSyncSettings = new LyricsSyncSettings(text);
				lyricsSyncSettings.AdjustGlobal(100);
				lyricsSyncSettings.AdjustSong(text2, 350);
				LyricsSyncSettings lyricsSyncSettings2 = new LyricsSyncSettings(text);
				return lyricsSyncSettings2.EffectiveMs(text2, null) == 450 && lyricsSyncSettings2.Apply(TimeSpan.FromSeconds(10L), text2, null) == TimeSpan.FromMilliseconds(10450L);
			}
			finally
			{
				if (File.Exists(text))
				{
					File.Delete(text);
				}
			}
		});
		Check("Karaoke gradient: active word uses real-progress sweep", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel);
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(3L), "Hello "),
				new LyricWord(TimeSpan.FromSeconds(3L), TimeSpan.FromSeconds(4L), "world")
			};
			if (!karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(1L), "Hello world", words)))
			{
				return false;
			}
			karaokeWords.Update(TimeSpan.FromMilliseconds(1200L));
			TextBlock textBlock = (TextBlock)wrapPanel.Children[0];
			if (!(textBlock.Foreground is LinearGradientBrush linearGradientBrush))
			{
				return false;
			}
			double offset = linearGradientBrush.GradientStops[1].Offset;
			karaokeWords.Update(TimeSpan.FromMilliseconds(2200L));
			bool flag = linearGradientBrush.GradientStops[1].Offset > offset + 0.15;
			karaokeWords.ReducedMotion = true;
			karaokeWords.Update(TimeSpan.FromMilliseconds(2400L));
			ScaleTransform scaleTransform = (ScaleTransform)textBlock.RenderTransform;
			return flag && karaokeWords.CurrentWordIndex == 0 && Math.Abs(scaleTransform.ScaleX - 1.0) < 0.001;
		});
		Check("Cover: 512px circular texture is frozen and reused", () =>
		{
			DrawingVisual drawingVisual = new DrawingVisual();
			using (DrawingContext drawingContext = drawingVisual.RenderOpen())
			{
				drawingContext.DrawRectangle(Brushes.CornflowerBlue, null, new Rect(0.0, 0.0, 240.0, 160.0));
			}
			RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(240, 160, 96.0, 96.0, PixelFormats.Pbgra32);
			renderTargetBitmap.Render(drawingVisual);
			renderTargetBitmap.Freeze();
			VinylVisual vinylVisual = new VinylVisual
			{
				CoverRotates = true
			};
			vinylVisual.SetTrack(playing: true, renderTargetBitmap, changed: true);
			if (!vinylVisual.CachedCoverFrozen || vinylVisual.CachedCoverPixelWidth != 512)
			{
				return false;
			}
			vinylVisual.Tick(0.3, null);
			return vinylVisual.CachedCoverFrozen && vinylVisual.CachedCoverPixelWidth == 512 && vinylVisual.RotationDegrees > 0.0;
		});
		Check("Vinyl material cached and frozen", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			return vinylVisual.CachedMaterialFrozen && vinylVisual.GrooveCount > 45 && vinylVisual.Quality == VinylQuality.Balanced;
		});
		Check("Vinyl quality changes cached groove density", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			int grooveCount = vinylVisual.GrooveCount;
			vinylVisual.SetQuality(VinylQuality.UltraLight);
			int grooveCount2 = vinylVisual.GrooveCount;
			vinylVisual.SetQuality(VinylQuality.Cinematic);
			return vinylVisual.CachedMaterialFrozen && grooveCount2 < grooveCount && vinylVisual.GrooveCount >= grooveCount;
		});
		Check("Audio attack and release use actual bounded data", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			float[] array = new float[92];
			array[15] = 1f;
			vinylVisual.SetTrack(playing: true, null, changed: false);
			vinylVisual.Tick(0.016, array);
			float num3 = vinylVisual.SpectrumValue(15);
			vinylVisual.Tick(0.016, array);
			float num4 = vinylVisual.SpectrumValue(15);
			vinylVisual.SetTrack(playing: false, null, changed: false);
			vinylVisual.Tick(0.016, null);
			float num5 = vinylVisual.SpectrumValue(15);
			return num3 > 0f && num3 < num4 && num4 < 1f && num5 < num4 && num5 > 0f;
		});
		Check("Liquid wave closes at the seam and responds within safe bounds", () =>
		{
			for (int i = 0; i < 144; i++)
			{
				double a = i * Math.PI * 2 / 144;
				double quiet = VinylVisual.LiquidRadius(a, 0, .7, .3, .2, .2, .2);
				double loud = VinylVisual.LiquidRadius(a, 1, .7, .3, .2, .2, .2);
				if (quiet < 116 || loud > 150 || loud <= quiet) return false;
			}
			return Math.Abs(VinylVisual.LiquidRadius(0, .5, .7, .3, .2, .2, .2) - VinylVisual.LiquidRadius(2 * Math.PI, .5, .7, .3, .2, .2, .2)) < 1e-9 &&
				Math.Abs(VinylVisual.LiquidRadius(1.2, .5, 0, .3, .2, .2, .2) - VinylVisual.LiquidRadius(1.2, .5, 2 * Math.PI, .3, .2, .2, .2)) < 1e-9;
		});
		Check("Spectrum spatial smoothing preserves silence, local peaks and the circular seam", () =>
		{
			var bands = new float[92];
			if (VinylVisual.SmoothSpectrumBand(bands, 0) != 0) return false;
			bands[0] = 1;
			double center = VinylVisual.SmoothSpectrumBand(bands, 0);
			double left = VinylVisual.SmoothSpectrumBand(bands, 91);
			double right = VinylVisual.SmoothSpectrumBand(bands, 1);
			double distant = VinylVisual.SmoothSpectrumBand(bands, 4);
			return center > left && left > 0 && Math.Abs(left-right) < 1e-9 && distant == 0;
		});
		Check("Real FFT pipeline separates synthetic bass, mid and treble and decays in silence", () =>
		{
			int Peak(double hz)
			{
				using var engine = new AudioEngine();
				var samples = new float[2048 * 8];
				for (int i = 0; i < samples.Length; i++) samples[i] = (float)(.45 * Math.Sin(2 * Math.PI * hz * i / 48000));
				engine.ProcessMonoSamplesForTest(samples, 48000);
				var spectrum = engine.Snapshot();
				if (spectrum.Max() < .05f) return -1;
				int peak = Array.IndexOf(spectrum, spectrum.Max());
				engine.ProcessMonoSamplesForTest(new float[2048 * 64], 48000);
				return engine.Snapshot().Max() < .001f ? peak : -1;
			}
			int bass = Peak(100), mid = Peak(1000), high = Peak(8000);
			return bass >= 0 && bass < mid && mid < high && high < 92;
		});
        Check("HYPER PULSE: stereo antiphase survives per-channel power analysis; Smooth remains available", () =>
        {
            using var hyper = new AudioEngine { HyperPulseEnabled = true };
            using var legacy = new AudioEngine { HyperPulseEnabled = false };
            var stereo = new float[48000 * 2 / 2];
            for (int i = 0; i < stereo.Length / 2; i++)
            {
                float v = (float)(.177 * Math.Sin(2 * Math.PI * 1000 * i / 48000));
                stereo[i*2] = v; stereo[i*2+1] = -v;
            }
            hyper.ProcessInterleavedSamplesForTest(stereo, 2, 48000);
            legacy.ProcessInterleavedSamplesForTest(stereo, 2, 48000);
            return hyper.Snapshot().Max() > .22f && legacy.Snapshot().Max() < .001f;
        });
        Check("HYPER PULSE: quiet signal, bounded output and silence recovery across capture rates", () =>
        {
            foreach (int rate in new[] {44100,48000,96000})
            {
                using var engine = new AudioEngine();
                var signal = new float[rate / 2];
                for (int i = 0; i < signal.Length; i++)
                    signal[i] = (float)(Math.Pow(10,-36.0/20) * Math.Sin(2*Math.PI*1000*i/rate));
                engine.ProcessMonoSamplesForTest(signal,rate);
                var levels=engine.Snapshot();
                if (levels.Max() < .22f || levels.Any(x => !float.IsFinite(x) || x < 0 || x > .94f)) return false;
                engine.ProcessMonoSamplesForTest(new float[rate],rate);
                if (engine.Snapshot().Max() > .02f) return false;
            }
            return true;
        });
        Check("HYPER PULSE: geometry stays within viewport at multiple sizes and offscreen DPI", () =>
        {
            for (int i=0;i<720;i++)
            {
                double angle=i*Math.PI/360;
                double quiet=VinylVisual.HyperPulseRadius(angle,0,.7,.3,.2,.3,.4);
                double loud=VinylVisual.HyperPulseRadius(angle,1,.7,.3,.2,.3,.4);
                if (quiet < 116 || loud <= quiet || loud > 168) return false;
            }
            foreach (var pair in new[] {(Size:260,Dpi:96),(Size:350,Dpi:120),(Size:460,Dpi:144),(Size:520,Dpi:192)})
            {
                var visual = new VinylVisual { HyperPulseEnabled = true, Width=pair.Size, Height=pair.Size };
                visual.Measure(new Size(pair.Size,pair.Size));
                visual.Arrange(new Rect(0,0,pair.Size,pair.Size));
                visual.UpdateLayout();
                visual.SetTrack(true,null,false);
                var bands=Enumerable.Repeat(.94f,92).ToArray();
                for(int i=0;i<10;i++) visual.Tick(1.0/60,bands);
                int px=(int)Math.Ceiling(pair.Size*pair.Dpi/96.0);
                var bitmap=new RenderTargetBitmap(px,px,pair.Dpi,pair.Dpi,PixelFormats.Pbgra32);
                var drawing = new DrawingVisual();
                using (var context = drawing.RenderOpen()) visual.QaDraw(context);
                bitmap.Render(drawing);
                if(visual.QaWaveMaxRadius<150 || visual.QaWaveMaxRadius>171)
                    throw new InvalidOperationException($"Size={pair.Size}, DPI={pair.Dpi}, radius={visual.QaWaveMaxRadius:F3}, actual={visual.ActualWidth:F1}");
                var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bitmap));
                Directory.CreateDirectory(SettingsStore.DirectoryPath);
                using var f=File.Create(Path.Combine(SettingsStore.DirectoryPath,$"hyper-pulse-geometry-{pair.Size}-{pair.Dpi}.png"));
                enc.Save(f);
            }
            return true;
        });
        Check("FLUID PULSE: periodic C1 seam, bounded curve and safe small-size fallback", () =>
        {
            var ring = new FluidPulseRing();
            var rng = new Random(41);
            foreach (double size in new[] { 180d, 350d, 520d })
            foreach (double dpi in new[] { 1d, 1.5d, 2d })
            {
                double safe = FluidPulseRing.SafeLimit(size, size * 1.2, size / 350, dpi, 4);
                for (int k = 0; k < 100; k++)
                {
                    var bands = new float[92];
                    for (int b = 0; b < bands.Length; b++)
                        bands[b] = k == 0 ? 0 : k == 1 ? 1 : k == 2 ? (b % 2 == 0 ? 1 : 0) : (float)rng.NextDouble();
                    if (ring.Build(bands, safe) == null || !ring.VerifyLastCurve(safe)) return false;
                    if (k == 0 && ring.MaxExtent > 116) return false;
                }
            }
            return ring.Build(new float[92], 110) == null;
        });
        Check("HYPER PULSE: audio mode is persisted with appearance profiles", () =>
        {
            var settings=new AppSettings();
            if(!settings.HyperPulseEnabled) return false;
            settings.HyperPulseEnabled=false;
            var profile=VisionProfiles.Capture(settings);
            settings.HyperPulseEnabled=true;
            VisionProfiles.Apply(settings,profile);
            return !settings.HyperPulseEnabled;
        });
		Check("Liquid flow follows actual audio energy and eases down on pause", () =>
		{
			var quiet = new VinylVisual();
			var loud = new VinylVisual();
			quiet.SetTrack(true, null, false); loud.SetTrack(true, null, false);
			var silence = new float[92]; var music = Enumerable.Repeat(.7f, 92).ToArray();
			for (int i = 0; i < 180; i++) { quiet.Tick(1.0/60, silence); loud.Tick(1.0/60, music); }
			double running = loud.FlowSpeedDegrees;
			if (quiet.FlowSpeedDegrees != 0 || running <= 3 || loud.FlowDegrees <= 1) return false;
			loud.SetTrack(false, null, false);
			for (int i = 0; i < 300; i++) loud.Tick(1.0/60, null);
			return loud.FlowSpeedDegrees < running * .03;
		});
		Check("Liquid flow changes phase and responds differently to music levels", () =>
		{
			var low = new VinylVisual(); var high = new VinylVisual();
			low.SetTrack(true, null, false); high.SetTrack(true, null, false);
			var soft = Enumerable.Repeat(.04f, 92).ToArray(); var strong = Enumerable.Repeat(.8f, 92).ToArray();
			for (int i = 0; i < 180; i++) { low.Tick(1.0/60, soft); high.Tick(1.0/60, strong); }
			if (high.FlowSpeedDegrees <= low.FlowSpeedDegrees || high.FlowDegrees <= low.FlowDegrees) return false;
			double first = VinylVisual.LiquidRadius(.8, .2, 0, 0, .3, .3, .2);
			double later = VinylVisual.LiquidRadius(.8 - .2, .2, .4, .15, .3, .3, .2);
			return Math.Abs(first - later) > .05;
		});
		Check("Vinyl rotation is time-based and slows on pause", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			vinylVisual.SetTrack(playing: true, null, changed: false);
			for (int i = 0; i < 120; i++)
			{
				vinylVisual.Tick(1.0 / 60.0, null);
			}
			double rotationSpeed = vinylVisual.RotationSpeed;
			vinylVisual.SetTrack(playing: false, null, changed: false);
			for (int j = 0; j < 120; j++)
			{
				vinylVisual.Tick(1.0 / 60.0, null);
			}
			return rotationSpeed > 180.0 && rotationSpeed < 201.0 && vinylVisual.RotationSpeed < rotationSpeed * 0.08;
		});
		Check("Ultimate P1: active word keeps timestamp and smooth opacity", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel);
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(1.6), "Hello "),
				new LyricWord(TimeSpan.FromSeconds(1.6), TimeSpan.FromSeconds(2.4), "future")
			};
			if (!karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(1L), "Hello future", words)))
			{
				return false;
			}
			karaokeWords.Update(TimeSpan.FromMilliseconds(1500L));
			TextBlock textBlock = (TextBlock)wrapPanel.Children[0];
			bool num3 = karaokeWords.CurrentWordIndex == 0 && textBlock.Effect is DropShadowEffect;
			karaokeWords.Update(TimeSpan.FromMilliseconds(1700L));
			TextBlock textBlock2 = (TextBlock)wrapPanel.Children[1];
			return num3 && karaokeWords.CurrentWordIndex == 1 && textBlock2.Effect is DropShadowEffect && textBlock.Effect == null && textBlock2.RenderTransform is ScaleTransform;
		});
		Check("Ultimate P1: line entrance uses inexpensive WPF transforms", () =>
		{
			Canvas canvas = new Canvas();
			LyricMotion lyricMotion = new LyricMotion(canvas);
			lyricMotion.Configure(576.0, 1.0, highContrast: false, 0.5);
			LyricLine[] lines2 = new LyricLine[2]
			{
				new LyricLine(TimeSpan.Zero, "One"),
				new LyricLine(TimeSpan.FromSeconds(1L), "Two")
			};
			lyricMotion.Show(lines2, 0, 0.0, 0.0);
			TextBlock textBlock = (TextBlock)canvas.Children[1];
			TranslateTransform translateTransform = (TranslateTransform)((TransformGroup)textBlock.RenderTransform).Children[1];
			double y = translateTransform.Y;
			double width = textBlock.Width;
			lyricMotion.Show(lines2, 1, 1.0, 0.25);
			lyricMotion.Tick(1.125);
			return translateTransform.Y < y && textBlock.Width == width && textBlock.Opacity > 0.43 && textBlock.Opacity < 1.0;
		});
		Check("Ultimate accessibility: high-contrast pending lyrics stay readable", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel)
			{
				HighContrast = true
			};
			karaokeWords.ApplyTheme(AlbumPalette.Neutral);
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(2L), "Hello "),
				new LyricWord(TimeSpan.FromSeconds(2L), TimeSpan.FromSeconds(3L), "world")
			};
			if (!karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(1L), "Hello world", words)))
			{
				return false;
			}
			karaokeWords.Update(TimeSpan.FromMilliseconds(1500L));
			TextBlock textBlock = (TextBlock)wrapPanel.Children[1];
			return textBlock.Foreground is SolidColorBrush { Color: { R: >=220 } } && textBlock.Opacity >= 0.85 && karaokeWords.CurrentWordIndex == 0;
		});
		Check("Ultimate P3: lyrics editor YAML keeps real word end timestamps", () =>
		{
			LyricResult lyricResult = LyricsEditorDocument.Validate(LyricsEditorDocument.Export(new LyricResult(new LyricLine[1]
			{
				new LyricLine(TimeSpan.FromSeconds(1L), "Hello future", new LyricWord[2]
				{
					new LyricWord(TimeSpan.FromMilliseconds(1000L), TimeSpan.FromMilliseconds(1580L), "Hello "),
					new LyricWord(TimeSpan.FromMilliseconds(1580L), TimeSpan.FromMilliseconds(2390L), "future")
				})
			}, "own", Synchronized: true, "Test", "Word")), "Word");
			if (lyricResult.Lines.Count == 1)
			{
				IReadOnlyList<LyricWord>? words = lyricResult.Lines[0].Words;
				if (words != null && words.Count == 2)
				{
					return lyricResult.Lines[0].Words?[1].End == TimeSpan.FromMilliseconds(2390L);
				}
			}
			return false;
		});
		Check("Ultimate P3: editor time shifts are explicit and reversible", () =>
		{
			string text = "[00:01.00]Original line";
			string text2 = LyricsEditorDocument.ShiftCurrentTimestamp(text, 5, 50);
			string text3 = LyricsEditorDocument.ShiftCurrentTimestamp(text2, 5, -50);
			string text4 = LyricsEditorDocument.ShiftCurrentTimestamp("      - start_ms: 1000", 10, 50);
			return text2.StartsWith("[00:01.05]") && text3 == text && text4.Contains("1050") && LyricsEditorDocument.Validate(text2, "Line").Lines[0].Time == TimeSpan.FromMilliseconds(1050L);
		});
		Check("Ultimate P3: plain text stays unsynchronized after edit", () =>
		{
			LyricResult lyricResult = LyricsEditorDocument.Validate("First stanza\nSecond stanza", "Plain");
			return lyricResult.Lines.Count == 0 && !lyricResult.Synchronized && lyricResult.PlainText == "First stanza\nSecond stanza";
		});
		Check("Ultimate P3: editor WPF layout initializes without media", () =>
		{
			LyricsEditorWindow lyricsEditorWindow = new LyricsEditorWindow(new MainWindow(), "0123456789ABCDEF01234567", LyricResult.Unavailable("Kein Text"));
			return lyricsEditorWindow.Content is Grid && lyricsEditorWindow.Title.Contains("Lyrics") && lyricsEditorWindow.Width >= 700.0;
		});
		Check("Ultimate P3: lyrics editor renders actual WPF controls", () =>
		{
			MainWindow host = new MainWindow();
			LyricResult result2 = new LyricResult(new LyricLine[1]
			{
				new LyricLine(TimeSpan.FromSeconds(1L), "Hello future", new LyricWord[2]
				{
					new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(2L), "Hello "),
					new LyricWord(TimeSpan.FromSeconds(2L), TimeSpan.FromSeconds(3L), "future")
				})
			}, "Local QA", Synchronized: true, "Own Test", "Word");
			if (!(new LyricsEditorWindow(host, "0123456789ABCDEF01234567", result2).Content is Grid grid))
			{
				return false;
			}
			grid.Measure(new Size(830.0, 660.0));
			grid.Arrange(new Rect(0.0, 0.0, 830.0, 660.0));
			grid.UpdateLayout();
			RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(830, 660, 96.0, 96.0, PixelFormats.Pbgra32);
			renderTargetBitmap.Render(grid);
			string path = Path.Combine(SettingsStore.DirectoryPath, "ultimate-editor-layout.png");
			Directory.CreateDirectory(SettingsStore.DirectoryPath);
			PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder
			{
				Frames = { BitmapFrame.Create(renderTargetBitmap) }
			};
			using (FileStream stream = File.Create(path))
			{
				pngBitmapEncoder.Save(stream);
			}
			return renderTargetBitmap.PixelWidth == 830 && File.Exists(path);
		});
		Check("Ultimate P3: editor preview follows exact word timestamps", () =>
		{
			MainWindow host = new MainWindow();
			LyricResult result2 = new LyricResult(new LyricLine[1]
			{
				new LyricLine(TimeSpan.FromMilliseconds(1000L), "Hello future", new LyricWord[2]
				{
					new LyricWord(TimeSpan.FromMilliseconds(1000L), TimeSpan.FromMilliseconds(1600L), "Hello "),
					new LyricWord(TimeSpan.FromMilliseconds(1600L), TimeSpan.FromMilliseconds(2300L), "future")
				})
			}, "Own demo", Synchronized: true, "Test", "Word");
			LyricsEditorWindow obj = new LyricsEditorWindow(host, "0123456789ABCDEF01234567", result2);
			typeof(LyricsEditorWindow).GetMethod("LoadPreview", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(obj, null);
			FieldInfo? field = typeof(LyricsEditorWindow).GetField("_karaoke", BindingFlags.Instance | BindingFlags.NonPublic);
			FieldInfo? field2 = typeof(LyricsEditorWindow).GetField("_seek", BindingFlags.Instance | BindingFlags.NonPublic);
			KaraokeWords? karaokeWords = field?.GetValue(obj) as KaraokeWords;
			Slider? slider = field2?.GetValue(obj) as Slider;
			if (karaokeWords == null || slider == null || karaokeWords.CurrentWordIndex != 0)
			{
				return false;
			}
			slider.Value = 1800.0;
			return karaokeWords.CurrentWordIndex == 1;
		});
		Check("ZeroStutter: 60/120/180Hz never change vinyl angular velocity", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			VinylVisual vinylVisual2 = new VinylVisual();
			VinylVisual vinylVisual3 = new VinylVisual();
			VinylVisual[] array = new VinylVisual[3] { vinylVisual, vinylVisual2, vinylVisual3 };
			for (int i = 0; i < array.Length; i++)
			{
				array[i].SetTrack(playing: true, null, changed: false);
			}
			for (int j = 0; j < 600; j++)
			{
				vinylVisual.Tick(1.0 / 60.0, null);
			}
			for (int k = 0; k < 1200; k++)
			{
				vinylVisual2.Tick(1.0 / 120.0, null);
			}
			for (int l = 0; l < 1800; l++)
			{
				vinylVisual3.Tick(1.0 / 180.0, null);
			}
			return Math.Abs(vinylVisual.RotationDegrees - vinylVisual2.RotationDegrees) < 0.001 && Math.Abs(vinylVisual2.RotationDegrees - vinylVisual3.RotationDegrees) < 0.001 && Math.Abs(vinylVisual.RotationSpeed - vinylVisual2.RotationSpeed) < 0.001 && Math.Abs(vinylVisual2.RotationSpeed - vinylVisual3.RotationSpeed) < 0.001;
		});
		Check("ZeroStutter: high-refresh scheduler is frame-rate independent", () =>
		{
			FramePacingScheduler framePacingScheduler = new FramePacingScheduler();
			FramePacingScheduler framePacingScheduler2 = new FramePacingScheduler();
			int num3 = 0;
			int num4 = 0;
			for (int i = 0; i <= 1800; i++)
			{
				double monotonicSeconds = 1.0 + (double)i / 180.0;
				if (framePacingScheduler.ShouldUpdate(monotonicSeconds, 5.555555555555555))
				{
					num3++;
				}
				if (framePacingScheduler2.ShouldUpdate(monotonicSeconds, 16.666666666666668))
				{
					num4++;
				}
			}
			return num3 > 1550 && num3 <= 1801 && num4 >= 560 && num4 <= 650 && num3 > num4 * 2;
		});
		Check("ZeroStutter: long monotonic gap loses no record rotation", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			VinylVisual vinylVisual2 = new VinylVisual();
			vinylVisual.SetTrack(playing: true, null, changed: false);
			vinylVisual2.SetTrack(playing: true, null, changed: false);
			for (int i = 0; i < 180; i++)
			{
				vinylVisual.Tick(1.0, null);
			}
			vinylVisual2.Tick(180.0, null);
			return Math.Abs(vinylVisual.RotationDegrees - vinylVisual2.RotationDegrees) < 0.001 && Math.Abs(vinylVisual.RotationSpeed - vinylVisual2.RotationSpeed) < 0.001;
		});
		Check("Ultimate P0: analytic vinyl rotation is invariant to frame drops", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			VinylVisual vinylVisual2 = new VinylVisual();
			vinylVisual.SetTrack(playing: true, null, changed: false);
			vinylVisual2.SetTrack(playing: true, null, changed: false);
			for (int i = 0; i < 120; i++)
			{
				vinylVisual.Tick(1.0 / 60.0, null);
			}
			vinylVisual2.Tick(0.45, null);
			vinylVisual2.Tick(0.75, null);
			vinylVisual2.Tick(0.8, null);
			double num3 = Math.Abs(vinylVisual.RotationDegrees - vinylVisual2.RotationDegrees);
			double num4 = Math.Abs(vinylVisual.RotationSpeed - vinylVisual2.RotationSpeed);
			return num3 < 0.0005 && num4 < 0.0005;
		});
		Check("Ultimate P0: paused vinyl retains angle while easing to stop", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			vinylVisual.SetTrack(playing: true, null, changed: false);
			vinylVisual.Tick(3.0, null);
			double rotationDegrees = vinylVisual.RotationDegrees;
			vinylVisual.SetTrack(playing: false, null, changed: false);
			vinylVisual.Tick(1.2, null);
			double rotationSpeed = vinylVisual.RotationSpeed;
			vinylVisual.Tick(3.0, null);
			return rotationDegrees >= 0.0 && rotationDegrees < 360.0 && rotationSpeed > 0.0 && rotationSpeed < 40.0 && vinylVisual.RotationSpeed < 0.3 && vinylVisual.RotationDegrees >= 0.0 && vinylVisual.RotationDegrees < 360.0;
		});
		Check("Ultimate P0: anchored scheduler avoids extra wait after late frame", () =>
		{
			FramePacingScheduler framePacingScheduler = new FramePacingScheduler();
			double[] array = new double[12]
			{
				1.0, 1.0056, 1.0112, 1.0168, 1.0224, 1.028, 1.055, 1.0606, 1.0662, 1.0718,
				1.0774, 1.083
			};
			int num3 = 0;
			double num4 = 0.0;
			int num5 = 0;
			double[] array2 = array;
			foreach (double num6 in array2)
			{
				if (framePacingScheduler.ShouldUpdate(num6, 16.67))
				{
					num3++;
				}
				if (num4 == 0.0 || (num6 - num4) * 1000.0 >= 15.670000000000002)
				{
					num5++;
					num4 = num6;
				}
			}
			return num3 >= num5 && num3 <= array.Length && !framePacingScheduler.ShouldUpdate(double.NaN, 16.67);
		});
		Check("Zero Stutter: early compositor callbacks do not skip 60Hz frames", () =>
		{
			FramePacingScheduler framePacingScheduler = new FramePacingScheduler();
			double[] array = new double[5] { 0.0, -0.0014, 0.0003, -0.0012, 0.0 };
			int num3 = 0;
			for (int i = 0; i < 180; i++)
			{
				double monotonicSeconds = 1.0 + (double)i * 0.01667 + array[i % array.Length];
				if (framePacingScheduler.ShouldUpdate(monotonicSeconds, 16.67))
				{
					num3++;
				}
			}
			return num3 == 180;
		});
		Check("Ultimate P0: bounded frame pacing histogram percentiles", () =>
		{
			FramePacingStats framePacingStats = new FramePacingStats();
			long num3 = Stopwatch.GetTimestamp();
			framePacingStats.AddFrame(num3, 16.67);
			for (int i = 0; i < 120; i++)
			{
				num3 += (long)((double)Stopwatch.Frequency * ((i == 75) ? 0.045 : 0.0167));
				framePacingStats.AddFrame(num3, 16.67);
			}
			FramePacingSample sample = framePacingStats.GetSample();
			return sample.Samples == 120 && sample.P95Ms > 15.0 && sample.P95Ms < 18.0 && sample.MaxMs > 40.0 && sample.EstimatedMisses >= 1;
		});
		Check("Ultimate P0: audio spectrum snapshot reuses caller buffer", () =>
		{
			using AudioEngine audioEngine = new AudioEngine();
			float[] array = new float[92];
			audioEngine.SnapshotInto(array);
			audioEngine.SnapshotInto(array);
			return array.Length == 92 && array.All((float x) => x == 0f);
		});
		Check("Vinyl renderer quality renders with WPF", () =>
		{
			VinylVisual vinylVisual = new VinylVisual
			{
				CenterTransparent = false
			};
			vinylVisual.Measure(new Size(350.0, 350.0));
			vinylVisual.Arrange(new Rect(0.0, 0.0, 350.0, 350.0));
			float[] array = new float[92];
			array[15] = 0.8f;
			vinylVisual.SetTrack(playing: true, null, changed: false);
			vinylVisual.Tick(0.016, array);
			VinylQuality[] array2 = new VinylQuality[3]
			{
				VinylQuality.UltraLight,
				VinylQuality.Balanced,
				VinylQuality.Cinematic
			};
			foreach (VinylQuality quality in array2)
			{
				vinylVisual.SetQuality(quality);
				RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(350, 350, 96.0, 96.0, PixelFormats.Pbgra32);
				renderTargetBitmap.Render(vinylVisual);
				if (vinylVisual.LastRenderMs <= 0.0)
				{
					return false;
				}
				byte[] array3 = new byte[4];
				renderTargetBitmap.CopyPixels(new Int32Rect(175, 175, 1, 1), array3, 4, 0);
				if (array3[3] < 180)
				{
					return false;
				}
			}
			return true;
		});
		Check("Lyrics version matching rejects live/remix substitutions", () =>
		{
			using JsonDocument jsonDocument3 = JsonDocument.Parse("{\"trackName\":\"Original Echo\",\"artistName\":\"Test Singer\",\"duration\":200}");
			using JsonDocument jsonDocument4 = JsonDocument.Parse("{\"trackName\":\"Original Echo (Remix)\",\"artistName\":\"Test Singer\",\"duration\":200}");
			return !LyricsService.MetadataMatches(jsonDocument3.RootElement, "Original Echo (Live)", "Test Singer", "", TimeSpan.FromSeconds(200L)) && !LyricsService.MetadataMatches(jsonDocument4.RootElement, "Original Echo", "Test Singer", "", TimeSpan.FromSeconds(200L)) && LyricsService.MetadataMatches(jsonDocument3.RootElement, "Original Echo", "Test Singer", "", TimeSpan.FromSeconds(200L));
		});
		Check("Lyrics duration and primary artist reject wrong recording", () =>
		{
			using JsonDocument jsonDocument3 = JsonDocument.Parse("{\"trackName\":\"Original Echo\",\"artistName\":\"Another Singer\",\"duration\":202}");
			using JsonDocument jsonDocument4 = JsonDocument.Parse("{\"trackName\":\"Original Echo\",\"artistName\":\"Test Singer\",\"duration\":225}");
			return !LyricsService.MetadataMatches(jsonDocument3.RootElement, "Original Echo", "Test Singer", "", TimeSpan.FromSeconds(202L)) && !LyricsService.MetadataMatches(jsonDocument4.RootElement, "Original Echo", "Test Singer", "", TimeSpan.FromSeconds(202L));
		});
		Check("Lyrics candidates prefer synchronized exact album recording", () =>
		{
			using JsonDocument jsonDocument3 = JsonDocument.Parse("[{\"id\":11,\"trackName\":\"Original Echo\",\"artistName\":\"Test Singer\",\"albumName\":\"Wrong Album\",\"duration\":201,\"syncedLyrics\":\"[00:01.00]Sample\"},{\"id\":12,\"trackName\":\"Original Echo\",\"artistName\":\"Test Singer\",\"albumName\":\"Original Album\",\"duration\":200,\"syncedLyrics\":\"[00:01.00]Sample\"},{\"id\":13,\"trackName\":\"Original Echo (Live)\",\"artistName\":\"Test Singer\",\"albumName\":\"Original Album\",\"duration\":200,\"syncedLyrics\":\"[00:01.00]Sample\"}]");
			IReadOnlyList<LyricAlternative> readOnlyList3 = LyricsService.RankAlternatives(jsonDocument3.RootElement, "Original Echo", "Test Singer", "Original Album", TimeSpan.FromSeconds(200L));
			return readOnlyList3.Count == 2 && readOnlyList3[0].Id == 12 && readOnlyList3[1].Id == 11;
		});
		Check("Lyrics import and manual id choices persist locally", () =>
		{
			string text = Path.Combine(Path.GetTempPath(), "CVLyricsTest-" + Guid.NewGuid().ToString("N"));
			try
			{
				LyricsLibrary lyricsLibrary = new LyricsLibrary(text);
				string key = LyricsService.SongKey("Own Sample", "Author", "Own Album", TimeSpan.FromSeconds(145L));
				lyricsLibrary.Select(key, 123);
				lyricsLibrary.Import(key, "[00:01.00]Original example line");
				LyricsLibrary lyricsLibrary2 = new LyricsLibrary(text);
				return lyricsLibrary2.SelectedId(key) == 123 && lyricsLibrary2.HasImport(key) && LyricsService.ParseLrc(lyricsLibrary2.GetImport(key) ?? "").Count == 1;
			}
			finally
			{
				if (Directory.Exists(text))
				{
					Directory.Delete(text, recursive: true);
				}
			}
		});
		Check("Universal: broad LRCLIB query rescues missing metadata search", () =>
		{
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				string absolutePath = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath;
				string query = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Query;
				if (absolutePath == "/api/get")
				{
					return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
				}
				return (absolutePath == "/api/search" && query.Contains("q=", StringComparison.Ordinal)) ? Task.FromResult(StubLyricsHttp.Json("[{\"id\":506,\"trackName\":\"Broad Original\",\"artistName\":\"Own Artist\",\"albumName\":\"Album\",\"duration\":192,\"syncedLyrics\":\"[00:02.00]Found real line\"}]")) : Task.FromResult(StubLyricsHttp.Json("[]"));
			});
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Broad Original", "Own Artist", "Album", TimeSpan.FromSeconds(192L), CancellationToken.None)).GetAwaiter().GetResult();
				return result2.Quality == "Line" && result2.Lines.Count == 1 && stubLyricsHttp.Calls == 3;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Universal: timed upgrade uses same WPF karaoke renderer", () =>
		{
			string lyricsfile = originalYaml;
			string word = JsonSerializer.Serialize(new
			{
				id = 33,
				trackName = "Upgrade Original",
				artistName = "Own Artist",
				albumName = "Album",
				duration = 200,
				hasWordSync = true,
				lyricsfile = lyricsfile,
				syncedLyrics = "[00:01.20]Hello future"
			});
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				string absolutePath = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath;
				string query = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Query;
				if (absolutePath == "/api/get")
				{
					return Task.FromResult(StubLyricsHttp.Json("{\"trackName\":\"Upgrade Original\",\"artistName\":\"Own Artist\",\"duration\":200,\"syncedLyrics\":\"[00:01.20]Hello future\"}"));
				}
				return (absolutePath == "/api/search" && query.Contains("q=", StringComparison.Ordinal)) ? Task.FromResult(StubLyricsHttp.Json("[" + word + "]")) : Task.FromResult(StubLyricsHttp.Json("[]"));
			});
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Upgrade Original", "Own Artist", "Album", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult();
				LyricResult? result3 = Task.Run(() => service.TryUpgradeWordsAsync("Upgrade Original", "Own Artist", "Album", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult();
				KaraokeWords karaokeWords = new KaraokeWords(new WrapPanel());
				if (result2.Quality != "Line" || result3?.Quality != "Word" || !karaokeWords.Setup(result3.Lines[0]))
				{
					return false;
				}
				karaokeWords.Update(TimeSpan.FromMilliseconds(1300L));
				return karaokeWords.CurrentWordIndex == 0 && stubLyricsHttp.Calls == 3;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Universal: broad query never accepts a wrong live/remix version", () =>
		{
			StubLyricsHttp transport = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				if ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath == "/api/search" && (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Query.Contains("q=", StringComparison.Ordinal))
				{
					return Task.FromResult(StubLyricsHttp.Json("[{\"id\":44,\"trackName\":\"Safe Song (Live)\",\"artistName\":\"Own Artist\",\"duration\":184,\"syncedLyrics\":\"[00:01.00]Unrelated version\"}]"));
				}
				return ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath == "/api/search") ? Task.FromResult(StubLyricsHttp.Json("[]")) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			});
			LyricsService service = new LyricsService(transport);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Safe Song", "Own Artist", "", TimeSpan.FromSeconds(184L), CancellationToken.None)).GetAwaiter().GetResult();
				return !result2.Synchronized && result2.Quality == "Keine";
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Universal: plain online lyrics upgrade to true word timestamps", () =>
		{
			string lyricsfile = JsonSerializer.Serialize(originalYaml);
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				string absolutePath = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath;
				if (absolutePath == "/api/get")
				{
					return Task.FromResult(StubLyricsHttp.Json("{\"trackName\":\"Plain Upgrade\",\"artistName\":\"Own Artist\",\"duration\":200,\"plainLyrics\":\"Hello future\"}"));
				}
				return (absolutePath == "/api/search" && (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Query.Contains("q=", StringComparison.Ordinal)) ? Task.FromResult(StubLyricsHttp.Json("[{\"id\":555,\"trackName\":\"Plain Upgrade\",\"artistName\":\"Own Artist\",\"duration\":200,\"hasWordSync\":true,\"lyricsfile\":" + lyricsfile + "}]")) : Task.FromResult(StubLyricsHttp.Json("[]"));
			});
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Plain Upgrade", "Own Artist", "", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult();
				int result3;
				if (result2.Quality == "Word" && result2.Lines.Count == 1)
				{
					IReadOnlyList<LyricWord>? words = result2.Lines[0].Words;
					if (words != null && words.Count == 2)
					{
						result3 = ((stubLyricsHttp.Calls == 3) ? 1 : 0);
						goto IL_00a3;
					}
				}
				result3 = 0;
				goto IL_00a3;
				IL_00a3:
				return (byte)result3 != 0;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("OMNISYNC: alternate feature/collaboration query recovers exact recording",()=>{
            using var svc=new LyricsService(new StubLyricsHttp((req,ct)=>{
                var uri=req.RequestUri!;
                string query=Uri.UnescapeDataString(uri.Query);
                if(uri.AbsolutePath=="/api/search"&&query.Contains("track_name=QA Song&artist_name=QA Artist, Guest",StringComparison.Ordinal))
                    return Task.FromResult(StubLyricsHttp.Json("[{\"id\":876,\"trackName\":\"QA Song\",\"artistName\":\"QA Artist, Guest\",\"albumName\":\"QA Album\",\"duration\":200,\"syncedLyrics\":\"[00:08.00]Synthetic test line\"}]"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }));
            var result=Task.Run(()=>svc.GetAsync("QA Song (feat. Guest)","QA Artist, Guest","QA Album",TimeSpan.FromSeconds(200),CancellationToken.None)).GetAwaiter().GetResult();
            return result.Quality=="Line"&&result.Source=="LRCLIB (alternative Metadaten)";
        });
        Check("V10: known different recording is rejected, even for plain text", () =>
		{
			string entries = "[{\"id\":801,\"trackName\":\"November\",\"artistName\":\"JM7\",\"duration\":202,\"plainLyrics\":\"A sample original verse\",\"syncedLyrics\":\"[00:08.00]A sample original verse\"}]";
			StubLyricsHttp transport = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) => ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath == "/api/search") ? Task.FromResult(StubLyricsHttp.Json(entries)) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
			LyricsService service = new LyricsService(transport);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("November", "JM7", "", TimeSpan.FromSeconds(190L), CancellationToken.None)).GetAwaiter().GetResult();
				return result2.Quality == "Keine" && !result2.Synchronized && result2.Lines.Count == 0 && string.IsNullOrWhiteSpace(result2.PlainText);
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Universal: large duration mismatch is rejected even as plain", () =>
		{
			StubLyricsHttp transport = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) => ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath == "/api/search") ? Task.FromResult(StubLyricsHttp.Json("[{\"id\":802,\"trackName\":\"November\",\"artistName\":\"JM7\",\"duration\":258,\"plainLyrics\":\"Unrelated recording\"}]")) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
			LyricsService service = new LyricsService(transport);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("November", "JM7", "", TimeSpan.FromSeconds(190L), CancellationToken.None)).GetAwaiter().GetResult();
				return result2.Quality == "Keine" && !result2.Synchronized;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("V7: YouTube-Music-cache TTML parses actual word time ranges", () =>
		{
			IReadOnlyList<LyricLine> readOnlyList3 = BetterLyricsTtml.Parse("<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"1.200\" end=\"3.000\"><span begin=\"1.200\" end=\"2.000\">Hello </span><span begin=\"2.000\" end=\"3.000\">future</span></p></div></body></tt>", TimeSpan.FromSeconds(20L));
			if (readOnlyList3.Count == 1 && readOnlyList3[0].Text == "Hello future")
			{
				IReadOnlyList<LyricWord>? words = readOnlyList3[0].Words;
				if (words != null && words.Count == 2 && words[0].Start == TimeSpan.FromMilliseconds(1200L) && words[0].End == TimeSpan.FromSeconds(2L))
				{
					return words[1].End == TimeSpan.FromSeconds(3L);
				}
			}
			return false;
		});
        Check("TTML: actual text-node spaces between timed spans preserved", () =>
        {
            var lines=BetterLyricsTtml.Parse("<tt><body><p begin=\"1\" end=\"4\"><span begin=\"1\" end=\"2\">Hello</span> <span begin=\"2\" end=\"3\">future</span> <span begin=\"3\" end=\"4\">world</span></p></body></tt>");
            var words=lines.Count==1 ? lines[0].Words : null;
            return words!=null && words.Count==3 && lines[0].Text=="Hello future world" && string.Concat(words.Select(w=>w.Text)).Trim()==lines[0].Text && words[1].Start==TimeSpan.FromSeconds(2);
        });
        Check("TTML: untimed lexical text preserved but not assigned invented times", () =>
        {
            var lines=BetterLyricsTtml.Parse("<tt><body><p begin=\"1\" end=\"3\"><span begin=\"1\" end=\"2\">Hello</span> missing <span begin=\"2\" end=\"3\">world</span></p></body></tt>");
            return lines.Count==1 && lines[0].Text=="Hello missing world" && (lines[0].Words?.Count ?? 0)==0;
        });
        Check("TTML: adjacent timed CJK spans do not acquire spaces", () =>
        {
            var lines=BetterLyricsTtml.Parse("<tt><p begin=\"1\" end=\"3\"><span begin=\"1\" end=\"2\">\u3053</span><span begin=\"2\" end=\"3\">\u306E</span></p></tt>");
            return lines.Count==1 && lines[0].Text=="\u3053\u306E" && lines[0].Words?.Count==2;
        });
		Check("V7: TTML rejects invalid/unbounded external document", () => BetterLyricsTtml.Parse("<!DOCTYPE tt [<!ENTITY leak SYSTEM \"file:///C:/Windows/win.ini\">]><tt><body><p begin=\"1.0\">&leak;</p></body></tt>").Count == 0 && BetterLyricsTtml.Parse("<tt><p begin=\"bad\">No clock</p></tt>").Count == 0);
		Check("V7: cached YouTube-Music word lyrics rescue unavailable LRCLIB", () =>
		{
			int cacheRequests = 0;
			StubLyricsHttp transport = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				if ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Host == "api.betterlyrics.org")
				{
					cacheRequests++;
					if (req.Headers.Contains("X-API-Key"))
					{
						throw new InvalidOperationException("No private provider key permitted");
					}
					return Task.FromResult(StubLyricsHttp.Json(JsonSerializer.Serialize(new
					{
						ttml = "<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"1.000\" end=\"2.000\"><span begin=\"1.000\" end=\"2.000\">Timed lyric</span></p></div></body></tt>",
						score = 0.96
					})));
				}
				return ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath == "/api/search") ? Task.FromResult(StubLyricsHttp.Json("[]")) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			});
			LyricsService service = new LyricsService(transport);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Cached Original", "Test Performer", "Verified Album", TimeSpan.FromSeconds(90L), CancellationToken.None)).GetAwaiter().GetResult();
				int result3;
				if (result2.Quality == "Word" && result2.Synchronized && result2.Lines.Count == 1 && result2.Status.Contains("nicht unabhängig geprüft", StringComparison.Ordinal))
				{
					IReadOnlyList<LyricWord>? words = result2.Lines[0].Words;
					if (words != null && words.Count == 1)
					{
						result3 = ((cacheRequests == 1) ? 1 : 0);
						goto IL_00a0;
					}
				}
				result3 = 0;
				goto IL_00a0;
				IL_00a0:
				return (byte)result3 != 0;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("V7: cache miss without API key falls back safely", () =>
		{
			int cacheRequests = 0;
			StubLyricsHttp transport = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				if ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Host == "api.betterlyrics.org")
				{
					cacheRequests++;
					return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
				}
				return ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath == "/api/search") ? Task.FromResult(StubLyricsHttp.Json("[]")) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			});
			LyricsService service = new LyricsService(transport);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Uncached Original", "Test Performer", "Verified Album", TimeSpan.FromSeconds(90L), CancellationToken.None)).GetAwaiter().GetResult();
				return result2.Quality == "Keine" && !result2.Synchronized && cacheRequests == 1;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("V7: lyrics.ovh suggestion finds a verified spelling variant", () =>
		{
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				string absolutePath = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath;
				if (absolutePath.StartsWith("/suggest/", StringComparison.Ordinal))
				{
					return Task.FromResult(StubLyricsHttp.Json("{\"data\":[{\"title\":\"Simple-Song\",\"duration\":180,\"artist\":{\"name\":\"Sample-Artist\"}}]}"));
				}
				if (absolutePath.Contains("Sample-Artist", StringComparison.Ordinal))
				{
					return Task.FromResult(StubLyricsHttp.Json("{\"lyrics\":\"Verified fallback verse\"}"));
				}
				return (absolutePath == "/api/search") ? Task.FromResult(StubLyricsHttp.Json("[]")) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			});
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Simple Song", "Sample Artist", "", TimeSpan.FromSeconds(180L), CancellationToken.None)).GetAwaiter().GetResult();
				if (result2.Quality != "Plain" || result2.Synchronized || result2.PlainText != "Verified fallback verse" || !result2.Source.Contains("alternative", StringComparison.Ordinal))
				{
					throw new InvalidOperationException("quality=" + result2.Quality + " status=" + result2.Status + " calls=" + stubLyricsHttp.Calls + " source=" + result2.Source);
				}
				return true;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("V7: suggestions cannot select wrong remixes or song durations", () =>
		{
			int invalidFetches = 0;
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				string absolutePath = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath;
				if (absolutePath.StartsWith("/suggest/", StringComparison.Ordinal))
				{
					return Task.FromResult(StubLyricsHttp.Json("{\"data\":[{\"title\":\"Simple Song (Live)\",\"duration\":180,\"artist\":{\"name\":\"Sample Artist\"}},{\"title\":\"Simple-Song\",\"duration\":230,\"artist\":{\"name\":\"Sample-Artist\"}}]}"));
				}
				if (absolutePath.StartsWith("/v1/", StringComparison.Ordinal))
				{
					invalidFetches++;
				}
				return (absolutePath == "/api/search") ? Task.FromResult(StubLyricsHttp.Json("[]")) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			});
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Simple Song", "Sample Artist", "", TimeSpan.FromSeconds(180L), CancellationToken.None)).GetAwaiter().GetResult();
				if (result2.Quality != "Keine" || invalidFetches != 1)
				{
					throw new InvalidOperationException("quality=" + result2.Quality + " fetches=" + invalidFetches + " calls=" + stubLyricsHttp.Calls + " status=" + result2.Status);
				}
				return true;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("V6: LRCLIB anonymous request has no unregistered App-Id", () =>
		{
			bool hasClient = false;
			bool hasInvalidAppId = false;
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				hasClient = req.Headers.Contains("Lrclib-Client");
				hasInvalidAppId = req.Headers.Contains("Lrclib-App-Id");
				return Task.FromResult(StubLyricsHttp.Json("{\"trackName\":\"Valid Song\",\"artistName\":\"Test Singer\",\"albumName\":\"Test Album\",\"duration\":200,\"syncedLyrics\":\"[00:01.00]Original sample line\"}"));
			});
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Valid Song", "Test Singer", "Test Album", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult();
				return hasClient && !hasInvalidAppId && result2.Quality == "Line" && result2.Lines.Count == 1 && stubLyricsHttp.Calls == 1;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Lyrics multi-provider plain fallback does not fabricate sync", () =>
		{
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				string absolutePath = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath;
				if ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Host == "api.lyrics.ovh")
				{
					return Task.FromResult(StubLyricsHttp.Json("{\"lyrics\":\"Original sample stanza\"}"));
				}
				return absolutePath.EndsWith("/api/search", StringComparison.Ordinal) ? Task.FromResult(StubLyricsHttp.Json("[]")) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			});
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Original Sample", "Sample Singer", "Demo Album", TimeSpan.FromSeconds(211L), CancellationToken.None)).GetAwaiter().GetResult();
				return stubLyricsHttp.Calls == 5 && result2.Quality == "Plain" && result2.Source == "lyrics.ovh" && !result2.Synchronized && result2.Lines.Count == 0 && result2.PlainText == "Original sample stanza";
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Lyrics positive cache avoids repeated network calls", () =>
		{
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) => Task.FromResult(StubLyricsHttp.Json("{\"trackName\":\"Original Song\",\"artistName\":\"Test Singer\",\"albumName\":\"Test Album\",\"duration\":200,\"syncedLyrics\":\"[00:01.00]Example\"}")));
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Original Song", "Test Singer", "Test Album", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult();
				int calls = stubLyricsHttp.Calls;
				LyricResult result3 = Task.Run(() => service.GetAsync("Original Song", "Test Singer", "Test Album", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult();
				return result2.Synchronized && result3.Synchronized && calls == 1 && stubLyricsHttp.Calls == 1 && service.LastCacheHit;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Lyrics unavailable search uses short-term negative cache", () =>
		{
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) => (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath.Contains("/search") ? Task.FromResult(StubLyricsHttp.Json("[]")) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				LyricResult result2 = Task.Run(() => service.GetAsync("Missing Original", "Sample Singer", "Album", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult();
				int calls = stubLyricsHttp.Calls;
				Task.Run(() => service.GetAsync("Missing Original", "Sample Singer", "Album", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult();
				return !result2.Synchronized && stubLyricsHttp.Calls == calls && service.LastCacheHit;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Lyrics provider 429 falls back without unauthorized requests", () =>
		{
			StubLyricsHttp stubLyricsHttp = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				if ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Host == "lrclib.net")
				{
					HttpResponseMessage httpResponseMessage2 = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
					httpResponseMessage2.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60L));
					return Task.FromResult(httpResponseMessage2);
				}
				return Task.FromResult(StubLyricsHttp.Json("{\"lyrics\":\"Example sample\"}"));
			});
			LyricsService service = new LyricsService(stubLyricsHttp);
			try
			{
				return Task.Run(() => service.GetAsync("Sample Anthem", "Sample Singer", "Album", TimeSpan.FromSeconds(200L), CancellationToken.None)).GetAwaiter().GetResult()
					.Quality == "Plain" && stubLyricsHttp.Calls == 3;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Lyrics requests cancel on song change without stale data", () =>
		{
			StubLyricsHttp transport = new StubLyricsHttp(async (HttpRequestMessage req, CancellationToken ct) =>
			{
				await Task.Delay(800, ct);
				return StubLyricsHttp.Json("{}");
			});
			LyricsService service = new LyricsService(transport);
			try
			{
				CancellationTokenSource cts = new CancellationTokenSource(35);
				try
				{
					Task.Run(() => service.GetAsync("Aborted Original", "Sample Singer", "Album", TimeSpan.FromSeconds(200L), cts.Token)).GetAwaiter().GetResult();
					return false;
				}
				catch (OperationCanceledException)
				{
					return true;
				}
				finally
				{
					if (cts != null)
					{
						((IDisposable)cts).Dispose();
					}
				}
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Lyrics alternate selection persists chosen LRCLIB id", () =>
		{
			string text = Path.Combine(Path.GetTempPath(), "CVChoice-" + Guid.NewGuid().ToString("N"));
			try
			{
				LyricsLibrary library = new LyricsLibrary(text);
				StubLyricsHttp transport = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
				{
					string absolutePath = (req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).AbsolutePath;
					if (absolutePath == "/api/get")
					{
						return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
					}
					return (absolutePath == "/api/search") ? Task.FromResult(StubLyricsHttp.Json("[{\"id\":101,\"trackName\":\"Original Choice\",\"artistName\":\"Test Singer\",\"albumName\":\"Album\",\"duration\":182,\"syncedLyrics\":\"[00:01.00]Sample A\"},{\"id\":102,\"trackName\":\"Original Choice\",\"artistName\":\"Test Singer\",\"albumName\":\"Album\",\"duration\":183,\"syncedLyrics\":\"[00:01.00]Sample B\"}]")) : Task.FromResult(StubLyricsHttp.Json("{\"id\":102,\"trackName\":\"Original Choice\",\"artistName\":\"Test Singer\",\"albumName\":\"Album\",\"duration\":183,\"syncedLyrics\":\"[00:01.00]Sample B\"}"));
				});
				LyricsService service = new LyricsService(transport, library);
				try
				{
					LyricResult result2 = Task.Run(() => service.GetAsync("Original Choice", "Test Singer", "Album", TimeSpan.FromSeconds(183L), CancellationToken.None)).GetAwaiter().GetResult();
					LyricResult? result3 = Task.Run(() => service.ChooseAlternativeAsync(102, "Original Choice", "Test Singer", "Album", TimeSpan.FromSeconds(183L), CancellationToken.None)).GetAwaiter().GetResult();
					LyricsLibrary lyricsLibrary = new LyricsLibrary(text);
					return result2.Synchronized && result3 is not null && result3.Synchronized && service.Alternatives(LyricsService.SongKey("Original Choice", "Test Singer", "Album", TimeSpan.FromSeconds(183L))).Count == 2 && lyricsLibrary.SelectedId(LyricsService.SongKey("Original Choice", "Test Singer", "Album", TimeSpan.FromSeconds(183L))) == 102;
				}
				finally
				{
					if (service != null)
					{
						((IDisposable)service).Dispose();
					}
				}
			}
			finally
			{
				if (Directory.Exists(text))
				{
					Directory.Delete(text, recursive: true);
				}
			}
		});
		Check("Lyrics 429 cooldown skips LRCLIB on next song", () =>
		{
			int lrclib = 0;
			int plain = 0;
			StubLyricsHttp transport = new StubLyricsHttp((HttpRequestMessage req, CancellationToken ct) =>
			{
				if ((req.RequestUri ?? throw new InvalidOperationException("Missing request URI")).Host == "lrclib.net")
				{
					Interlocked.Increment(ref lrclib);
					HttpResponseMessage httpResponseMessage2 = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
					httpResponseMessage2.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1L));
					return Task.FromResult(httpResponseMessage2);
				}
				Interlocked.Increment(ref plain);
				return Task.FromResult(StubLyricsHttp.Json("{\"lyrics\":\"Example sample\"}"));
			});
			LyricsService service = new LyricsService(transport);
			try
			{
				Task.Run(() => service.GetAsync("Original A", "Sample Singer", "Album", null, CancellationToken.None)).GetAwaiter().GetResult();
				Task.Run(() => service.GetAsync("Original B", "Sample Singer", "Album", null, CancellationToken.None)).GetAwaiter().GetResult();
				return lrclib == 1 && plain == 2;
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		});
		Check("Lyrics settings menu builds safely before Spotify title", () =>
		{
			MainWindow obj = new MainWindow();
			return typeof(MainWindow).GetMethod("BuildMenu", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(obj, null) is ContextMenu contextMenu && contextMenu.Items.Count > 5;
		});
		Check("Lyrics library invalid key cannot crash first launch", () =>
		{
			LyricsLibrary lyricsLibrary = new LyricsLibrary(Path.Combine(Path.GetTempPath(), "CV-empty-" + Guid.NewGuid().ToString("N")));
			return !lyricsLibrary.HasImport("") && !lyricsLibrary.HasImport("bad/path");
		});
		Check("Chromatic settings: six sections render with clear content", () =>
		{
			MainWindow host = new MainWindow();
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			using HotkeyManager hotkeys = new HotkeyManager(window, new AppSettings(), (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			SettingsWindow settingsWindow = new SettingsWindow(host, new AppSettings(), hotkeys);
			MethodInfo? method = typeof(SettingsWindow).GetMethod("Select", BindingFlags.Instance | BindingFlags.NonPublic);
			bool flag = true;
			string[] array = new string[6] { "Playback", "Lyrics", "Layout", "Design", "Keys", "App" };
			foreach (string text in array)
			{
				method?.Invoke(settingsWindow, new object[1] { text });
				flag &= settingsWindow.SettingsContent.Children.Count > 0 && !string.IsNullOrWhiteSpace(settingsWindow.SectionTitle.Text);
			}
			return flag;
		});
		Check("Chromatic palette: neutral is readable, accents adapt", () =>
		{
			AlbumPalette neutral = AlbumPalette.Neutral;
			AlbumPalette albumPalette = AlbumPalette.Analyze(Sample(234, 32, 48));
			AlbumPalette albumPalette2 = AlbumPalette.Analyze(Sample(42, 84, 233));
			return neutral.Monochrome && albumPalette.Accent.R > albumPalette.Accent.B && albumPalette2.Accent.B > albumPalette2.Accent.R && albumPalette.Highlight != albumPalette2.Highlight;
		});
		Check("Chromatic V3: one transition emits at most 25 shared updates", () =>
		{
			ChromaticDesignEngine chromaticDesignEngine = new ChromaticDesignEngine();
			int count = 0;
			AlbumPalette albumPalette = AlbumPalette.Analyze(Sample(244, 44, 59));
			chromaticDesignEngine.Changed += (ChromaticTokens tokens) =>
			{
				count++;
				if (tokens.TextPrimary.A != byte.MaxValue)
				{
					throw new Exception("Text alpha changed");
				}
			};
			chromaticDesignEngine.SetTarget(albumPalette);
			for (int num3 = 0; num3 < 110; num3++)
			{
				chromaticDesignEngine.Tick(0.009);
			}
			return count >= 20 && count <= 25 && !chromaticDesignEngine.Transitioning && chromaticDesignEngine.Tokens.Palette.Equals(albumPalette) && chromaticDesignEngine.UpdatesEmitted == count;
		});
		Check("Chromatic V3: red-blue change is shared and interruptible", () =>
		{
			ChromaticDesignEngine chromaticDesignEngine = new ChromaticDesignEngine();
			AlbumPalette albumPalette = AlbumPalette.Analyze(Sample(239, 49, 61));
			AlbumPalette albumPalette2 = AlbumPalette.Analyze(Sample(42, 83, 238));
			chromaticDesignEngine.SetTarget(albumPalette);
			chromaticDesignEngine.Tick(0.32);
			AlbumPalette palette = chromaticDesignEngine.Tokens.Palette;
			chromaticDesignEngine.SetTarget(albumPalette2);
			chromaticDesignEngine.Tick(0.36);
			AlbumPalette palette2 = chromaticDesignEngine.Tokens.Palette;
			chromaticDesignEngine.Tick(0.5);
			return !palette.Equals(albumPalette) && !palette2.Equals(albumPalette2) && chromaticDesignEngine.Tokens.Palette.Equals(albumPalette2);
		});
		Check("Chromatic V3: readable tokens for dark, red and blue albums", () =>
		{
			AlbumPalette[] source = new AlbumPalette[4]
			{
				AlbumPalette.Neutral,
				AlbumPalette.Analyze(Sample(32, 25, 39)),
				AlbumPalette.Analyze(Sample(237, 40, 64)),
				AlbumPalette.Analyze(Sample(33, 68, 247))
			};
			Color canvas = Color.FromRgb(18, 29, 39);
			return source.All((AlbumPalette p) =>
			{
				ChromaticTokens chromaticTokens = ChromaticTokens.From(p);
				return ChromaticTokens.Contrast(chromaticTokens.TextPrimary, canvas) >= 7.0 && ChromaticTokens.Contrast(chromaticTokens.TextSecondary, canvas) >= 4.5 && ChromaticTokens.Contrast(chromaticTokens.TextActive, canvas) >= 4.5 && ChromaticTokens.Contrast(chromaticTokens.Icon, canvas) >= 5.0;
			});
		});
		Check("Chromatic V3: reduced motion finishes transition immediately", () =>
		{
			ChromaticDesignEngine chromaticDesignEngine = new ChromaticDesignEngine();
			AlbumPalette albumPalette = AlbumPalette.Analyze(Sample(33, 83, 244));
			chromaticDesignEngine.SetTarget(albumPalette);
			chromaticDesignEngine.Tick(0.016, reducedMotion: true);
			return !chromaticDesignEngine.Transitioning && chromaticDesignEngine.Tokens.Palette.Equals(albumPalette);
		});
		Check("Music-adaptive vinyl: real periodic bass gives plausible BPM", () =>
		{
			MusicTempoEstimator musicTempoEstimator = new MusicTempoEstimator();
			float[] array = new float[92];
			for (int i = 0; i < 660; i++)
			{
				float num3 = ((i % 25 == 0) ? 0.91f : 0.06f);
				for (int j = 0; j < 12; j++)
				{
					array[j] = num3;
				}
				musicTempoEstimator.Observe((double)i * 0.02, array);
			}
			double? estimatedBpm = musicTempoEstimator.EstimatedBpm;
			if (estimatedBpm.HasValue)
			{
				double valueOrDefault = estimatedBpm.GetValueOrDefault();
				if (Math.Abs(valueOrDefault - 120.0) < 1.0 && musicTempoEstimator.Confidence > 0.9)
				{
					return MusicTempoEstimator.TargetRpm(valueOrDefault) > 33.333;
				}
			}
			return false;
		});
		Check("Music-adaptive vinyl: irregular pulses never invent stable BPM", () =>
		{
			MusicTempoEstimator musicTempoEstimator = new MusicTempoEstimator();
			float[] array = new float[92];
			double num3 = 0.0;
			double[] array2 = new double[12]
			{
				0.36, 0.94, 0.41, 0.72, 1.05, 0.38, 0.78, 0.43, 0.89, 0.36,
				0.95, 0.48
			};
			foreach (double num4 in array2)
			{
				num3 += num4;
				for (int j = 0; j < 12; j++)
				{
					array[j] = 0.04f;
				}
				musicTempoEstimator.Observe(num3 - 0.015, array);
				for (int k = 0; k < 12; k++)
				{
					array[k] = 0.91f;
				}
				musicTempoEstimator.Observe(num3, array);
			}
			return !musicTempoEstimator.EstimatedBpm.HasValue && Math.Abs(MusicTempoEstimator.TargetRpm(null) - 33.333) < 0.001;
		});
		Check("Music-adaptive vinyl: new target glides without angular jumps", () =>
		{
			VinylVisual vinylVisual = new VinylVisual();
			vinylVisual.SetTrack(playing: true, null, changed: false);
			vinylVisual.Tick(2.0, null);
			double rotationDegrees = vinylVisual.RotationDegrees;
			vinylVisual.TargetRotationRpm = 46.0;
			vinylVisual.Tick(0.02, null);
			double num3 = (vinylVisual.RotationDegrees - rotationDegrees + 360.0) % 360.0;
			vinylVisual.Tick(3.0, null);
			return num3 > 2.0 && num3 < 7.0 && vinylVisual.RotationSpeed > 202.0 && vinylVisual.RotationSpeed < 276.0;
		});
		Check("V3 completion: equalizer full circle stays within 350px viewport", () =>
		{
			if (VinylVisual.SpectrumTipWithGlow > 174.95)
			{
				return false;
			}
			if (VinylVisual.SpectrumTipRadius(1.0) <= VinylVisual.SpectrumTipRadius(0.0))
			{
				return false;
			}
			for (int i = 0; i < 92; i++)
			{
				(double, double) tuple = VinylVisual.SpectrumPoint(i, 1.0);
				double num3 = Math.Sqrt(tuple.Item1 * tuple.Item1 + tuple.Item2 * tuple.Item2);
				if (Math.Abs(num3 - VinylVisual.SpectrumTipRadius(1.0)) > 1E-05)
				{
					return false;
				}
				(double, double) tuple2 = VinylVisual.SpectrumPoint((i + 1) % 92, 1.0);
				double num4 = tuple.Item1 * tuple2.Item1 + tuple.Item2 * tuple2.Item2;
				double num5 = num3 * num3 * Math.Cos(Math.PI / 46.0);
				if (Math.Abs(num4 - num5) > 0.001)
				{
					return false;
				}
			}
			return true;
		});
		Check("V3 completion: saved manual and adaptive vinyl settings round-trip", () =>
		{
			AppSettings? appSettings = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings
			{
				RenderProfile = "Smooth",
				VinylBaseRpm = 41.5,
				AdaptiveVinylTempoEnabled = false,
				Hotkeys = new Dictionary<string, string> { { "PlayPause", "Ctrl+Alt+P" } },
				LyricsSpacing = 20.0
			}));
			return appSettings != null && appSettings.RenderProfile == "Smooth" && appSettings.VinylBaseRpm == 41.5 && !appSettings.AdaptiveVinylTempoEnabled && appSettings.Hotkeys["PlayPause"] == "Ctrl+Alt+P" && appSettings.LyricsSpacing == 20.0;
		});
		Check("V3 completion: manual RPM overrides without changing settings", () =>
		{
			MainWindow mainWindow = new MainWindow();
			AppSettings? appSettings = (AppSettings?)(typeof(MainWindow).GetField("_settings", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(mainWindow));
			if (appSettings == null)
			{
				return false;
			}
			appSettings.VinylBaseRpm = 43.5;
			appSettings.AdaptiveVinylTempoEnabled = false;
			double num3 = mainWindow.ComputeVinylRpm();
			appSettings.AdaptiveVinylTempoEnabled = true;
			return Math.Abs(num3 - 43.5) < 0.001 && Math.Abs(mainWindow.ComputeVinylRpm() - 43.5) < 0.001;
		});
		Check("V3 completion: lyric transitions respond to tempo without timestamp drift", () =>
		{
			double num3 = MainWindow.LineTransitionMs(600.0, 650.0, 72.0);
			double num4 = MainWindow.LineTransitionMs(600.0, 650.0, 151.0);
			double num5 = MainWindow.LineTransitionMs(600.0, 650.0, null);
			return num3 > num5 && num5 > num4 && num4 >= 55.0 && num3 <= 420.0 && num3 >= 200.0 && MainWindow.LineTransitionMs(70.0, 70.0, 180.0) == 55.0 && MainWindow.LineTransitionMs(5000.0, 5000.0, 72.0) == 320.0;
		});
		Check("V3 completion: karaoke highlight is glyph-bound and never overglows", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel)
			{
				GlowStrength = 1.0
			};
			LyricLine line = new LyricLine(TimeSpan.Zero, "Hello", new LyricWord[1]
			{
				new LyricWord(TimeSpan.Zero, TimeSpan.FromSeconds(1L), "Hello")
			});
			if (!karaokeWords.Setup(line))
			{
				return false;
			}
			karaokeWords.Update(TimeSpan.FromMilliseconds(500L));
			TextBlock textBlock = (TextBlock)wrapPanel.Children[0];
			DropShadowEffect? dropShadowEffect = textBlock.Effect as DropShadowEffect;
			return textBlock.Foreground is LinearGradientBrush && dropShadowEffect != null && dropShadowEffect.BlurRadius <= 6.0 && dropShadowEffect.Opacity <= 0.36 && karaokeWords.CurrentWordIndex == 0;
		});
		Check("V3 completion: premium slider updates manual RPM without persistence", () =>
		{
			MainWindow host = new MainWindow();
			AppSettings appSettings = new AppSettings();
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			using HotkeyManager hotkeys = new HotkeyManager(window, appSettings, (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			SettingsWindow settingsWindow = new SettingsWindow(host, appSettings, hotkeys);
			settingsWindow.NavigateTo("Design");
			Slider[] array = settingsWindow.SettingsContent.Children.OfType<Border>().SelectMany((Border card) =>
			{
				StackPanel? obj = card.Child as StackPanel;
				return ((obj != null) ? obj.Children.OfType<Slider>() : null) ?? Enumerable.Empty<Slider>();
			}).ToArray();
			Slider? slider = array.FirstOrDefault((Slider s) => s.Minimum == 24.0 && s.Maximum == 52.0);
			if (slider == null)
			{
				return false;
			}
			slider.Value = 44.0;
			return Math.Abs(appSettings.VinylBaseRpm - 44.0) < 0.01 && array.Length >= 3;
		});
		Check("V3 completion: unsigned update manifest cannot execute", () =>
		{
			MethodInfo? method = typeof(VisionUpdateService).GetMethod("VerifySignedManifest", BindingFlags.Static | BindingFlags.NonPublic);
			if (method is null)
			{
				return false;
			}
			string[] array = new string[3] { "missing-signature", "", "YWJj" };
			foreach (string s in array)
			{
				object? obj = method.Invoke(null, new object[2]
				{
					Encoding.UTF8.GetBytes("{\"Version\":\"99.0.0\"}"),
					Encoding.ASCII.GetBytes(s)
				});
				if (!(obj is bool) || (bool)obj)
				{
					return false;
				}
			}
			return true;
		});
		Check("V3 completion: updater rejects forged asset URLs", () =>
		{
			MethodInfo? method = typeof(VisionUpdateService).GetMethod("VerifiedAssetUrl", BindingFlags.Static | BindingFlags.NonPublic);
			if (method is null)
			{
				return false;
			}
			string[] array = new string[3] { "http://github.com/yousefayat732-prog/Charli-Vision/releases/download/v9/test.exe", "https://example.com/yousefayat732-prog/Charli-Vision/releases/download/v9/test.exe", "https://github.com/other/repo/releases/download/v9/test.exe" };
			foreach (string browser_download_url in array)
			{
				using JsonDocument jsonDocument3 = JsonDocument.Parse(JsonSerializer.Serialize(new
				{
					name = "test.exe",
					browser_download_url = browser_download_url
				}));
				try
				{
					method.Invoke(null, new object[2] { jsonDocument3.RootElement, "test.exe" });
					return false;
				}
				catch (TargetInvocationException ex4) when (ex4.InnerException is InvalidDataException)
				{
				}
			}
			return true;
		});
		Check("Updater: pins stable release tags and rejects unsafe or prerelease tags", () =>
		{
			if (!SignedVisionSource.StableReleaseBase("v1.7.2").EndsWith("/v1.7.2/"))
			{
				return false;
			}
			string[] array = new string[7] { "v1.7.2-beta", "v1.7.2/../", "v1.7", "1.7.2", "v01.7.2", "v1.7.2.0", "latest" };
			foreach (string tag in array)
			{
				try
				{
					SignedVisionSource.StableReleaseBase(tag);
					return false;
				}
				catch (InvalidDataException)
				{
				}
			}
			return true;
		});
		Check("Updater: stable redirect is repository-bound and API-independent", () =>
		{
			if (SignedVisionSource.StableRedirectTag(new Uri("https://github.com/yousefayat732-prog/Charli-Vision/releases/tag/v1.7.3")) != "v1.7.3")
			{
				return false;
			}
			string[] array = new string[5] { "http://github.com/yousefayat732-prog/Charli-Vision/releases/tag/v1.7.3", "https://example.com/yousefayat732-prog/Charli-Vision/releases/tag/v1.7.3", "https://github.com/other/repo/releases/tag/v1.7.3", "https://github.com/yousefayat732-prog/Charli-Vision/releases/tag/v1.7.3-beta", "https://github.com/yousefayat732-prog/Charli-Vision/releases/tag/v1.7.3?x=1" };
			foreach (string uriString in array)
			{
				try
				{
					SignedVisionSource.StableRedirectTag(new Uri(uriString));
					return false;
				}
				catch (InvalidDataException)
				{
				}
			}
			return true;
		});
		Check("Updater: signed package must belong to exact stable release", () =>
		{
			VelopackAsset a = VelopackAssetFeed.FromJson("{\"Assets\":[{\"PackageId\":\"CharliVision.Desktop\",\"Version\":\"1.7.3\",\"Type\":\"Full\",\"FileName\":\"CharliVision.Desktop-1.7.3-full.nupkg\",\"SHA1\":\"" + new string('A', 40) + "\",\"SHA256\":\"" + new string('B', 64) + "\",\"Size\":123}]}").Assets[0];
			return SignedVisionSource.BelongsToRelease(a, "v1.7.3") && !SignedVisionSource.BelongsToRelease(a, "v1.7.2");
		});
        Check("Updater: duplicate or case-ambiguous metadata is rejected", () =>
        {
            SignedVisionSource.RejectAmbiguousMetadata(Encoding.UTF8.GetBytes("{\"Assets\":[{\"Size\":1}]}"));
            foreach (string invalid in new[] {"{\"Assets\":[],\"assets\":[]}", "{\"Assets\":[{\"Size\":1,\"Size\":2}]}", "{\"Assets\":[{\"Notes\":{\"x\":1,\"X\":2}}]}"})
            {
                try { SignedVisionSource.RejectAmbiguousMetadata(Encoding.UTF8.GetBytes(invalid)); return false; }
                catch (InvalidDataException) { }
            }
            return true;
        });
        Check("Updater: exactly one matching signed full package", () =>
        {
            var a=VelopackAssetFeed.FromJson("{\"Assets\":[{\"PackageId\":\"CharliVision.Desktop\",\"Version\":\"12.5.0\",\"Type\":\"Full\",\"FileName\":\"CharliVision.Desktop-12.5.0-full.nupkg\",\"SHA256\":\""+new string('B',64)+"\",\"Size\":123}]}").Assets[0];
            if(SignedVisionSource.SelectReleaseAssets(new[]{a},"v12.5.0").Length!=1)return false;
            foreach(var invalid in new[]{Array.Empty<VelopackAsset>(),new[]{a,a}})
            {
                try { SignedVisionSource.SelectReleaseAssets(invalid,"v12.5.0");return false; }
                catch(InvalidDataException){}
            }
            return true;
        });
        Check("Updater: final cached package must match signed SHA256 and size", () =>
        {
            string path=Path.Combine(Path.GetTempPath(),"cv-package-qa-"+Guid.NewGuid().ToString("N"));
            byte[] data=Encoding.UTF8.GetBytes("synthetic signed package test");
            var asset=VelopackAssetFeed.FromJson("{\"Assets\":[{\"PackageId\":\"CharliVision.Desktop\",\"Version\":\"12.5.0\",\"Type\":\"Full\",\"FileName\":\"CharliVision.Desktop-12.5.0-full.nupkg\",\"SHA1\":\""+new string('A',40)+"\",\"SHA256\":\""+Convert.ToHexString(SHA256.HashData(data))+"\",\"Size\":"+data.Length+"}]}").Assets[0];
            try
            {
                File.WriteAllBytes(path,data);
                SignedVisionSource.VerifyPackageFileAsync(asset,path,CancellationToken.None).GetAwaiter().GetResult();
                data[0]^=1;File.WriteAllBytes(path,data);
                try{SignedVisionSource.VerifyPackageFileAsync(asset,path,CancellationToken.None).GetAwaiter().GetResult();return false;}
                catch(InvalidDataException){}
                data[0]^=1;File.WriteAllBytes(path,data[..^1]);
                try{SignedVisionSource.VerifyPackageFileAsync(asset,path,CancellationToken.None).GetAwaiter().GetResult();return false;}
                catch(InvalidDataException){}
                File.WriteAllBytes(path,data);
                using var cancelled=new CancellationTokenSource();cancelled.Cancel();
                try{SignedVisionSource.VerifyPackageFileAsync(asset,path,cancelled.Token).GetAwaiter().GetResult();return false;}
                catch(OperationCanceledException){}
                return true;
            }
            finally{File.Delete(path);}
        });
        Check("Updater: strict stable version rejects malformed targets", () =>
            !VisionUpdateService.IsNewer("12.1.0-rc.2","12.5") &&
            !VisionUpdateService.IsNewer("12.1.0-rc.2","12.5.0.1") &&
            !VisionUpdateService.IsNewer("12.1.0-rc.2","012.5.0") &&
            !VisionUpdateService.IsNewer("12.1.0-rc.2","12.5.0-rc.1") &&
            VisionUpdateService.IsNewer("12.1.0-rc.2","12.5.0"));
		Check("Updater: strict version checks and no automatic installation", () => VisionUpdateService.IsNewer("1.0.0", "1.0.1") && !VisionUpdateService.IsNewer("1.0.1", "1.0.0") && !VisionUpdateService.IsNewer("1.0.0", "invalid") && !VisionUpdateService.Shared.CanInstall);
		Check("Global hotkeys: safe configurable defaults", () => HotkeyManager.Defaults[VisionAction.PlayPause] == "Ctrl+Alt+P" && HotkeyManager.Defaults.ContainsKey(VisionAction.PositionMode) && HotkeyManager.Defaults.ContainsKey(VisionAction.CycleProfile) && !new AppSettings().GlobalHotkeysEnabled);
		Check("Keybind manager: safe defaults, conflicts and reserved keys", () =>
		{
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			AppSettings settings = new AppSettings();
			using HotkeyManager hotkeyManager = new HotkeyManager(window, settings, (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			int result2;
			if (!hotkeyManager.Enabled && hotkeyManager.RegisteredCount == 0 && hotkeyManager.Binding(VisionAction.PlayPause) == "Ctrl+Alt+P")
			{
				string? text = hotkeyManager.Validate(VisionAction.Next, "Ctrl+Alt+Left");
				if (text != null && text.Contains("vergeben"))
				{
					string? text2 = hotkeyManager.Validate(VisionAction.Next, "Win+R");
					if (text2 != null && text2.Contains("reserviert"))
					{
						string? text3 = hotkeyManager.Validate(VisionAction.Next, "Alt+Tab");
						if (text3 != null && text3.Contains("reserviert"))
						{
							result2 = ((hotkeyManager.Validate(VisionAction.Next, "F")?.Contains("Modifikatortaste") ?? false) ? 1 : 0);
							goto IL_0102;
						}
					}
				}
			}
			result2 = 0;
			goto IL_0102;
			IL_0102:
			return (byte)result2 != 0;
		});
		Check("Keybind manager: modify/unbind/reset without user config writes", () =>
		{
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			AppSettings appSettings = new AppSettings();
			using HotkeyManager hotkeyManager = new HotkeyManager(window, appSettings, (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			bool num3 = hotkeyManager.Configure(VisionAction.Mute, "Ctrl+Alt+U", out string status) && hotkeyManager.Binding(VisionAction.Mute) == "Ctrl+Alt+U" && !hotkeyManager.Configure(VisionAction.Next, "Ctrl+Alt+U", out status) && hotkeyManager.Configure(VisionAction.Mute, "", out status) && hotkeyManager.Binding(VisionAction.Mute) == "";
			hotkeyManager.Reset();
			return num3 && hotkeyManager.Binding(VisionAction.Mute) == "Ctrl+Alt+M" && !appSettings.GlobalHotkeysEnabled;
		});
		Check("Keybind safety: only configured combinations can be global", () =>
		{
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			AppSettings settings = new AppSettings();
			using HotkeyManager hotkeyManager = new HotkeyManager(window, settings, (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			return hotkeyManager.Validate(VisionAction.Next, "Ctrl+Alt+Delete") != null && hotkeyManager.Validate(VisionAction.Previous, "Ctrl+Shift+Escape") != null && hotkeyManager.Validate(VisionAction.VolumeUp, "Ctrl+Alt+F12") == null && hotkeyManager.RegisteredCount == 0;
		});
		Check("Chromatic palette: updating frozen WPF brushes is safe", () =>
		{
			MainWindow host = new MainWindow();
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			using HotkeyManager hotkeys = new HotkeyManager(window, new AppSettings(), (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			SettingsWindow settingsWindow = new SettingsWindow(host, new AppSettings(), hotkeys);
			MethodInfo? method = typeof(SettingsWindow).GetMethod("ApplyPalette", BindingFlags.Instance | BindingFlags.NonPublic);
			method?.Invoke(settingsWindow, null);
			SolidColorBrush solidColorBrush = (SolidColorBrush)settingsWindow.Resources["AccentBrush"];
			if (solidColorBrush.IsFrozen)
			{
				return false;
			}
			Color color = solidColorBrush.Color;
			method?.Invoke(settingsWindow, null);
			return ((SolidColorBrush)settingsWindow.Resources["AccentBrush"]).Color == color;
		});
		Check("Chromatic settings: hotkeys and UI preferences survive JSON roundtrip", () =>
		{
			AppSettings? appSettings = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings
			{
				AlbumColorsEnabled = false,
				GlobalHotkeysEnabled = false,
				VinylScale = 1.1,
				LyricsScale = 1.25,
				LyricsSpacing = 30.0,
				AudioSensitivity = 1.5,
				AudioSmoothing = 1.8,
				PositionLocked = true,
				LyricsGlow = 0.35,
				Hotkeys = new Dictionary<string, string> { [VisionAction.Next.ToString()] = "Ctrl+Alt+N" }
			}));
			return appSettings != null && !appSettings.GlobalHotkeysEnabled && !appSettings.AlbumColorsEnabled && appSettings.PositionLocked && Math.Abs(appSettings.VinylScale - 1.1) < 0.0001 && Math.Abs(appSettings.LyricsScale - 1.25) < 0.0001 && appSettings.Hotkeys[VisionAction.Next.ToString()] == "Ctrl+Alt+N";
		});
		Check("Infinity: album crossfade preserves active word and progress", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel)
			{
				GlowStrength = 0.78,
				SizeScale = 1.2
			};
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(2L), "Hello "),
				new LyricWord(TimeSpan.FromSeconds(2L), TimeSpan.FromSeconds(3L), "world")
			};
			if (!karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(1L), "Hello world", words)))
			{
				return false;
			}
			karaokeWords.ApplyTheme(AlbumPalette.Default);
			karaokeWords.Update(TimeSpan.FromMilliseconds(1600L));
			TextBlock textBlock = (TextBlock)wrapPanel.Children[0];
			if (!(textBlock.Foreground is LinearGradientBrush linearGradientBrush) || karaokeWords.CurrentWordIndex != 0)
			{
				return false;
			}
			double offset = linearGradientBrush.GradientStops[1].Offset;
			karaokeWords.ApplyTheme(AlbumPalette.Neutral);
			karaokeWords.Update(TimeSpan.FromMilliseconds(1750L));
			return karaokeWords.CurrentWordIndex == 0 && textBlock.Foreground == linearGradientBrush && linearGradientBrush.GradientStops[1].Offset > offset && textBlock.Effect is DropShadowEffect && ((ScaleTransform)textBlock.RenderTransform).ScaleX > 1.02 && textBlock.FontSize > 49.0;
		});
		Check("Infinity: lyrics backward seek clears old glow", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel);
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromSeconds(1L), TimeSpan.FromSeconds(2L), "First "),
				new LyricWord(TimeSpan.FromSeconds(2L), TimeSpan.FromSeconds(3L), "second")
			};
			if (!karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(1L), "First second", words)))
			{
				return false;
			}
			karaokeWords.Update(TimeSpan.FromMilliseconds(2500L));
			TextBlock textBlock = (TextBlock)wrapPanel.Children[1];
			if (textBlock.Effect == null)
			{
				return false;
			}
			karaokeWords.Update(TimeSpan.FromMilliseconds(900L));
			return textBlock.Effect == null && karaokeWords.CurrentWordIndex == -1 && ((ScaleTransform)textBlock.RenderTransform).ScaleX == 1.0;
		});
		Check("Infinity: compact glass menu matches narrow reference layout", () =>
		{
			MainWindow host = new MainWindow();
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			AppSettings settings = new AppSettings
			{
				GlobalHotkeysEnabled = false
			};
			using HotkeyManager hotkeys = new HotkeyManager(window, settings, (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			GlassMenuWindow glassMenuWindow = new GlassMenuWindow(host, settings, hotkeys, new Point(640.0, 400.0));
			typeof(GlassMenuWindow).GetMethod("Rebuild", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(glassMenuWindow, null);
			Button[] array = glassMenuWindow.MenuItems.Children.OfType<Button>().ToArray();
			Popup flyout = glassMenuWindow.Flyout;
			return glassMenuWindow.Width >= 360.0 && glassMenuWindow.Width <= 450.0 && glassMenuWindow.Height <= 800.0 && array.Length >= 17 && flyout.Placement == PlacementMode.Custom && glassMenuWindow.MenuItems.Children.Count >= 23;
		});
		Check("Infinity: word progress follows monotonic clock without extra wait", () =>
		{
			WrapPanel wrapPanel = new WrapPanel();
			KaraokeWords karaokeWords = new KaraokeWords(wrapPanel)
			{
				GlowStrength = 0.8
			};
			LyricWord[] words = new LyricWord[2]
			{
				new LyricWord(TimeSpan.FromMilliseconds(1000L), TimeSpan.FromMilliseconds(1800L), "Sing "),
				new LyricWord(TimeSpan.FromMilliseconds(1800L), TimeSpan.FromMilliseconds(2600L), "along")
			};
			if (!karaokeWords.Setup(new LyricLine(TimeSpan.FromSeconds(1L), "Sing along", words)))
			{
				return false;
			}
			karaokeWords.ApplyTheme(AlbumPalette.Default);
			PrecisionPlaybackClock precisionPlaybackClock = new PrecisionPlaybackClock();
			long num3 = PrecisionPlaybackClock.Stamp();
			DateTimeOffset utcNow = DateTimeOffset.UtcNow;
			precisionPlaybackClock.Update(new PlaybackClock(TimeSpan.FromMilliseconds(1100L), TimeSpan.FromMinutes(3L), utcNow, Playing: true, Valid: true), 1.0, num3, utcNow, newTrack: true);
			karaokeWords.Update((precisionPlaybackClock.Estimated(num3) ?? throw new InvalidOperationException("Missing clock sample")));
			TextBlock textBlock = (TextBlock)wrapPanel.Children[0];
			double offset = ((LinearGradientBrush)textBlock.Foreground).GradientStops[1].Offset;
			karaokeWords.Update((precisionPlaybackClock.Estimated(num3 + Stopwatch.Frequency / 4) ?? throw new InvalidOperationException("Missing clock sample")));
			return karaokeWords.CurrentWordIndex == 0 && ((LinearGradientBrush)textBlock.Foreground).GradientStops[1].Offset > offset && textBlock.Effect is DropShadowEffect;
		});
		Check("Repair: legacy settings enable safe plain-lyrics fallback", () =>
		{
			AppSettings appSettings = new AppSettings
			{
				PlainLyricsReader = false,
				LyricsDisplayVersion = 0
			};
			AppSettings? appSettings2 = (AppSettings?)(typeof(SettingsStore).GetMethod("Normalize", BindingFlags.Static | BindingFlags.NonPublic)?.Invoke(null, new object[1] { appSettings }));
			return appSettings2 != null && appSettings2.PlainLyricsReader && appSettings2.LyricsDisplayVersion == 1 && appSettings2.VinylCenterTransparent;
		});
		Check("Repair: center is true alpha, with optional dark center", () =>
		{
			byte b = RenderCenterAlpha(transparentMode: true);
			byte b2 = RenderCenterAlpha(transparentMode: false);
			if (b != 0 || b2 == 0)
			{
				throw new InvalidOperationException($"Center alpha: transparent={b}, dark={b2}");
			}
			return true;
		});
		Check("Repair: glass pane clips the wallpaper to rounded corners", () =>
		{
			MainWindow host = new MainWindow();
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			using HotkeyManager hotkeys = new HotkeyManager(window, new AppSettings(), (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			GlassMenuWindow glassMenuWindow = new GlassMenuWindow(host, new AppSettings(), hotkeys, new Point(300.0, 300.0));
			glassMenuWindow.UpdateCornerClip(new Size(386.0, 768.0));
			return glassMenuWindow.GlassContentGrid.Clip is RectangleGeometry { RadiusX: >=26.0 } rectangleGeometry && rectangleGeometry.RadiusY >= 26.0;
		});
		Check("Repair: packaged Windows icon has seven PNG alpha sizes", () =>
		{
			StreamResourceInfo resourceStream = Application.GetResourceStream(new Uri("pack://application:,,,/CharliVision.ico"));
			if (resourceStream == null)
			{
				return false;
			}
			using (resourceStream.Stream)
			{
				using BinaryReader binaryReader = new BinaryReader(resourceStream.Stream);
				return binaryReader.ReadUInt16() == 0 && binaryReader.ReadUInt16() == 1 && binaryReader.ReadUInt16() == 7;
			}
		});
		Check("Repair: plain lyrics display visibly without timestamps", () =>
		{
			MainWindow mainWindow = new MainWindow();
			AppSettings? appSettings = (AppSettings?)(typeof(MainWindow).GetField("_settings", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(mainWindow));
			if (appSettings == null)
			{
				return false;
			}
			appSettings.PlainLyricsReader = true;
			typeof(MainWindow).GetField("_plainLyrics", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(mainWindow, "A sample line\nAnother sample line");
			typeof(MainWindow).GetMethod("ShowPlainLyrics", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(mainWindow, null);
			return mainWindow.TitleRegion.Visibility == Visibility.Visible && mainWindow.PlainLyricsReader.Visibility == Visibility.Visible && mainWindow.PlainLyricsText.Text.Contains("A sample line") && mainWindow.SynchronizedActiveText == "";
		});
#if !CHARLI_DISTRIBUTION
        Check("QA display: explicit ID does not fall back, secondary role resolves uniquely", () =>
        {
            var screens=new[]{(@"\\.\DISPLAY1",false),(@"\\.\DISPLAY2",true)};
            var swapped=new[]{(@"\\.\DISPLAY1",true),(@"\\.\DISPLAY2",false)};
            var ambiguous=new[]{(@"\\.\DISPLAY1",false),(@"\\.\DISPLAY2",true),(@"\\.\DISPLAY3",false)};
            return OmegaSecondaryDisplayQa.SelectDevice("2",screens)==null
                && OmegaSecondaryDisplayQa.SelectDevice("secondary",screens)==@"\\.\DISPLAY1"
                && OmegaSecondaryDisplayQa.SelectDevice("secondary",swapped)==@"\\.\DISPLAY2"
                && OmegaSecondaryDisplayQa.SelectDevice("1",screens)==@"\\.\DISPLAY1"
                && OmegaSecondaryDisplayQa.SelectDevice("secondary",ambiguous)==null
                && OmegaSecondaryDisplayQa.SelectDevice("bogus",screens)==null;
        });
#endif
		Check("Repair: closing the glass menu twice is safe", () =>
		{
			MainWindow host = new MainWindow();
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			using HotkeyManager hotkeys = new HotkeyManager(window, new AppSettings(), (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			GlassMenuWindow glassMenuWindow = new GlassMenuWindow(host, new AppSettings(), hotkeys, new Point(350.0, 400.0));
#if !CHARLI_DISTRIBUTION
            OmegaSecondaryDisplayQa.Show(glassMenuWindow);
#else
			glassMenuWindow.Show();
#endif
			MethodInfo? method = typeof(GlassMenuWindow).GetMethod("RequestClose", BindingFlags.Instance | BindingFlags.NonPublic);
			method?.Invoke(glassMenuWindow, null);
			method?.Invoke(glassMenuWindow, null);
			return !glassMenuWindow.IsVisible;
		});
		Check("AutoSync: worker JSON produces real word-based renderer cues", () =>
		{
			IReadOnlyList<LyricLine> readOnlyList3 = WordLyricsParser.ParseLyricsfile(LocalAlignmentService.Parse("{\n              \"engine\":\"whisperx-forced-alignment\",\n              \"language\":\"en\",\"duration_ms\":4000,\"coverage\":1,\n              \"matched_words\":2,\"source_word_count\":2,\n              \"uncertain_lines\":[],\"lines\":[{\n                \"text\":\"Hello world\",\"start_ms\":1000,\"words\":[\n                {\"text\":\"Hello \",\"start_ms\":1000,\"end_ms\":1600,\"score\":0.9},\n                {\"text\":\"world\",\"start_ms\":1600,\"end_ms\":2400,\"score\":0.9}]\n              }]}", "test.wav", "own.txt").ToLyricsfile());
			if (readOnlyList3.Count == 1)
			{
				IReadOnlyList<LyricWord>? words = readOnlyList3[0].Words;
				if (words != null && words.Count == 2)
				{
					KaraokeWords karaokeWords = new KaraokeWords(new WrapPanel())
					{
						GlowStrength = 0.65
					};
					if (!karaokeWords.Setup(readOnlyList3[0]))
					{
						return false;
					}
					karaokeWords.Update(TimeSpan.FromMilliseconds(1250L));
					return karaokeWords.CurrentWordIndex == 0;
				}
			}
			return false;
		});
		Check("AutoSync: local draft metadata and imported word timings remain unverified", () =>
		{
			string text = Path.Combine(Path.GetTempPath(), "CVAutoSyncTest_" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(text);
			try
			{
				LyricsLibrary lyricsLibrary = new LyricsLibrary(text);
				string key = LyricsService.SongKey("Owned Demo", "Test Artist", "Local", TimeSpan.FromSeconds(4L));
				LocalAlignmentService.Preview preview = new LocalAlignmentService.Preview("own.wav", "own.txt", "en", 4000L, 1.0, 2, 2, Array.Empty<int>(), new LocalAlignmentService.Line[1]
				{
					new LocalAlignmentService.Line("Hello world", 1000L, new LocalAlignmentService.Word[2]
					{
						new LocalAlignmentService.Word("Hello ", 1000L, 1600L, 0.91),
						new LocalAlignmentService.Word("world", 1600L, 2300L, 0.89)
					})
				});
				string draft = preview.ToLyricsfile();
				if (!draft.Contains("Local AI alignment - requires review", StringComparison.Ordinal) || !preview.ToEnhancedLrc().Contains("unverified local AI draft", StringComparison.Ordinal)) return false;
				lyricsLibrary.ImportWords(key, draft);
				using LyricsService lyricsService = new LyricsService(null, lyricsLibrary);
				LyricResult result2 = lyricsService.GetAsync("Owned Demo", "Test Artist", "Local", TimeSpan.FromSeconds(4L), CancellationToken.None).GetAwaiter().GetResult();
				int result3;
				if (result2.Quality == "Word" && result2.Lines.Count == 1 && result2.Status.Contains("nicht unabhängig verifiziert", StringComparison.Ordinal))
				{
					IReadOnlyList<LyricWord>? words = result2.Lines[0].Words;
					result3 = ((words != null && words.Count == 2) ? 1 : 0);
				}
				else
				{
					result3 = 0;
				}
				return (byte)result3 != 0;
			}
			finally
			{
				try
				{
					Directory.Delete(text, recursive: true);
				}
				catch
				{
				}
			}
		});
        Check("AutoSync: actual forced-alignment editor opens unverified without auto-import", () =>
        {
            if (Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA") != "1") return false;
            var host = new MainWindow();
            var track = new TrackState("Draft QA " + Guid.NewGuid().ToString("N"), "QA artist", "QA album", true, null, TimeSpan.FromSeconds(4));
            string key = LyricsService.SongKey(track.Title, track.Artist, track.Album, track.Duration);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(MainWindow);
            type.GetField("_songKey", flags)!.SetValue(host, key);
            type.GetField("_lastTrack", flags)!.SetValue(host, track);
            var library = ((LyricsService)type.GetField("_lyricsService", flags)!.GetValue(host)!).Library;
            var preview = new LocalAlignmentService.Preview("own.wav", "own.txt", "en", 4000, 0.5, 1, 2, new[]{2},
                new[]{new LocalAlignmentService.Line("Hello", 1000, new[]{new LocalAlignmentService.Word("Hello",1000,1500,0.9)}),
                      new LocalAlignmentService.Line("world", 2000, Array.Empty<LocalAlignmentService.Word>())});
            LyricsEditorWindow? editor = null;
            try
            {
                if (!host.ReviewGenesisLyrics(key, preview, null)) return false;
                editor = (LyricsEditorWindow?)type.GetField("_lyricsEditor", flags)!.GetValue(host);
                return editor != null && editor.IsVisible && editor.Title.Contains("Entwurf", StringComparison.Ordinal) &&
                    !library.HasImport(key) && !host.ReviewGenesisLyrics(key, preview, null);
            }
            finally
            {
                editor?.Close();
                LyricsEditorFiles.ClearDraft(SettingsStore.DirectoryPath, key);
            }
        });
		Check("AutoSync: rejects nonexistent or invented word timings", () =>
		{
			try
			{
				LocalAlignmentService.Parse("{\"language\":\"en\",\"duration_ms\":4000,\n              \"coverage\":1,\"matched_words\":1,\"source_word_count\":1,\n              \"uncertain_lines\":[],\"lines\":[{\n                \"text\":\"Hello\",\"start_ms\":1000,\"words\":[\n                 {\"text\":\"Hello\",\"start_ms\":3500,\n                  \"end_ms\":4500,\"score\":0.9}]}]}", "test.wav", "own.txt");
				return false;
			}
			catch (InvalidDataException)
			{
				return true;
			}
		});
        Check("AutoSync: CTC rejects overlap, false coverage, missing confidence and count mismatch", () =>
        {
            const string valid = """
            {"engine":"torchaudio-ctc-forced-alignment","language":"en","duration_ms":4000,
            "coverage":1,"asr_text_consistency":0.9,"matched_words":2,"source_word_count":2,
            "uncertain_lines":[],"lines":[{"text":"Hello world","start_ms":1000,"words":[
            {"text":"Hello ","start_ms":1000,"end_ms":1600,"score":0.9},
            {"text":"world","start_ms":1600,"end_ms":2400,"score":0.9}]}]}
            """;
            if (!LocalAlignmentService.Parse(valid,"test.wav","own.txt").HasWordTiming) return false;
            foreach (string invalid in new[]{
                valid.Replace("\"start_ms\":1600","\"start_ms\":1500"),
                valid.Replace("\"coverage\":1","\"coverage\":0.5"),
                valid.Replace("\"asr_text_consistency\":0.9,",""),
                valid.Replace("\"matched_words\":2,\"source_word_count\":2","\"matched_words\":1,\"source_word_count\":1"),
                valid.Replace("\"end_ms\":2400","\"end_ms\":1600"),
                valid.Replace("\"score\":0.9","\"score\":0.1")})
            {
                try { LocalAlignmentService.Parse(invalid,"test.wav","own.txt"); return false; }
                catch (InvalidDataException) {}
            }
            return true;
        });
		Check("AutoSync: actual settings page offers local opt-in workflow", () =>
		{
			MainWindow host = new MainWindow();
			Window window = new Window();
			new WindowInteropHelper(window).EnsureHandle();
			using HotkeyManager hotkeys = new HotkeyManager(window, new AppSettings(), (VisionAction _) =>
			{
			}, (AppSettings _) =>
			{
			});
			SettingsWindow settingsWindow = new SettingsWindow(host, new AppSettings(), hotkeys);
			settingsWindow.NavigateTo("Lyrics");
			string[] source = (from t in settingsWindow.SettingsContent.Children.OfType<Border>().SelectMany((Border b) =>
				{
					StackPanel? obj = b.Child as StackPanel;
					return ((obj != null) ? obj.Children.OfType<TextBlock>() : null) ?? Enumerable.Empty<TextBlock>();
				})
				select t.Text).ToArray();
			return source.Any((string s) => s.Contains("LOKALE KI-WORTSYNCHRONISATION")) && source.Any((string s) => s.Contains("Eigene Audiodateien") || s.Contains("ausgewählte eigene Audiodateien"));
		});
		try
		{
			LyricsService lyrics = new LyricsService();
			try
			{
				CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14L));
				try
				{
					LyricResult result = Task.Run(() => lyrics.GetAsync("I Want to Live", "Borislav Slavov", "Baldur's Gate 3 (Original Game Soundtrack)", TimeSpan.FromSeconds(233L), timeout.Token)).GetAwaiter().GetResult();
					report.Add("LIVE LRCLIB: " + (result.Synchronized ? ("PASS (synced cues=" + result.Lines.Count + ")") : ("NOT VERIFIED (" + result.Status + ")")));
				}
				finally
				{
					if (timeout != null)
					{
						((IDisposable)timeout).Dispose();
					}
				}
			}
			finally
			{
				if (lyrics != null)
				{
					((IDisposable)lyrics).Dispose();
				}
			}
		}
		catch (Exception ex)
		{
			report.Add("LIVE LRCLIB: NOT VERIFIED (" + ex.GetType().Name + ")");
		}
		try
		{
			using HttpClient httpClient = new HttpClient
			{
				Timeout = TimeSpan.FromSeconds(12L)
			};
			httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("CharliVision/1.1");
			using JsonDocument jsonDocument = JsonDocument.Parse(httpClient.GetStringAsync("https://lrclib.net/api/get/8168177").GetAwaiter().GetResult());
			IReadOnlyList<LyricLine> readOnlyList = WordLyricsParser.ParseLyricsfile(jsonDocument.RootElement.GetProperty("lyricsfile").GetString() ?? "");
			int num = readOnlyList.Sum((LyricLine line) => line.Words?.Count ?? 0);
			report.Add((num > 0) ? $"LIVE WORD-SYNC: PASS (lines={readOnlyList.Count}, timed segments={num})" : "LIVE WORD-SYNC: NOT VERIFIED (source contains no validated word segments)");
		}
		catch (Exception ex2)
		{
			report.Add("LIVE WORD-SYNC: NOT VERIFIED (" + ex2.GetType().Name + ")");
		}
		try
		{
			using HttpClient httpClient2 = new HttpClient
			{
				Timeout = TimeSpan.FromSeconds(10L)
			};
			httpClient2.DefaultRequestHeaders.UserAgent.ParseAdd("CharliVision/1.5");
			string requestUri = "https://api.betterlyrics.org/getLyrics?s=E85&a=Don%20Toliver&al=OCTANE&d=154";
			using HttpResponseMessage httpResponseMessage = httpClient2.GetAsync(requestUri).GetAwaiter().GetResult();
			if (httpResponseMessage.IsSuccessStatusCode)
			{
				using JsonDocument jsonDocument2 = JsonDocument.Parse(httpResponseMessage.Content.ReadAsStringAsync().GetAwaiter().GetResult());
				IReadOnlyList<LyricLine> readOnlyList2 = BetterLyricsTtml.Parse(jsonDocument2.RootElement.GetProperty("ttml").GetString() ?? "", TimeSpan.FromSeconds(154L));
				int num2 = readOnlyList2.Sum((LyricLine x) => x.Words?.Count ?? 0);
				report.Add((num2 > 0) ? ("LIVE YOUTUBE-MUSIC-CACHE: PASS (lines=" + readOnlyList2.Count + ", timed words=" + num2 + ")") : "LIVE YOUTUBE-MUSIC-CACHE: NOT VERIFIED (no valid timecodes)");
			}
			else
			{
				report.Add("LIVE YOUTUBE-MUSIC-CACHE: NOT VERIFIED (HTTP " + (int)httpResponseMessage.StatusCode + ")");
			}
		}
		catch (Exception ex3)
		{
			report.Add("LIVE YOUTUBE-MUSIC-CACHE: NOT VERIFIED (" + ex3.GetType().Name + ")");
		}
		report.Add("Pure tests failed=" + failed);
		try
		{
			Directory.CreateDirectory(SettingsStore.DirectoryPath);
			File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "self-test.txt"), report);
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
		return failed == 0;
		void Check(string name, Func<bool> test)
		{
			try
			{
				bool flag = test();
				report.Add((flag ? "PASS: " : "FAIL: ") + name);
				if (!flag)
				{
					failed++;
				}
			}
			catch (Exception ex4)
			{
				failed++;
				report.Add("FAIL: " + name + " (" + ex4.GetType().Name + ": " + ex4.Message + ")");
			}
		}
		static byte RenderCenterAlpha(bool transparentMode)
		{
			VinylVisual vinylVisual = new VinylVisual
			{
				Width = 350.0,
				Height = 350.0,
				CenterTransparent = transparentMode
			};
			vinylVisual.Measure(new Size(350.0, 350.0));
			vinylVisual.Arrange(new Rect(0.0, 0.0, 350.0, 350.0));
			RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(350, 350, 96.0, 96.0, PixelFormats.Pbgra32);
			renderTargetBitmap.Render(vinylVisual);
			byte[] array = new byte[490000];
			renderTargetBitmap.CopyPixels(array, 1400, 0);
			return array[245703];
		}
	}

	private static BitmapSource Sample(byte r, byte g, byte b)
	{
		byte[] array = new byte[4096];
		for (int i = 0; i < array.Length; i += 4)
		{
			array[i] = b;
			array[i + 1] = g;
			array[i + 2] = r;
			array[i + 3] = byte.MaxValue;
		}
		BitmapSource bitmapSource = BitmapSource.Create(32, 32, 96.0, 96.0, PixelFormats.Bgra32, null, array, 128);
		bitmapSource.Freeze();
		return bitmapSource;
	}
}
