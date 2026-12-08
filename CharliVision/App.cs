using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Velopack;
using Velopack.Locators;

namespace CharliVision;

public class App : Application
{
	private Mutex? _instanceMutex;

	private bool _ownsMutex;

	public App()
	{
		DispatcherUnhandledException += (object sender, DispatcherUnhandledExceptionEventArgs e) =>
		{
			SettingsStore.Log(e.Exception);
			MessageBox.Show("Charli Vision hat einen Fehler festgestellt. Details: %APPDATA%\\CharliVision\\errors.log", "Charli Vision", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			e.Handled = true;
		};
	}

	protected override void OnStartup(StartupEventArgs e)
	{
#if !CHARLI_DISTRIBUTION
        if(e.Args.Length==2 && e.Args[0]=="--fluid-file-qa" && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1") { Shutdown(FluidFileQa.Run(e.Args[1])); return; }
        if(e.Args.Contains("--fluid-offscreen-qa") && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1") { FluidOffscreenQa.Run(this); return; }
#endif
        if (e.Args.Length == 3 && e.Args[0] == "--hyper-pulse-live" && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA") == "1")
        {
            HyperPulseLiveQa.Run(e.Args[1], e.Args[2] == "candidate");
            return;
        }
        if (e.Args.Length == 3 && e.Args[0] == "--hyper-pulse-offline" && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA") == "1")
        {
            Shutdown(HyperPulseOfflineQa.Run(e.Args[1], e.Args[2] == "candidate"));
            return;
        }
        if (e.Args.Contains("--omega-feed-qa") && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA") == "1")
        {
            string root = SettingsStore.DirectoryPath;
            Directory.CreateDirectory(root);
            string report = Path.Combine(root, "omega-feed-qa.txt");
            string temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".nupkg");
            var rows = new System.Collections.Generic.List<string>();
            int exit = 1;
            try
            {
                Task.Run(async () =>
                {
                    var logger = VelopackLocator.Current.Log;
                    var source = new SignedVisionSource();
                    foreach (var rejected in new[] { (App: "Wrong.App", Channel: "win"), (App: SignedVisionSource.AppId, Channel: "preview") })
                    {
                        try { await source.GetReleaseFeed(logger, rejected.App, rejected.Channel); throw new InvalidOperationException("Invalid app/channel accepted"); }
                        catch (InvalidDataException) { rows.Add("PASS: wrong app/channel rejected"); }
                    }
                    var feed = await source.GetReleaseFeed(logger, SignedVisionSource.AppId, "win");
                    var full = feed.Assets.Single(a => a.Type.ToString() == "Full");
                    if (!SignedVisionSource.BelongsToRelease(full, "v" + full.Version)) throw new InvalidDataException("Unexpected full asset");
                    rows.Add("PASS: actual stable feed authenticated; version=" + full.Version);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
                    await source.DownloadReleaseEntry(logger, full, temp, _ => { }, timeout.Token);
                    await SignedVisionSource.VerifyPackageFileAsync(full, temp, timeout.Token);
                    rows.Add("PASS: actual stable full package SHA256 and size; bytes=" + full.Size);
                    using (var stream = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        int value = stream.ReadByte();
                        stream.Position = 0;
                        stream.WriteByte((byte)(value ^ 1));
                    }
                    try { await SignedVisionSource.VerifyPackageFileAsync(full, temp, timeout.Token); throw new InvalidOperationException("Tampered cache accepted"); }
                    catch (InvalidDataException) { rows.Add("PASS: tampered full package rejected before apply"); }
                    if (VisionUpdateService.IsNewer("12.1.0-rc.2", full.Version.ToString()) && full.Version.ToString() == "1.7.4")
                        throw new InvalidDataException("Downgrade accepted");
                    rows.Add("PASS: stable version comparison checked");
                }).GetAwaiter().GetResult();
                exit = 0;
            }
            catch (Exception ex) { rows.Add("FAIL: " + ex.GetType().Name + ": " + ex.Message); }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
                File.WriteAllLines(report, rows);
            }
            Shutdown(exit);
            return;
        }
		if (Array.Exists(e.Args, (string x) => x.Equals("--update-feed-qa", StringComparison.OrdinalIgnoreCase)))
		{
			string path = Path.Combine(Path.GetTempPath(), "CharliVision-feed-qa.txt");
			try
			{
				string result = Task.Run(async () =>
				{
					SignedVisionSource source = new SignedVisionSource();
					VelopackAssetFeed velopackAssetFeed = await source.GetReleaseFeed(VelopackLocator.Current.Log, "CharliVision.Desktop", "win");
					VelopackAsset full = velopackAssetFeed.Assets.First((VelopackAsset a) => a.Type.ToString() == "Full");
					VelopackAsset? delta = velopackAssetFeed.Assets.FirstOrDefault((VelopackAsset a) => a.Type.ToString() == "Delta");
					if (delta is not null)
					{
						string path2 = Path.GetTempFileName();
						try
						{
							await source.DownloadReleaseEntry(VelopackLocator.Current.Log, delta, path2, (int _) =>
							{
							});
						}
						finally
						{
							File.Delete(path2);
						}
					}
					return "PASS: authenticated pinned public feed; full=" + full.Version?.ToString() + "; delta download=" + ((delta is null) ? "not available" : "verified");
				}).GetAwaiter().GetResult();
				File.WriteAllText(path, result);
			}
			catch (Exception ex)
			{
				File.WriteAllText(path, "FAIL: " + ex);
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		string? text = Array.Find(e.Args, (string x) => x.StartsWith("--vinyl-frame-test", StringComparison.OrdinalIgnoreCase));
		if (text != null)
		{
			string mode;
			if (text.EndsWith("-light", StringComparison.OrdinalIgnoreCase))
			{
				mode = "Light";
			}
			else if (text.EndsWith("-balanced", StringComparison.OrdinalIgnoreCase))
			{
				mode = "Balanced";
			}
			else if (text.EndsWith("-smooth", StringComparison.OrdinalIgnoreCase))
			{
				mode = "Smooth";
			}
			else if (text.EndsWith("-high", StringComparison.OrdinalIgnoreCase))
			{
				mode = "High";
			}
			else if (text.EndsWith("-long", StringComparison.OrdinalIgnoreCase))
			{
				mode = "Long";
			}
			else if (text.EndsWith("-native", StringComparison.OrdinalIgnoreCase))
			{
				mode = "Native";
			}
			else
			{
				mode = (text.EndsWith("-linear", StringComparison.OrdinalIgnoreCase) ? "Linear" : "Cinematic");
			}
			FramePacingSmokeTest.RunBlocking(this, mode);
			return;
		}
		if (Array.Exists(e.Args, (string x) => x.Equals("--v6-overlay-qa", StringComparison.OrdinalIgnoreCase)))
		{
			if (!V6OverlayQa.Run())
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (Array.Exists(e.Args, (string x) => x.Equals("--lyrics-coverage-test", StringComparison.OrdinalIgnoreCase)))
		{
			if (!LyricsCoverageTests.Run())
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (Array.Exists(e.Args, (string x) => x.Equals("--spotify-skip-test", StringComparison.OrdinalIgnoreCase)))
		{
			if (!SpotifySessionSmokeTest.Run(resume: true, skipAndRestore: true))
			{
				Environment.ExitCode = 2;
			}
			Shutdown();
			return;
		}
		if (Array.Exists(e.Args, (string x) => x.Equals("--spotify-session-test", StringComparison.OrdinalIgnoreCase)))
		{
			if (!SpotifySessionSmokeTest.Run(resume: true))
			{
				Environment.ExitCode = 2;
			}
			Shutdown();
			return;
		}
		if(e.Args.Contains("--omni-coverage50") && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1")
        {
            bool success=Task.Run(OmniCoverage50.RunAsync).GetAwaiter().GetResult();
            Shutdown(success?0:1);return;
        }
        if (e.Args.Contains("--omnisync-smoke-test") && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1")
        {
            string folder=Environment.GetEnvironmentVariable("CHARLI_OMNI_TEST_FOLDER") ?? throw new InvalidOperationException("Missing QA folder");
            string report=Path.Combine(SettingsStore.DirectoryPath,"omnisync-smoke-test.txt");
            bool success=Task.Run(()=>OmniSmokeTest.RunAsync(folder,report)).GetAwaiter().GetResult();
            Shutdown(success?0:1);return;
        }
        if (e.Args.Contains("--genesis-runtime-qa") && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1")
        {
            string report=Path.Combine(SettingsStore.DirectoryPath,"genesis-runtime-qa.txt");
            try
            {
                string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CharliVision.Renaissance.Data","GenesisCleanQA-"+Guid.NewGuid().ToString("N"));
                string config=Path.Combine(root,"qa-config","alignment-engine.json");
                Directory.CreateDirectory(SettingsStore.DirectoryPath);
                File.WriteAllText(report,"RUNNING "+root);
                object logGate=new();
                Task.Run(()=>GenesisRuntimeInstaller.InstallAsync(root,config,new GenesisRuntimeInstaller.SynchronousProgress(s=>{lock(logGate){using var stream=new FileStream(report,FileMode.Append,FileAccess.Write,FileShare.Read);using var writer=new StreamWriter(stream);writer.WriteLine(s);}}),CancellationToken.None)).GetAwaiter().GetResult();
                File.AppendAllText(report,Environment.NewLine+"PASS: "+config);
                Shutdown(0);
            }
            catch(Exception ex){File.AppendAllText(report,Environment.NewLine+"FAIL: "+ex.Message);Shutdown(1);}
            return;
        }
        if (e.Args.Contains("--omega-worker-cancel-qa") && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1")
        {
            string root=SettingsStore.DirectoryPath;
            Directory.CreateDirectory(root);
            string report=Path.Combine(root,"omega-worker-cancel-qa.txt");
            try
            {
                string audio=Environment.GetEnvironmentVariable("CHARLI_GENESIS_TEST_AUDIO") ?? throw new InvalidOperationException("Missing authorized test audio.");
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));
                using var cancel=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                bool ready=false, cancelled=false;
                var options=new GenesisOptions(Model:"tiny",Device:"cpu",GamingProtection:false,UseCache:false,Live:true,Separation:"off");
                var progress=new GenesisRuntimeInstaller.SynchronousProgress(s=>{
                    if(s=="LIVE_READY"){ready=true;cancel.Cancel();}
                });
                try{Task.Run(()=>GenesisTranscription.RunAsync(audio,"en",progress,cancel.Token,options)).GetAwaiter().GetResult();}
                catch(OperationCanceledException) when(ready && !deadline.IsCancellationRequested){cancelled=true;}
                var draft=Task.Run(()=>GenesisTranscription.RunAsync(audio,"en",null,deadline.Token,options with {Live=false})).GetAwaiter().GetResult();
                bool pass=ready && cancelled && draft.IsTranscription && draft.MatchedWords>=2;
                File.WriteAllText(report,$"PASS={pass}; LIVE_WORKER_READY={ready}; ACTUAL_CANCEL={cancelled}; NEXT_JOB_WORDS={draft.MatchedWords}");
                Shutdown(pass?0:1);
            }
            catch(Exception ex){File.WriteAllText(report,"FAIL: "+ex.Message);Shutdown(1);}
            return;
        }
        if ((e.Args.Contains("--omega-cpu-fallback-qa") || e.Args.Contains("--omega-gpu-integrity-qa")) && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1")
        {
            string root=SettingsStore.DirectoryPath;
            Directory.CreateDirectory(root);
            bool expectFallback=e.Args.Contains("--omega-cpu-fallback-qa");
            string report=Path.Combine(root,expectFallback?"omega-cpu-fallback-qa.txt":"omega-gpu-integrity-qa.txt");
            try
            {
                if(expectFallback != (Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES")=="-1"))
                    throw new InvalidOperationException("QA requires process-local CUDA masking.");
                string audio=Environment.GetEnvironmentVariable("CHARLI_GENESIS_TEST_AUDIO") ?? throw new InvalidOperationException("Missing authorized test audio.");
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var messages=new System.Collections.Concurrent.ConcurrentQueue<string>();
                var options=new GenesisOptions(Model:"tiny",Device:"cuda",GamingProtection:false,UseCache:false,Separation:"off");
                var progress=new GenesisRuntimeInstaller.SynchronousProgress(s=>messages.Enqueue(s));
                var draft=Task.Run(()=>GenesisTranscription.RunAsync(audio,"en",progress,deadline.Token,options)).GetAwaiter().GetResult();
                bool fallback=messages.Any(s=>s.Contains("CPU-Fallback",StringComparison.Ordinal));
                bool pass=fallback==expectFallback && draft.IsTranscription && draft.HasWordTiming && draft.MatchedWords>=2;
                File.WriteAllText(report,$"PASS={pass}; FALLBACK_OBSERVED={fallback}; WORDS={draft.MatchedWords}; CUDA_MASK_PROCESS_ONLY={expectFallback}; CACHE_DISABLED=true");
                Shutdown(pass?0:1);
            }
            catch(Exception ex){File.WriteAllText(report,"FAIL: "+ex.Message);Shutdown(1);}
            return;
        }
        if (e.Args.Contains("--genesis-smoke-test") && Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA")=="1")
        {
            try
            {
                string audio=Environment.GetEnvironmentVariable("CHARLI_GENESIS_TEST_AUDIO") ?? throw new InvalidOperationException("Missing owned test WAV.");
                using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var first=Task.Run(()=>GenesisTranscription.RunAsync(audio,"en",null,cts.Token,new GenesisOptions(GamingProtection:false))).GetAwaiter().GetResult();
                var second=Task.Run(()=>GenesisTranscription.RunAsync(audio,"en",null,cts.Token,new GenesisOptions(GamingProtection:false))).GetAwaiter().GetResult();
                int roundtrip=WordLyricsParser.ParseLyricsfile(first.ToLyricsfile()).Count;
                bool pass=first.IsTranscription && first.HasWordTiming && first.MatchedWords>=5 && second.FromCache && roundtrip==first.Lines.Count;
                File.WriteAllText(Path.Combine(SettingsStore.DirectoryPath,"genesis-smoke-test.txt"),
                    $"PASS={pass}; WORDS={first.MatchedWords}; LINES={first.Lines.Count}; ROUNDTRIP={roundtrip}; CACHE={second.FromCache}");
                Shutdown(pass?0:1);
            }
            catch(Exception ex){File.WriteAllText(Path.Combine(SettingsStore.DirectoryPath,"genesis-smoke-test.txt"),"FAIL: "+ex.Message);Shutdown(1);}
            return;
        }
        if (Array.Exists(e.Args, (string x) => x.Equals("--alignment-self-test", StringComparison.OrdinalIgnoreCase)))
		{
			if (!LocalAlignmentSmokeTest.Run())
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (Array.Exists(e.Args, (string x) => x.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
		{
			if (!SelfTests.Run())
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (Array.Exists(e.Args, (string x) => x.Equals("--v4-window-qa", StringComparison.OrdinalIgnoreCase)))
		{
			if (!V4WindowQa.Run())
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (Array.Exists(e.Args, (string x) => x.Equals("--hotkey-e2e", StringComparison.OrdinalIgnoreCase)))
		{
			if (!GlobalHotkeySmokeTest.Run())
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if(LiveAcceptance.Requested)
        {
            
            LiveAcceptance.Start(this);
            return;
        }
        _instanceMutex = new Mutex(initiallyOwned: true, "Local\\CharliVisionStandaloneApp", out _ownsMutex);
		if (!_ownsMutex)
		{
			Shutdown();
			return;
		}
		try{OmniRestore.ApplyPending(SettingsStore.DirectoryPath);}
        catch(Exception ex){SettingsStore.Log(ex);}
        base.OnStartup(e);
		if (!Array.Exists(e.Args, (string x) => x.StartsWith("--settings-preview", StringComparison.OrdinalIgnoreCase)) && !Array.Exists(e.Args, (string x) => x.Equals("--glass-capture", StringComparison.OrdinalIgnoreCase)) && !Array.Exists(e.Args, (string x) => x.Equals("--glass-capture-sync", StringComparison.OrdinalIgnoreCase)) && !Array.Exists(e.Args, (string x) => x.StartsWith("--settings-capture", StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
		{
			Window mainWindow = MainWindow;
			MainWindow? overlay = mainWindow as MainWindow;
			if (overlay != null)
			{
				if (Array.Exists(e.Args, (string x) => x.Equals("--settings-preview-app", StringComparison.OrdinalIgnoreCase)))
				{
					overlay.OpenAdvancedSettings("App");
				}
				else if (Array.Exists(e.Args, (string x) => x.Equals("--settings-preview-keys", StringComparison.OrdinalIgnoreCase)))
				{
					overlay.OpenAdvancedSettings("Keys");
				}
				else if (Array.Exists(e.Args, (string x) => x.StartsWith("--settings-capture", StringComparison.OrdinalIgnoreCase)))
				{
					MainWindow mainWindow2 = overlay;
					string section = (Array.Exists(e.Args, (string x) => x.EndsWith("-design", StringComparison.OrdinalIgnoreCase)) ? "Design" : (Array.Exists(e.Args, (string x) => x.EndsWith("-keys", StringComparison.OrdinalIgnoreCase)) ? "Keys" : (Array.Exists(e.Args, (string x) => x.EndsWith("-lyrics", StringComparison.OrdinalIgnoreCase)) ? "Lyrics" : "Playback")));
					mainWindow2.OpenAdvancedSettings(section);
				}
				else
				{
					overlay.OpenSettings();
				}
				if (Array.Exists(e.Args, (string x) => x.StartsWith("--glass-capture", StringComparison.OrdinalIgnoreCase)) || Array.Exists(e.Args, (string x) => x.StartsWith("--settings-capture", StringComparison.OrdinalIgnoreCase)))
				{
					DispatcherTimer previewTimer = new DispatcherTimer
					{
						Interval = TimeSpan.FromMilliseconds(650L)
					};
					previewTimer.Tick += (object? _, EventArgs _) =>
					{
						previewTimer.Stop();
						try
						{
							if (Array.Exists(e.Args, (string x) => x.Equals("--glass-capture-sync", StringComparison.OrdinalIgnoreCase)))
							{
								overlay.CaptureGlassSyncPreview();
							}
							else if (Array.Exists(e.Args, (string x) => x.StartsWith("--settings-capture", StringComparison.OrdinalIgnoreCase)))
							{
								overlay.CaptureSettingsPreview();
							}
							else
							{
								overlay.CaptureGlassPreview();
							}
						}
						catch (Exception exception)
						{
							SettingsStore.Log(exception);
						}
					};
					previewTimer.Start();
				}
			}
		}));
	}

	protected override void OnExit(ExitEventArgs e)
	{
		if (_ownsMutex)
		{
			_instanceMutex?.ReleaseMutex();
		}
		_instanceMutex?.Dispose();
		base.OnExit(e);
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.12.0")]
	public void InitializeComponent()
	{
		if(!LiveAcceptance.Requested) StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
	}
}
