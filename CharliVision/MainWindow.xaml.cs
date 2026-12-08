using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CharliVision;

public partial class MainWindow : Window, IComponentConnector
{
	private readonly AppSettings _settings = SettingsStore.Load();

	private readonly MediaController _media = new MediaController();

	private readonly AudioEngine _audio = new AudioEngine();

	private readonly MusicTempoEstimator _tempo = new MusicTempoEstimator();

	private readonly DesktopLayer _desktop;

	private readonly LyricsService _lyricsService = new LyricsService();

	private readonly LyricMotion _lyricMotion;

	private readonly LyricsSyncSettings _syncSettings = new LyricsSyncSettings();

	private string _songKey = "";

	private string? _deviceKey;

	private long _trackDetectedStamp;

	private double _lastLyricsReadyMs;

	private int _devicePollCounter;

	private CancellationTokenSource? _lyricsCancellation;

	private IReadOnlyList<LyricLine> _lines = Array.Empty<LyricLine>();

	private TrackState? _lastTrack;

	private LyricResult _lyricResult = LyricResult.Unavailable("Noch keine Suche");

	private string _plainLyrics = "";

	private double _plainReaderElapsed;

	private double _plainScrollPrevious;

	private int _lyricsRecoveryAttempts;

	private DateTimeOffset? _lyricsNextRetryAt;

	private string _lyricsPipelineState = "Idle";

	private string _lyricsLastError = "";

	private int _activeLyricIndex = -100;

	private long _lyricClockRevision;

	private TimeSpan? _lastLyricPosition;

	private AlbumPalette _appliedPalette = AlbumPalette.Default;

	private readonly ChromaticDesignEngine _chromatic = new ChromaticDesignEngine();

	private int _diagnosticWritePending;

	private double _chromaticLastTime;

	private readonly DispatcherTimer _mediaTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(280L)
	};

	private readonly FramePacingStats _framePacing = new FramePacingStats();

	private readonly FramePacingScheduler _frameScheduler = new FramePacingScheduler();

	private readonly float[] _audioFrameLevels = new float[92];

	private bool _renderSubscribed;

	private double _targetFrameMs = 16.67;

	private readonly Stopwatch _clock = Stopwatch.StartNew();

	private readonly NotifyIcon _tray = new NotifyIcon();

	private string _displayKey = "";

	private bool _polling;

	private bool _moveMode;

	private bool _playing;

	private bool _closing;

	private double _lastTime;

	private double _lastDiagnostic;

	private double _lastAudioRetry;

	private double _lastOcclusionProbe;
    private readonly SmartDesktopContrast _smartContrast = new();
    private readonly DispatcherTimer _placementSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _dailyBackupTimer = new() { Interval=TimeSpan.FromMinutes(2) };
    private readonly CancellationTokenSource _dailyBackupCancellation = new();
    private int _dailyBackupRunning;
    private readonly FramePacingScheduler _decorationScheduler = new();
    private double _monitorHz = 60;
    private bool _fullscreenActive;
    private double _measuredWorkMs;
    private double _decorationBudgetMs;

	private bool _fullyOccluded;

	private readonly bool _diagnostics = Environment.GetEnvironmentVariable("CHARLI_VISION_DIAGNOSTICS") == "1";

	private readonly bool _v6CaptureMode = Environment.GetEnvironmentVariable("CHARLI_VISION_V6_CAPTURE") == "1";

	private bool _v6CaptureTaken;

	private SettingsWindow? _settingsWindow;

	private GlassMenuWindow? _glassMenu;

	private HotkeyManager? _hotkeys;

	private AlbumPalette _lastAlbumPalette = AlbumPalette.Default;

	private bool _colorModeWasEnabled = true;

	private double _lastRenderedLyricsScale = 1.0;

	private bool _lastRenderedReducedMotion;

	private bool _lastHighContrast;

	private string _lastLyricsTextColor = "Auto";

	private bool _forceThemeRefresh = true;

	private LyricsEditorWindow? _lyricsEditor;

	internal ChromaticTokens DesignTokens => _chromatic.Tokens;

	private string _omniStatus="Bereit; automatische lokale KI nur nach Freigabe.";
    private CancellationTokenSource? _omniJob;
    private string _omniIdentity="";
    private DateTimeOffset _omniRetryAfter=DateTimeOffset.MinValue;
    private int _omniAttempts;
    internal string OmniStatus => _omniStatus;
    internal void CancelOmni()
    {
        _omniJob?.Cancel();
        _omniStatus="Automatische Analyse abgebrochen.";
        _omniRetryAfter=DateTimeOffset.MaxValue;
    }
    internal void RetryOmni()
    {
        _omniAttempts=0;
        _omniRetryAfter=DateTimeOffset.MinValue;
        if(_lastTrack!=null && _lyricsCancellation!=null)
            BackgroundTask.Observe(TryOmniUpgradeAsync(_lastTrack,_displayKey,_lyricsCancellation.Token));
    }
    private async Task TryOmniUpgradeAsync(TrackState state,string identity,CancellationToken token)
    {
        if(!_settings.OmniEnabled||!_settings.OmniAutomaticAi||!_settings.GenesisEnabled||!_settings.AutoLyricsSearch||
            _settings.OmniMusicFolders.Count==0||_closing||token.IsCancellationRequested||_displayKey!=identity||
            OmniQuality.Rank(_lyricResult)>=5||_lyricResult.Status=="Instrumentaltitel"||_lyricsService.Library.HasImport(_songKey)||
            _lyricsService.Library.SelectedId(_songKey)>0)return;
        if(_omniJob!=null && _omniIdentity==identity && !_omniJob.IsCancellationRequested)return;
        if(_omniIdentity==identity && DateTimeOffset.UtcNow<_omniRetryAfter)return;
        if(_omniIdentity!=identity)_omniAttempts=0;
        if(_omniAttempts>=3)
        {
            _omniStatus="Automatische Analyse nach drei Versuchen pausiert. Manuell erneut versuchen.";
            _omniRetryAfter=DateTimeOffset.MaxValue;
            return;
        }
        if(_settings.GenesisProfile=="Gaming" || _settings.GenesisGamingProtection&&DisplayProbe.FullscreenForeground())
        {
            _omniIdentity=identity;_omniRetryAfter=DateTimeOffset.UtcNow.AddSeconds(20);
            _omniStatus="Gaming-Schutz: Analyse pausiert.";return;
        }
        _omniRetryAfter=DateTimeOffset.UtcNow.AddMinutes(5);
        _omniAttempts++;
        _omniJob?.Cancel();
        using var job=CancellationTokenSource.CreateLinkedTokenSource(token);
        job.CancelAfter(TimeSpan.FromMinutes(15));
        _omniJob=job;_omniIdentity=identity;
        var options=new OmniResolver.Options(_settings.OmniMusicFolders.ToArray(),_settings.OmniRefreshIndex,
            _settings.GenesisAlignmentEnabled,_settings.GenesisTranscriptionEnabled,_settings.OmniLanguage,GenesisOptions.From(_settings));
        var current=_lyricResult;
        var progress=new Progress<string>(s=>{if(_omniJob==job&&!job.IsCancellationRequested&&_displayKey==identity)_omniStatus=s;});
        try
        {
            _omniStatus="Prüfe passende lokale Audiodatei";
            var result=await Task.Run(()=>OmniResolver.UpgradeAsync(state,current,options,progress,job.Token),job.Token);
            if(result==null||job.IsCancellationRequested||_closing||_displayKey!=identity||_omniJob!=job||
                !_settings.OmniAutomaticAi||!_settings.OmniEnabled||!_settings.GenesisEnabled||
                !_settings.OmniMusicFolders.SequenceEqual(options.Roots)||_lyricsService.Library.HasImport(_songKey)||
                _lyricsService.Library.SelectedId(_songKey)>0||!OmniQuality.Prefer(_lyricResult,result))return;
            _lyricResult=result;_lines=result.Lines;_plainLyrics="";_activeLyricIndex=-100;
            _lyricsPipelineState="AiDraft";_lyricsLastError="";_omniRetryAfter=DateTimeOffset.MaxValue;
            UpdateLyrics();
        }
        catch(OperationCanceledException){if(_omniJob==job && _omniRetryAfter!=DateTimeOffset.MaxValue){if(!token.IsCancellationRequested && _settings.GenesisGamingProtection && DisplayProbe.FullscreenForeground())_omniAttempts=Math.Max(0,_omniAttempts-1);_omniStatus="Analyse abgebrochen oder Gaming-Schutz aktiv.";_omniRetryAfter=DateTimeOffset.UtcNow.AddSeconds(30);}}
        catch(Exception ex){if(_omniJob==job)_omniStatus="Lokale KI nicht verfügbar: "+ex.Message;SettingsStore.Log(ex);}
        finally
        {
            if(_omniJob==job)
            {
                _omniJob=null;
                if(_omniAttempts>=3 && _omniRetryAfter!=DateTimeOffset.MaxValue)
                {
                    _omniRetryAfter=DateTimeOffset.MaxValue;
                    _omniStatus+=" Automatische Wiederholung pausiert; manuell erneut versuchen.";
                }
            }
        }
    }

    internal string CurrentSongKeyForAi => _songKey;
    internal string CurrentPlainLyricsForAi => _lyricResult.PlainText ?? "";
    internal string CurrentLyricsQualityForAi => _lyricResult.Quality;
    internal double? CurrentDurationForAi => _lastTrack?.Duration?.TotalMilliseconds;
    internal string CurrentTrackForAlignment
	{
		get
		{
			if (_lastTrack is not null && !_lastTrack.Title.Equals("CHARLI VISION", StringComparison.OrdinalIgnoreCase))
			{
				return _lastTrack.Artist + " — " + _lastTrack.Title;
			}
			return "";
		}
	}

	internal bool HasPlainLyrics
	{
		get
		{
			if (_lyricResult.Quality == "Plain" && _settings.PlainLyricsReader)
			{
				return !string.IsNullOrWhiteSpace(_plainLyrics);
			}
			return false;
		}
	}

	private double LyricsViewportWidth => Math.Max(120.0, 576.0 - _settings.LyricsSpacing);

	internal AlbumPalette ActivePalette => _chromatic.Tokens.Palette;

	internal bool LyricsRendererVisible
	{
		get
		{
			if (TitleRegion.Visibility == Visibility.Visible)
			{
				if (PlainLyricsReader.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(PlainLyricsText.Text))
				{
					if (LyricsStack.Visibility == Visibility.Visible)
					{
						return _lyricMotion.HasVisibleText;
					}
					return false;
				}
				return true;
			}
			return false;
		}
	}

	internal string SynchronizedActiveText => _lyricMotion.ActiveText;

	internal bool SynchronizedContextVisible => _lyricMotion.HasContext;

	internal string LyricsStatus => $"{_lyricResult.Source} · {_lyricResult.Quality} · {_lyricResult.Status}";

	internal string LyricsQualityDetails
	{
		get
		{
			string value = _lyricResult.Quality switch
			{
				"Word" => "Echte Wortzeitstempel der ausgewählten Quelle", 
				"Line" => "Echte Zeilenzeitstempel der ausgewählten Quelle", 
				"Plain" => "Lesetext ohne echte Zeitstempel; Navigation nur geschätzt", 
				_ => "Keine ausreichend passenden Songtexte", 
			};
			string source = _lyricResult.Source;
			if (source != null && (source.StartsWith("OMNISYNC", StringComparison.Ordinal) || source == "GENESIS AI" || source == "Lokale Audioausrichtung"))
				value = "Lokale Zeitstempel; nicht unabhängig verifiziert";
			if (source == null)
			{
				goto IL_00b0;
			}
			string text;
			if (!source.StartsWith("LRCLIB", StringComparison.Ordinal))
			{
				if (!(source == "Eigene Datei") && !(source == "Lokale Audioausrichtung"))
				{
					goto IL_00b0;
				}
				text = "Eigenes lokales Material; keine öffentliche Versionsprüfung";
			}
			else
			{
				text = "Titel, Künstler und Aufnahmeversion geprüft; Album/Dauer soweit verfügbar";
			}
			goto IL_00b7;
			IL_00b7:
			string value2 = text;
			DateTimeOffset? lyricsNextRetryAt = _lyricsNextRetryAt;
			string text2 = ((!lyricsNextRetryAt.HasValue) ? "nicht geplant" : lyricsNextRetryAt.GetValueOrDefault().ToLocalTime().ToString("HH:mm:ss"));
			string? value3 = ((_lastTrack is not null) ? (_lastTrack.Artist + " – " + _lastTrack.Title) : "Noch kein Spotify-Titel");
			return $"Track: {value3} | Zustand: {_lyricsPipelineState}\nFormat: {_lyricResult.Quality} | {value}\nQuelle: {_lyricResult.Source} | {value2}\nZeilen: {_lines.Count} | Tatsächlicher Renderer: " + (LyricsRendererVisible ? "sichtbar" : "ausgeblendet") + "\n" + $"Aktueller Offset: {_syncSettings.EffectiveMs(_songKey, _deviceKey):+0;-0;0} ms | " + "Zwischenspeicher: " + (_lyricsService.LastCacheHit ? "ja" : "nein") + " | " + $"Anfragen: {_lyricsService.LastProviderAttempts} | " + "Automatischer Neuversuch: " + text2 + "\n" + ((_lyricsLastError.Length > 0) ? ("Letzter Hinweis: " + _lyricsLastError) : "");
			IL_00b0:
			text = "Aufnahmeversion nicht unabhängig bestätigt";
			goto IL_00b7;
		}
	}

	internal event Action<ChromaticTokens>? ChromaticPaletteChanged;
    internal System.Windows.Media.Color CurrentLyricsAccent=>_chromatic.Tokens.Palette.Accent;

	public MainWindow()
	{
		InitializeComponent();
        if(LiveAcceptance.Requested)
        {
            _settings.AutomaticUpdateChecks=false;_settings.AutomaticDailyBackup=false;
            _settings.GlobalHotkeysEnabled=false;_settings.AutoStart=false;_settings.ClickThrough=false;
        }
		ImageBrush opacityMask = AtmosphereMask.Create();
		LyricsAtmosphere.OpacityMask = opacityMask;
		LyricsAtmosphereSecondary.OpacityMask = opacityMask;
		LyricsAtmosphere.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 99, 130));
		LyricsAtmosphereSecondary.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(65, 137, 145));
		LyricsAtmosphere.RenderTransform = new TranslateTransform();
		LyricsAtmosphereSecondary.RenderTransform = new TranslateTransform();
		if (Enum.TryParse<VinylQuality>(_settings.VinylQuality, ignoreCase: true, out var result))
		{
			Vinyl.SetQuality(result);
		}
		Vinyl.CoverRotates = _settings.CoverRotates;
		_deviceKey = LyricsSyncSettings.DeviceKey();
		_lyricMotion = new LyricMotion(LyricsStack);
		ConfigureLyricMotion();
		_chromatic.Changed += OnChromaticChanged;
		_chromatic.SetTarget(AlbumPalette.Neutral, immediate: true);
		_lastHighContrast = _settings.HighContrastLyrics;
		_colorModeWasEnabled = _settings.AlbumColorsEnabled;
		_lastRenderedLyricsScale = _settings.LyricsScale;
		_lastRenderedReducedMotion = _settings.ReducedMotion;
		_desktop = new DesktopLayer(this);
		_settings.AlwaysOnTop = false;
		_settings.Scale = Math.Clamp(_settings.Scale, 0.65, 1.65);
		Width = 1080.0 * _settings.Scale;
		Height = 480.0 * _settings.Scale;
		Topmost = false;
		double? left = _settings.Left;
		if (left.HasValue)
		{
			double valueOrDefault = left.GetValueOrDefault();
			left = _settings.Top;
			if (left.HasValue)
			{
				double valueOrDefault2 = left.GetValueOrDefault();
				if (PositionOnScreen(valueOrDefault, valueOrDefault2))
				{
					Left = valueOrDefault;
					Top = valueOrDefault2;
					goto IL_0422;
				}
			}
		}
		Left = Math.Max(0.0, SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2.0);
		Top = Math.Max(0.0, SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height - Height) / 2.0);
		goto IL_0422;
		IL_0422:
		SourceInitialized += (object? _, EventArgs _) =>
		{
			if(!LiveAcceptance.Requested)
            {
                UpdateWindowStyles();_desktop.Attach();
                _hotkeys=new HotkeyManager(this,_settings,ExecuteAction);
            }
		};
		_media.Changed += OnTrackChanged;
		_media.RefreshRequested += () =>
		{
			if (!_closing)
			{
				Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(async () =>
				{
					await PollNow();
				}));
			}
		};
		_mediaTimer.Tick += PollTimerTick;
		Vinyl.MouseLeftButtonDown += Vinyl_MouseLeftButtonDown;
		Loaded += (object _, RoutedEventArgs _) =>
		{
			ApplyControlSettings();
			if(!LiveAcceptance.Requested)SetupTray();
			SavePlacement();
			_desktop.QueuePlacement();
			StartFrameUpdates();
			_mediaTimer.Start();
			BackgroundTask.Observe(PollNow());
			if (_settings.AutomaticUpdateChecks)
			{
				BackgroundTask.Observe(VisionUpdateService.Shared.CheckAsync());
			}
		};
		StateChanged += (object? _, EventArgs _) =>
		{
			if (WindowState == WindowState.Minimized)
			{
				HideOverlay();
			}
		};
		_placementSaveTimer.Tick += (_, _) => { _placementSaveTimer.Stop(); SavePlacement(); };
        LocationChanged += (_, _) =>
        {
            if (!_closing && IsLoaded) { _placementSaveTimer.Stop(); _placementSaveTimer.Start(); }
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
		_dailyBackupTimer.Tick += (_,_) =>
        {
            if(_settings.AutomaticDailyBackup && !_closing) BackgroundTask.Observe(EnsureDailyBackupAsync());
        };
        _dailyBackupTimer.Start();
        Closing += OnClosing;
	}

	private static bool PositionOnScreen(double x, double y)
	{
		return Screen.AllScreens.Any((Screen screen) => x >= (double)(screen.Bounds.Left - 100) && x < (double)screen.Bounds.Right && y >= (double)(screen.Bounds.Top - 100) && y < (double)screen.Bounds.Bottom);
	}

	private void SetupTray()
	{
		try
		{
			string? processPath = Environment.ProcessPath;
			_tray.Icon = ((processPath != null) ? System.Drawing.Icon.ExtractAssociatedIcon(processPath) : SystemIcons.Application);
		}
		catch
		{
			_tray.Icon = SystemIcons.Application;
		}
		_tray.Text = "Charli Vision – Spotify Visualizer";
		ContextMenuStrip menu = new ContextMenuStrip();
		Item("Glasmenü öffnen", OpenSettings);
		Item("Erweiterte Einstellungen", () =>
		{
			OpenAdvancedSettings();
		});
		Item("Charli Vision anzeigen", ShowOverlay);
		Item("Overlay ausblenden", HideOverlay);
		Item("Klickdurchlässigkeit umschalten", ToggleClickThrough);
		Item("Mit Windows starten umschalten", ToggleAutoStart);
		Item("Lyrics erneut suchen", () =>
		{
			BackgroundTask.Observe(ManualSearchAsync());
		});
		Item("LRC-Datei importieren", ImportOwnLrc);
		Item("Automatische Lyrics-Suche umschalten", ToggleLyricsAuto);
		menu.Items.Add(new ToolStripSeparator());
		Item("Charli Vision beenden", Close);
		_tray.ContextMenuStrip = menu;
		_tray.DoubleClick += (object? _, EventArgs _) =>
		{
			Dispatcher.BeginInvoke(new Action(ShowOverlay));
		};
		_tray.Visible = true;
		void Item(string label, Action action)
		{
			menu.Items.Add(label, null, (object? _, EventArgs _) =>
			{
				Dispatcher.BeginInvoke(action);
			});
		}
	}

	private async void PollTimerTick(object? sender, EventArgs e)
	{
		await PollNow();
	}

	private async Task PollNow()
	{
		if (_polling || _closing)
		{
			return;
		}
		_polling = true;
		try
		{
			await _media.PollAsync();
			if (++_devicePollCounter >= 35)
			{
				_devicePollCounter = 0;
				string? text = LyricsSyncSettings.DeviceKey();
				if (_deviceKey != text)
				{
					_deviceKey = text;
					_activeLyricIndex = -100;
				}
			}
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
		finally
		{
			_polling = false;
		}
	}

	internal static string IdentityForLyrics(TrackState state)
	{
		return state.Title + "\n" + state.Artist + "\n" + state.Album + "\n" + Math.Round(state.Duration?.TotalSeconds ?? 0.0);
	}

	private void OnTrackChanged(TrackState state)
	{
		if (!Dispatcher.CheckAccess())
		{
			Dispatcher.BeginInvoke((Action)(() =>
			{
				OnTrackChanged(state);
			}));
			return;
		}
		string text = IdentityForLyrics(state);
		bool flag = _displayKey != text;
		_displayKey = text;
		if (flag)
		{
			_trackDetectedStamp = Stopwatch.GetTimestamp();
			_tempo.Reset();
			Vinyl.TargetRotationRpm = _settings.VinylBaseRpm;
			_songKey = LyricsSyncSettings.SongKey(state.Title, state.Artist, state.Album, state.Duration);
		}
		_playing = state.Playing;
		_lastTrack = state;
		if (_playing && IsVisible)
		{
			if (!_audio.Running || !_audio.Available)
			{
				_audio.Stop();
				_audio.Start();
			}
		}
		else
		{
			_audio.Stop();
		}
		Vinyl.SetTrack(state.Playing, state.Cover, flag);
		if (flag)
		{
			_lyricsCancellation?.Cancel();
			_lyricsCancellation?.Dispose();
			_lyricsCancellation = new CancellationTokenSource();
			_lines = Array.Empty<LyricLine>();
			_lyricResult = LyricResult.Unavailable(_settings.AutoLyricsSearch ? "Automatische Suche" : "Automatische Suche deaktiviert");
			_plainLyrics = "";
			_plainReaderElapsed = 0.0;
			_lyricsRecoveryAttempts = 0;
			_lyricsNextRetryAt = null;
			bool flag2 = !state.Title.Equals("CHARLI VISION", StringComparison.OrdinalIgnoreCase);
			_lyricsPipelineState = (flag2 ? "Searching" : "Offline");
			_lyricsLastError = "";
			_activeLyricIndex = -100;
			ClearLyrics();
			CancellationToken token = _lyricsCancellation.Token;
			if (_settings.AutoLyricsSearch || _lyricsService.Library.HasImport(_songKey))
			{
				BackgroundTask.Observe(LoadLyricsAsync(state, text, token));
			}
			BackgroundTask.Observe(AnalyzeColorsAsync(state.Cover, text, token));
		}
	}

	private async Task AnalyzeColorsAsync(BitmapSource? art, string identity, CancellationToken token)
	{
		try
		{
			AlbumPalette albumPalette = ((art != null) ? (await Task.Run(() => AlbumPalette.Analyze(art), token)) : AlbumPalette.Neutral);
			AlbumPalette albumPalette2 = albumPalette;
			if (!token.IsCancellationRequested && !_closing && !(_displayKey != identity))
			{
				_lastAlbumPalette = albumPalette2;
				SetChromaticTarget(_settings.AlbumColorsEnabled ? albumPalette2 : AlbumPalette.Neutral);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private async Task LoadLyricsAsync(TrackState state, string identity, CancellationToken token, bool force = false)
	{
		if (state.Title.Equals("CHARLI VISION", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		try
		{
			_lyricsPipelineState = "Loading";
            _lyricsService.ConfigureOmni(_settings);
			LyricResult lyricResult = await Task.Run(() => _lyricsService.GetAsync(state.Title, state.Artist, state.Album, state.Duration, token, force), token);
			if (token.IsCancellationRequested || _closing || _displayKey != identity)
			{
				return;
			}
			if(OmniQuality.Rank(_lyricResult)>OmniQuality.Rank(lyricResult) && !_lyricsService.Library.HasImport(_songKey))
                return;
            _lyricsPipelineState = lyricResult.Quality switch
			{
				"Word" => "WordSynced", 
				"Line" => "LineSynced", 
				"Plain" => "PlainLyrics", 
				_ => (lyricResult.Status.Contains("Rate", StringComparison.OrdinalIgnoreCase) || lyricResult.Status.Contains("nicht erreichbar", StringComparison.OrdinalIgnoreCase)) ? "ProviderError" : "NotFound", 
			};
			_lyricsLastError = ((lyricResult.Quality == "Keine") ? lyricResult.Status : "");
			_lyricResult = lyricResult;
			_plainLyrics = lyricResult.PlainText ?? "";
			_plainReaderElapsed = 0.0;
			_lines = lyricResult.Lines;
			_lastLyricsReadyMs = (double)(Stopwatch.GetTimestamp() - _trackDetectedStamp) * 1000.0 / (double)Stopwatch.Frequency;
			_activeLyricIndex = -100;
			if (!lyricResult.Synchronized)
			{
				ClearLyrics();
				if (lyricResult.Quality == "Plain" && _settings.PlainLyricsReader)
				{
					ShowPlainLyrics();
				}
				if (lyricResult.Quality == "Keine" && _settings.AutoLyricsSearch)
				{
					ShowUnavailableLyrics(lyricResult.Status);
					if (lyricResult.Status != "Instrumentaltitel")
					{
						BackgroundTask.Observe(ScheduleLyricsRecoveryAsync(state, identity, token, lyricResult.Status));
					}
				}
				else if (lyricResult.Quality == "Plain" && _lyricsService.LastCacheHit && !force && _settings.AutoLyricsSearch)
                {
                    BackgroundTask.Observe(RefreshCachedPlainAsync(state, identity, token));
                }
                BackgroundTask.Observe(TryOmniUpgradeAsync(state,identity,token));
                return;
			}
			UpdateLyrics();
			if (!lyricResult.Lines.Any((LyricLine line) =>
			{
				IReadOnlyList<LyricWord>? words = line.Words;
				return words != null && words.Count > 0;
			}))
			{
				LyricResult? lyricResult2 = await Task.Run(() => _lyricsService.TryUpgradeWordsAsync(state.Title, state.Artist, state.Album, state.Duration, token), token);
				if (lyricResult2 != null && !token.IsCancellationRequested && !_closing && _displayKey == identity && OmniQuality.Prefer(_lyricResult,lyricResult2) && !_lyricsService.Library.HasImport(_songKey))
				{
					_lyricResult = lyricResult2;
					_lines = lyricResult2.Lines;
					_activeLyricIndex = -100;
					UpdateLyrics();
                }
                BackgroundTask.Observe(TryOmniUpgradeAsync(state,identity,token));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex2)
		{
			SettingsStore.Log(ex2);
			if (token.IsCancellationRequested || !(_displayKey == identity))
			{
				return;
			}
			_lyricsPipelineState = "ProviderError";
			_lyricsLastError = ex2.GetType().Name;
			if (!LyricsRendererVisible)
			{
				ClearLyrics();
				if (_settings.AutoLyricsSearch)
				{
					ShowUnavailableLyrics("Lyrics-Anbieter derzeit nicht erreichbar");
				}
			}
			if (_settings.AutoLyricsSearch)
			{
				BackgroundTask.Observe(ScheduleLyricsRecoveryAsync(state, identity, token, "Lyrics-Anbieter derzeit nicht erreichbar"));
			}
		}
	}

	internal static string UnavailableLyricsMessage(string status, bool automaticRetry)
	{
		if (status == "Instrumentaltitel") return "Instrumentaltitel — kein Gesang";
		if (status.Contains("nicht erreichbar", StringComparison.OrdinalIgnoreCase) ||
			status.Contains("Rate", StringComparison.OrdinalIgnoreCase) ||
			status.Contains("Provider", StringComparison.OrdinalIgnoreCase))
			return automaticRetry
				? "Lyrics-Anbieter derzeit nicht erreichbar oder ausgelastet. Erneuter Versuch folgt."
				: "Lyrics-Anbieter derzeit nicht erreichbar oder ausgelastet. Rechtsklick für Suche oder Import.";
		return "Keine passenden Lyrics verfügbar. Rechtsklick für Suche oder Import.";
	}

	private void ShowUnavailableLyrics(string status)
	{
		LyricsStack.Visibility = Visibility.Collapsed;
		LyricsUnavailable.Text = UnavailableLyricsMessage(status, _settings.AutoLyricsSearch);
		LyricsUnavailable.Visibility = Visibility.Visible;
		TitleRegion.Visibility = Visibility.Visible;
	}

	private async Task RefreshCachedPlainAsync(TrackState state, string identity, CancellationToken token)
	{
		_ = 1;
		try
		{
			await Task.Delay(TimeSpan.FromSeconds(2L), token);
			if (!_closing && !token.IsCancellationRequested && !(_displayKey != identity))
			{
				await LoadLyricsAsync(state, identity, token, force: true);
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	private async Task ScheduleLyricsRecoveryAsync(TrackState state, string identity, CancellationToken token, string status)
	{
		if (_closing || token.IsCancellationRequested || identity != _displayKey || !_settings.AutoLyricsSearch)
		{
			return;
		}
		TimeSpan timeSpan = LyricsRecoveryPolicy.Delay(++_lyricsRecoveryAttempts, status);
		_lyricsNextRetryAt = DateTimeOffset.UtcNow + timeSpan;
		try
		{
			await Task.Delay(timeSpan, token);
			if (!_closing && !token.IsCancellationRequested && !(identity != _displayKey) && _settings.AutoLyricsSearch && !(_lyricResult.Quality != "Keine"))
			{
				_lyricsNextRetryAt = null;
				await LoadLyricsAsync(state, identity, token, force: true);
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	internal bool ImportAlignedLyrics(string lyricsfile)
	{
		if (_closing || string.IsNullOrWhiteSpace(_songKey) || string.IsNullOrWhiteSpace(CurrentTrackForAlignment))
		{
			return false;
		}
		try
		{
			_lyricsService.Library.ImportWords(_songKey, lyricsfile);
			BackgroundTask.Observe(ManualSearchAsync());
			return true;
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return false;
		}
	}

	internal bool ReviewGenesisLyrics(string key,LocalAlignmentService.Preview preview,Window? owner)
    {
        if(_closing || _lastTrack==null || key!=_songKey || string.IsNullOrEmpty(key) ||
            _lyricResult.Quality=="Word" || (CurrentDurationForAi is double ms && Math.Abs(ms-preview.DurationMs)>5000))return false;
        if(_lyricsEditor!=null && _lyricsEditor.IsLoaded){_lyricsEditor.Activate();return false;}
        if(LyricsEditorFiles.LoadDraft(SettingsStore.DirectoryPath,key)!=null)return false;
        var lines=preview.ToLyricLines();
        var result=new LyricResult(lines,$"Ungeprüfter KI-Entwurf; {preview.MatchedWords}/{preview.SourceWords} Wörter zugeordnet, {preview.UncertainLines.Count} unsichere Zeilen. Bitte korrigieren.",true,"GENESIS AI",preview.HasWordTiming ? "Word" : "Line");
        _lyricsEditor=new LyricsEditorWindow(this,key,result) {Title="GENESIS AI - Entwurf pruefen und erst dann speichern"};
        if(owner!=null && owner.IsVisible)_lyricsEditor.Owner=owner;
        _lyricsEditor.Closed+=(_,_)=>_lyricsEditor=null;
        _lyricsEditor.Show();
        return true;
    }

    internal void OpenLyricsEditor(Window? owner = null)
	{
		if (_closing || _lastTrack is null || string.IsNullOrWhiteSpace(_songKey))
		{
			return;
		}
		LyricsEditorWindow? lyricsEditor = _lyricsEditor;
		if (lyricsEditor != null && lyricsEditor.IsLoaded)
		{
			lyricsEditor.Activate();
			return;
		}
		_lyricsEditor = new LyricsEditorWindow(this, _songKey, _lyricResult);
		if (owner != null && owner.IsVisible)
		{
			_lyricsEditor.Owner = owner;
		}
		_lyricsEditor.Closed += (object? _, EventArgs _) =>
		{
			_lyricsEditor = null;
		};
		_lyricsEditor.Show();
	}

	private void BackupCurrentUserLyrics(string key)
	{
		LyricsLibrary library = _lyricsService.Library;
		string? import = library.GetImport(key);
		string? importWords = library.GetImportWords(key);
		if (string.IsNullOrWhiteSpace(import) && string.IsNullOrWhiteSpace(importWords))
		{
			return;
		}
		string text = Path.Combine(SettingsStore.DirectoryPath, "LyricsEditBackups");
		Directory.CreateDirectory(text);
		string text2 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).Substring(0, 16);
		string text3 = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
		if (!string.IsNullOrWhiteSpace(import))
		{
			File.WriteAllText(Path.Combine(text, text2 + "-" + text3 + ".lrc"), import);
		}
		if (!string.IsNullOrWhiteSpace(importWords))
		{
			File.WriteAllText(Path.Combine(text, text2 + "-" + text3 + ".yaml"), importWords);
		}
		foreach (FileInfo item in (from x in Directory.GetFiles(text, text2 + "-*")
			select new FileInfo(x) into x
			orderby x.CreationTimeUtc descending
			select x).Skip(16))
		{
			try
			{
				item.Delete();
			}
			catch
			{
			}
		}
		foreach (FileInfo item2 in (from x in Directory.GetFiles(text)
			select new FileInfo(x) into x
			orderby x.CreationTimeUtc descending
			select x).Skip(250))
		{
			try
			{
				item2.Delete();
			}
			catch
			{
			}
		}
	}

	internal bool SaveEditedLyrics(string key, string raw, string mode)
	{
		if (_closing || _songKey != key || _lastTrack is null)
		{
			return false;
		}
		try
		{
			LyricsEditorDocument.Validate(raw, mode);
			BackupCurrentUserLyrics(key);
			LyricsLibrary library = _lyricsService.Library;
			string? import = library.GetImport(key);
			string? importWords = library.GetImportWords(key);
			try
			{
				library.DeleteImport(key);
				if (mode == "Word")
				{
					library.ImportWords(key, raw);
				}
				else
				{
					library.Import(key, raw);
				}
			}
			catch
			{
				library.DeleteImport(key);
				if (!string.IsNullOrWhiteSpace(import))
				{
					library.Import(key, import);
				}
				if (!string.IsNullOrWhiteSpace(importWords))
				{
					library.ImportWords(key, importWords);
				}
				throw;
			}
			BackgroundTask.Observe(ManualSearchAsync());
			return true;
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return false;
		}
	}

	internal bool RestoreOnlineLyrics(string key)
	{
		if (_closing || _songKey != key)
		{
			return false;
		}
		try
		{
			BackupCurrentUserLyrics(key);
			_lyricsService.Library.DeleteImport(key);
			BackgroundTask.Observe(ManualSearchAsync());
			return true;
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return false;
		}
	}

	private void ToggleLyricsAuto()
	{
		_settings.AutoLyricsSearch = !_settings.AutoLyricsSearch;
		SavePlacement();
		if (_settings.AutoLyricsSearch && _lines.Count == 0)
		{
			BackgroundTask.Observe(ManualSearchAsync());
		}
	}

	private async Task ManualSearchAsync()
	{
		TrackState? lastTrack = _lastTrack;
		if (lastTrack is not null && !lastTrack.Title.Equals("CHARLI VISION", StringComparison.OrdinalIgnoreCase))
		{
			_lyricsCancellation?.Cancel();
			_lyricsCancellation?.Dispose();
			_lyricsCancellation = new CancellationTokenSource();
			_lyricsService.Invalidate(_songKey);
			_lyricsRecoveryAttempts = 0;
			_lyricsNextRetryAt = null;
			_lyricsPipelineState = "Searching";
			_lyricsLastError = "";
			_lines = Array.Empty<LyricLine>();
			_plainLyrics = "";
			_lyricResult = LyricResult.Unavailable("Erneute Suche");
			_activeLyricIndex = -100;
			ClearLyrics();
			await LoadLyricsAsync(lastTrack, _displayKey, _lyricsCancellation.Token, force: true);
		}
	}

	private void ImportOwnLrc()
	{
		if (_lastTrack is null || string.IsNullOrEmpty(_songKey))
		{
			return;
		}
		try
		{
			Microsoft.Win32.OpenFileDialog openFileDialog = new Microsoft.Win32.OpenFileDialog
			{
				Title = "Eigene synchronisierte LRC-Datei importieren",
				Filter = "Lyrics (*.lrc;*.txt;*.ttml)|*.lrc;*.txt;*.ttml|LRC (*.lrc)|*.lrc|TTML (*.ttml)|*.ttml",
				CheckFileExists = true,
				Multiselect = false
			};
			if (openFileDialog.ShowDialog() == true)
			{
				FileInfo fileInfo = new FileInfo(openFileDialog.FileName);
				if (fileInfo.Length <= 0 || fileInfo.Length > 200000)
				{
					throw new InvalidDataException("Datei ist leer oder größer als 200 KB.");
				}
				string text = File.ReadAllText(openFileDialog.FileName);
                if(fileInfo.Extension.Equals(".ttml",StringComparison.OrdinalIgnoreCase))
                {
                    var result=LyricsEditorFiles.ImportTtml(text);
                    if(!SaveEditedLyrics(_songKey,LyricsEditorDocument.Export(result),result.Quality))
                        throw new IOException("TTML import failed.");
                    return;
                }
				if (Path.GetExtension(openFileDialog.FileName).Equals(".lrc", StringComparison.OrdinalIgnoreCase) && LyricsService.ParseLrc(text).Count == 0)
				{
					throw new InvalidDataException("LRC-Datei enthält keine gültigen Zeitmarken.");
				}
				_lyricsService.Library.Import(_songKey, text);
				BackgroundTask.Observe(ManualSearchAsync());
			}
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			_tray.ShowBalloonTip(2300, "Charli Vision", "LRC-Import fehlgeschlagen.", ToolTipIcon.Warning);
		}
	}

	private void RemoveOwnLrc()
	{
		_lyricsService.Library.DeleteImport(_songKey);
		BackgroundTask.Observe(ManualSearchAsync());
	}

	private async Task SearchAlternativesAsync()
	{
		TrackState? song = _lastTrack;
		CancellationToken token = _lyricsCancellation?.Token ?? CancellationToken.None;
		if (song is null || song.Title.Equals("CHARLI VISION", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		string identity = _displayKey;
		try
		{
			IReadOnlyList<LyricAlternative> readOnlyList = await Task.Run(() => _lyricsService.FindAlternativesAsync(song.Title, song.Artist, song.Album, song.Duration, token), token);
			if (!token.IsCancellationRequested && !_closing && !(_displayKey != identity))
			{
				_tray.ShowBalloonTip(2300, "Charli Vision", (readOnlyList.Count > 0) ? $"{readOnlyList.Count} passende Versionen gefunden. Rechtsklick für Auswahl." : "Keine weiteren sicher passenden Versionen gefunden.", ToolTipIcon.Info);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private async Task ChooseLyricsAsync(int id)
	{
		TrackState? track = _lastTrack;
		if (track is null || _lyricsCancellation == null)
		{
			return;
		}
		string identity = _displayKey;
		CancellationToken token = _lyricsCancellation.Token;
		try
		{
			LyricResult? lyricResult = await Task.Run(() => _lyricsService.ChooseAlternativeAsync(id, track.Title, track.Artist, track.Album, track.Duration, token), token);
			if (lyricResult is not null && !_closing && !token.IsCancellationRequested && !(identity != _displayKey))
			{
				_lyricResult = lyricResult;
				_plainLyrics = lyricResult.PlainText ?? "";
				_plainReaderElapsed = 0.0;
				_lines = lyricResult.Lines;
				_activeLyricIndex = -100;
				ClearLyrics();
				if (lyricResult.Synchronized)
				{
					UpdateLyrics();
				}
				else if (lyricResult.Quality == "Plain" && _settings.PlainLyricsReader)
				{
					ShowPlainLyrics();
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private void ShowPlainLyrics()
	{
		if (!_settings.PlainLyricsReader || string.IsNullOrWhiteSpace(_plainLyrics))
		{
			ClearLyrics();
			return;
		}
		string text = _plainLyrics.Replace("\r", "").Trim();
		if (text.Length == 0)
		{
			ClearLyrics();
			return;
		}
		_lyricMotion.Clear();
		_plainReaderElapsed = 0.0;
		_plainScrollPrevious = 0.0;
		LyricsUnavailable.Visibility = Visibility.Collapsed;
		LyricsStack.Visibility = Visibility.Collapsed;
		PlainLyricsText.Text = text;
		PlainLyricsReader.ScrollToTop();
		PlainLyricsReader.Visibility = Visibility.Visible;
		TitleRegion.Visibility = Visibility.Visible;
	}

	private void UpdatePlainReader(double dt)
	{
		if (PlainLyricsReader.Visibility != Visibility.Visible || !_playing)
		{
			return;
		}
		_plainReaderElapsed += dt;
		double num = _plainReaderElapsed - _plainScrollPrevious;
		if (!(num < 0.06))
		{
			_plainScrollPrevious = _plainReaderElapsed;
			double scrollableHeight = PlainLyricsReader.ScrollableHeight;
			double target = PlainLyricsNavigator.Target(scrollableHeight, _media.Clock.Estimated(), _media.Clock.Duration, _plainReaderElapsed);
			double num2 = PlainLyricsNavigator.Smooth(PlainLyricsReader.VerticalOffset, target, scrollableHeight, num);
			if (Math.Abs(num2 - PlainLyricsReader.VerticalOffset) > 0.3)
			{
				PlainLyricsReader.ScrollToVerticalOffset(num2);
			}
		}
	}

	private void ClearLyrics(bool resetIndex = true)
	{
		if (resetIndex)
		{
			_activeLyricIndex = -100;
		}
		TitleRegion.Visibility = Visibility.Collapsed;
		LyricsUnavailable.Visibility = Visibility.Collapsed;
		LyricsUnavailable.Text = "";
        OmniDraftLabel.Visibility=Visibility.Collapsed;
		LyricsStack.Visibility = Visibility.Visible;
		PlainLyricsReader.Visibility = Visibility.Collapsed;
		PlainLyricsText.Text = "";
		_plainReaderElapsed = 0.0;
		_plainScrollPrevious = 0.0;
		_lyricMotion.Clear();
	}

	internal static double LineTransitionMs(double forwardGap, double backwardGap, double? bpm)
	{
		double num = Math.Min(forwardGap, backwardGap) * 0.42;
		if (bpm.HasValue && bpm.GetValueOrDefault() >= 140.0)
		{
			num *= 0.86;
		}
		else if (bpm.HasValue && bpm.GetValueOrDefault() <= 80.0)
		{
			num *= 1.1;
		}
		return Math.Clamp(num, 55.0, 320.0);
	}

	private bool ConfigureLyricMotion()
	{
		_lyricMotion.SetAnimationMode(_settings.LyricsAnimationMode);
		return _lyricMotion.Configure(LyricsViewportWidth, _settings.LyricsScale, _settings.HighContrastLyrics, _settings.LyricsGlow);
	}

	private void UpdateLyrics()
	{
		if (_lines.Count == 0)
		{
			return;
		}
		double totalSeconds = _clock.Elapsed.TotalSeconds;
		PrecisionPlaybackClock clock = _media.Clock;
		TimeSpan? lastLyricPosition = _syncSettings.Apply(clock.Estimated(), _songKey, _deviceKey);
		bool flag = _lyricClockRevision != clock.PositionRevision || (_lastLyricPosition.HasValue && !lastLyricPosition.HasValue);
		_lyricClockRevision = clock.PositionRevision;
		_lastLyricPosition = lastLyricPosition;
		int activeLyricIndex = _activeLyricIndex;
		int num = -1;
		if (lastLyricPosition.HasValue)
		{
			TimeSpan valueOrDefault = lastLyricPosition.GetValueOrDefault();
			if (flag || activeLyricIndex < -1 || (activeLyricIndex >= 0 && valueOrDefault < _lines[activeLyricIndex].Time))
			{
				num = LyricsService.ActiveAt(_lines, valueOrDefault);
			}
			else
			{
				num = activeLyricIndex;
				if (num + 1 < _lines.Count && _lines[num + 1].Time <= valueOrDefault)
				{
					num++;
					if (num + 1 < _lines.Count && _lines[num + 1].Time <= valueOrDefault)
					{
						num = LyricsService.ActiveAt(_lines, valueOrDefault);
					}
				}
			}
		}
		if ((num != activeLyricIndex) | flag)
		{
			_activeLyricIndex = num;
			if (num >= 0 && string.IsNullOrWhiteSpace(_lines[num].Text))
			{
				ClearLyrics(resetIndex: false);
				return;
			}
			double duration = 0.0;
			if (!flag && !_settings.ReducedMotion && activeLyricIndex >= -1 && num >= 0 && num == activeLyricIndex + 1 && _lyricMotion.HasVisibleText)
			{
				TimeSpan time = _lines[num].Time;
				double num2 = ((num + 1 < _lines.Count) ? (_lines[num + 1].Time - time).TotalMilliseconds : 700.0);
				double backwardGap = ((activeLyricIndex >= 0) ? (time - _lines[activeLyricIndex].Time).TotalMilliseconds : num2);
				duration = LineTransitionMs(num2, backwardGap, _tempo.EstimatedBpm) / 1000.0;
			}
			_lyricMotion.Show(_lines, num, totalSeconds, duration);
			LyricsUnavailable.Visibility = Visibility.Collapsed;
			PlainLyricsReader.Visibility = Visibility.Collapsed;
			LyricsStack.Visibility = Visibility.Visible;
			TitleRegion.Visibility = ((!_lyricMotion.HasVisibleText) ? Visibility.Collapsed : Visibility.Visible);
            OmniDraftLabel.Visibility=_lyricResult.Source.StartsWith("OMNISYNC",StringComparison.Ordinal)?Visibility.Visible:Visibility.Collapsed;
		}
		_lyricMotion.Tick(totalSeconds);
		if (lastLyricPosition.HasValue)
		{
			TimeSpan valueOrDefault2 = lastLyricPosition.GetValueOrDefault();
			_lyricMotion.SetPlayback(valueOrDefault2, !_settings.ReducedMotion);
			if (clock.Playing && num + 1 < _lines.Count && (_lines[num + 1].Time - valueOrDefault2).TotalMilliseconds <= 180.0 * clock.Rate)
			{
				_lyricMotion.PrepareNextEdge(_lines, num);
			}
		}
	}

	private void SetChromaticTarget(AlbumPalette palette)
    {
        _chromatic.SetTarget(palette, _settings.ReducedMotion || !IsVisible);
        _chromaticLastTime = _clock.Elapsed.TotalSeconds;
    }

    private void TickChromatic(double now)
    {
        if (!_chromatic.Transitioning) return;
        _chromatic.Tick(Math.Max(0, now - _chromaticLastTime), _settings.ReducedMotion);
        _chromaticLastTime = now;
    }

    private void OnChromaticChanged(ChromaticTokens tokens)
	{
		Vinyl.SetPaletteImmediate(tokens.Palette);
		_forceThemeRefresh = true;
		ApplyTheme();
		ChromaticPaletteChanged?.Invoke(tokens);
	}

	private string EffectiveLyricsColor => _settings.SmartBackgroundContrast && _settings.LyricsTextColor=="Auto" && !_settings.HighContrastLyrics ? _smartContrast.Mode : _settings.LyricsTextColor;
    private BlackInkOptions EffectiveInk() => EffectiveLyricsColor switch
    {
        "White" => BlackInkOptions.WhiteOptions(_settings) with { Enabled=true },
        "Black" => BlackInkOptions.BlackOptions(_settings) with { Enabled=true },
        _ => BlackInkOptions.From(_settings)
    };

    private void ApplyTheme()
	{
		AlbumPalette palette = _chromatic.Tokens.Palette;
		System.Windows.Media.Color accent = palette.Accent;
		System.Windows.Media.Color accent2 = _appliedPalette.Accent;
		if (_forceThemeRefresh || Math.Abs(accent.R - accent2.R) + Math.Abs(accent.G - accent2.G) + Math.Abs(accent.B - accent2.B) >= 5)
		{
			_forceThemeRefresh = false;
			_appliedPalette = palette;
			System.Windows.Media.Color color = LyricsTextColorMode.Primary(EffectiveLyricsColor, palette, _settings.HighContrastLyrics);
			SolidColorBrush solidColorBrush = new SolidColorBrush(color);
			solidColorBrush.Freeze();
			System.Windows.Media.Color muted = LyricsTextColorMode.Secondary(EffectiveLyricsColor, palette, _settings.HighContrastLyrics);
			if (LyricsAtmosphere.Background is SolidColorBrush solidColorBrush2)
			{
				solidColorBrush2.Color = palette.Accent;
			}
			if (LyricsAtmosphereSecondary.Background is SolidColorBrush solidColorBrush3)
			{
				solidColorBrush3.Color = palette.Secondary;
			}
			PlainLyricsText.Foreground = solidColorBrush;
			_lyricMotion.ApplyTheme(LyricsTextColorMode.IsManual(EffectiveLyricsColor) ? color : palette.Accent, color, muted);
            _lyricMotion.ConfigureBlack(EffectiveInk(),palette.Accent);
		}
	}

	internal static double FrameBudgetForProfile(string profile, bool fullyOccluded, bool userEnabledAutopilot)
	{
		double num;
		switch (profile)
		{
		case "Ultra Light":
			num = 33.333333333333336;
			break;
		case "Balanced":
			num = 16.666666666666668;
			break;
		case "High Refresh":
			num = 5.555555555555555;
			break;
		case "Smooth":
		case "Cinematic":
			num = 8.333333333333334;
			break;
		default:
			num = 8.333333333333334;
			break;
		}
		double num2 = num;
		if (!(userEnabledAutopilot & fullyOccluded))
		{
			return num2;
		}
		return Math.Max(num2, 50.0);
	}

	private void StartFrameUpdates()
	{
		_frameScheduler.Reset();
		_lastTime = _clock.Elapsed.TotalSeconds;
        _decorationScheduler.Reset();
        _framePacing.Reset();
		if (!_renderSubscribed)
		{
			CompositionTarget.Rendering += RenderTick;
			_renderSubscribed = true;
		}
	}

	private void StopFrameUpdates()
	{
		if (_renderSubscribed)
		{
			CompositionTarget.Rendering -= RenderTick;
			_renderSubscribed = false;
			_frameScheduler.Reset();
			_framePacing.Reset();
		}
	}

	private void RenderTick(object? sender, EventArgs e)
	{
		if (!IsVisible || _closing)
		{
			return;
		}
		double totalSeconds = _clock.Elapsed.TotalSeconds;
		if (_playing && !_audio.Available && totalSeconds - _lastAudioRetry > 5.0)
		{
			_lastAudioRetry = totalSeconds;
			_audio.Stop();
			_audio.Start();
		}
		if (totalSeconds - _lastOcclusionProbe > 0.85)
		{
			_lastOcclusionProbe = totalSeconds;
			_fullyOccluded = _desktop.IsFullyOccluded();
            if(_settings.OmniAutomaticAi && _settings.OmniEnabled && _settings.GenesisEnabled && _playing &&
                _lastTrack!=null && _lyricsCancellation!=null && _omniJob==null && _omniIdentity==_displayKey &&
                DateTimeOffset.UtcNow>=_omniRetryAfter && _omniRetryAfter!=DateTimeOffset.MaxValue &&
                OmniQuality.Rank(_lyricResult)<2 && !_fullscreenActive)
                BackgroundTask.Observe(TryOmniUpgradeAsync(_lastTrack,_displayKey,_lyricsCancellation.Token));
            if (_settings.SmartBackgroundContrast && _settings.LyricsTextColor=="Auto" && !_settings.HighContrastLyrics && !_fullyOccluded)
            {
                if (_smartContrast.Sample(new WindowInteropHelper(this).Handle)) _forceThemeRefresh=true;
            }
            else if (_smartContrast.Reset()) _forceThemeRefresh=true;
            _fullscreenActive = _settings.GamingMode && DisplayProbe.FullscreenForeground();
            if (_settings.RenderProfile == "Adaptive")
                _monitorHz = DisplayProbe.RefreshHz(new System.Windows.Interop.WindowInteropHelper(this).Handle);
		}
		RenderPlan plan = RenderPolicy.Evaluate(_settings.RenderProfile, _fullyOccluded, _settings.PerformanceAutopilot,
            _playing, _settings.GamingMode && _fullscreenActive, _monitorHz, _measuredWorkMs);
        double num = _targetFrameMs = plan.LyricsMs;
        _decorationBudgetMs = plan.DecorationMs;
		if (!_frameScheduler.ShouldUpdate(totalSeconds, num))
		{
			return;
		}
		long workStarted = Stopwatch.GetTimestamp();
        _framePacing.AddFrame(workStarted, num);
        TickChromatic(totalSeconds);
		double dt = Math.Max(0.0, totalSeconds - _lastTime);
		_lastTime = totalSeconds;
		if (dt > 0.25) dt = 0.0; // Reset the animation clock after sleep or a hidden-window stall.
		float[]? array = _audio.Available && _playing ? _audioFrameLevels : null;
        if (_decorationScheduler.ShouldUpdate(totalSeconds, plan.DecorationMs))
        {
            if (_audio.Available && _playing)
		{
			_audio.SnapshotInto(_audioFrameLevels);
			array = _audioFrameLevels;
			if (_settings.AdaptiveVinylTempoEnabled)
			{
				_tempo.Observe(totalSeconds, _audioFrameLevels);
			}
			Vinyl.TargetRotationRpm = ComputeVinylRpm();
		}
		if (_forceThemeRefresh)
		{
			ApplyTheme();
		}
		LyricsAtmosphere.Opacity = (_settings.LyricsAtmosphereEnabled ? (_settings.LyricsAtmosphereStrength * ((_settings.ReducedMotion || !_playing) ? 0.93 : (0.93 + 0.07 * Math.Sin(totalSeconds * 0.72)))) : 0.0);
		LyricsAtmosphereSecondary.Opacity = (_settings.LyricsAtmosphereEnabled ? (_settings.LyricsAtmosphereStrength * 0.6) : 0.0);
		if (_settings.LyricsAtmosphereEnabled && !_settings.ReducedMotion && _playing)
		{
			if (LyricsAtmosphere.RenderTransform is TranslateTransform translateTransform)
			{
				translateTransform.X = 12.0 * Math.Sin(totalSeconds * 0.23);
				translateTransform.Y = 9.0 * Math.Cos(totalSeconds * 0.19);
			}
			if (LyricsAtmosphereSecondary.RenderTransform is TranslateTransform translateTransform2)
			{
				translateTransform2.X = 15.0 * Math.Cos(totalSeconds * 0.17);
				translateTransform2.Y = 11.0 * Math.Sin(totalSeconds * 0.21);
			}
		}
        }
		// Rotation follows the main render cadence even when decorative work is
		// throttled; the latest audio snapshot remains safe to reuse between updates.
		Vinyl.Tick(dt, array);
        if (_forceThemeRefresh) ApplyTheme();
        UpdatePlainReader(dt);
		UpdateLyrics();
        double workMs = Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds;
        _measuredWorkMs = _measuredWorkMs == 0 ? workMs : _measuredWorkMs * .95 + workMs * .05;
        if (_v6CaptureMode && !_v6CaptureTaken && LyricsRendererVisible)
		{
			CaptureV6LyricsPreview();
		}
		if (!_diagnostics || !(totalSeconds - _lastDiagnostic > 2.0))
		{
			return;
		}
		_lastDiagnostic = totalSeconds;
		FramePacingSample sample = _framePacing.GetSample();
		try
		{
			string diagnostic = $"SpotifyPlaying={_playing}; LoopbackAvailable={_audio.Available}; Peak={array?.Max():F4}; AudioRms={_audio.LastRms:F5}; AudioGain={_audio.NormalizationGain:F1}; VinylRenderMs={Vinyl.LastRenderMs:F2}; GrooveCount={Vinyl.GrooveCount}; VinylQuality={Vinyl.Quality}; FullyOccluded={_fullyOccluded}; ClockValid={_media.Clock.Valid}; ClockSec={_media.Clock.Estimated()?.TotalSeconds:F2}; DurationSec={_media.Clock.Duration.TotalSeconds:F0}; LyricsCount={_lines.Count}; WordSyncedLines={Enumerable.Count(_lines, (LyricLine x) =>
			{
				IReadOnlyList<LyricWord>? words = x.Words;
				return words != null && words.Count > 0;
			})}; ClockSampleAgeMs={_media.Clock.SampleAgeMs:F1}; ClockErrorMs={_media.Clock.LastErrorMs:F1}; PollMs={_media.LastPollMs:F1}; MetadataMs={_media.LastMetadataQueryMs:F1}; RecognizeMs={_media.LastRecognitionDelayMs:F1}; LyricsReadyMs={_lastLyricsReadyMs:F1}; LookupMs={_lyricsService.LastLookupMs:F1}; CacheHit={_lyricsService.LastCacheHit}; LyricsProvider={_lyricResult.Source}; LyricsQuality={_lyricResult.Quality}; ProviderRequests={_lyricsService.LastProviderAttempts}; LyricsOffsetMs={_syncSettings.EffectiveMs(_songKey, _deviceKey)}; TextVisible={TitleRegion.Visibility == Visibility.Visible}; ActualLyricsVisible={LyricsRendererVisible}; PlainChars={PlainLyricsText.Text.Length}; ActiveChars={_lyricMotion.ActiveText.Length}; LyricsStage={_lyricsPipelineState}; RetryAttempts={_lyricsRecoveryAttempts}; NextRetry={_lyricsNextRetryAt?.ToString("HH:mm:ss") ?? "none"}; Palette={Vinyl.CurrentPalette.Accent}; FPSIntervalMs={_targetFrameMs:F2}; FrameMeanMs={sample.MeanMs:F2}; FrameP95Ms={sample.P95Ms:F2}; FrameP99Ms={sample.P99Ms:F2}; FrameMaxMs={sample.MaxMs:F2}; FrameSampleCount={_framePacing.Count}; EstimatedFrameMisses={_framePacing.EstimatedMisses}";
            QueueDiagnostic(diagnostic);
		}
		catch
		{
		}
	}

	private void QueueDiagnostic(string snapshot)
    {
        if (Interlocked.CompareExchange(ref _diagnosticWritePending, 1, 0) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.DirectoryPath);
                string path = Path.Combine(SettingsStore.DirectoryPath, "test-status.txt");
                string temp = path + ".tmp";
                File.WriteAllText(temp, snapshot);
                File.Move(temp, path, true);
            }
            catch (Exception ex) { SettingsStore.Log(ex); }
            finally { Interlocked.Exchange(ref _diagnosticWritePending, 0); }
        });
    }

    private void CaptureV6LyricsPreview()
	{
		if (_v6CaptureTaken || TitleRegion.ActualWidth < 200.0 || TitleRegion.ActualHeight < 80.0)
		{
			return;
		}
		_v6CaptureTaken = true;
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
		{
			try
			{
				int num = (int)Math.Ceiling(TitleRegion.ActualWidth);
				int num2 = (int)Math.Ceiling(TitleRegion.ActualHeight);
				RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(num, num2, 96.0, 96.0, PixelFormats.Pbgra32);
				DrawingVisual drawingVisual = new DrawingVisual();
				using (DrawingContext drawingContext = drawingVisual.RenderOpen())
				{
					VisualBrush brush = new VisualBrush(TitleRegion);
					drawingContext.DrawRectangle(brush, null, new Rect(0.0, 0.0, num, num2));
				}
				renderTargetBitmap.Render(drawingVisual);
				PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder
				{
					Frames = { BitmapFrame.Create(renderTargetBitmap) }
				};
				Directory.CreateDirectory(SettingsStore.DirectoryPath);
				using FileStream stream = File.Create(Path.Combine(SettingsStore.DirectoryPath, "v6-live-lyrics-preview.png"));
				pngBitmapEncoder.Save(stream);
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
			}
		}));
	}

	private void Vinyl_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (!_settings.PositionLocked && (_moveMode || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
		{
			_moveMode = false;
			Cursor = System.Windows.Input.Cursors.Arrow;
			try
			{
				DragMove();
				SavePlacement();
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
			}
			e.Handled = true;
		}
	}

	private async void Vinyl_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		if (e.Handled || _moveMode || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
		{
			return;
		}
		try
		{
			await _media.Toggle();
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private void TitleRegion_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (!_settings.PositionLocked && (_moveMode || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
		{
			_moveMode = false;
			try
			{
				DragMove();
				SavePlacement();
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
			}
			e.Handled = true;
		}
	}

	private void Vinyl_MouseWheel(object sender, MouseWheelEventArgs e)
	{
		if (!_media.ChangeSpotifyVolume((e.Delta > 0) ? 0.05f : (-0.05f)))
		{
			NotifyUnavailable();
		}
		e.Handled = true;
	}

	private void NotifyUnavailable()
	{
		_tray.ShowBalloonTip(1500, "Charli Vision", "Spotify-Lautstärke nicht verfügbar. Windows-Lautstärke wurde nicht verändert.", ToolTipIcon.Info);
	}

	private void Vinyl_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
	{
		OpenSettings();
		e.Handled = true;
	}

	private System.Windows.Controls.ContextMenu BuildMenu()
	{
		System.Windows.Controls.ContextMenu menu = new System.Windows.Controls.ContextMenu
		{
			Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 19, 21)),
			Foreground = System.Windows.Media.Brushes.White,
			BorderBrush = new SolidColorBrush(Vinyl.CurrentPalette.Accent)
		};
		Add("▶  Wiedergabe / Pause", () =>
		{
			BackgroundTask.Observe(SafeMedia(_media.Toggle));
		});
		Add("⏭  Nächster Titel", () =>
		{
			BackgroundTask.Observe(SafeMedia(_media.Next));
		});
		Add("⏮  Vorheriger Titel", () =>
		{
			BackgroundTask.Observe(SafeMedia(_media.Previous));
		});
		menu.Items.Add(new Separator());
		Add("Lautstärke +", () =>
		{
			if (!_media.ChangeSpotifyVolume(0.05f))
			{
				NotifyUnavailable();
			}
		});
		Add("Lautstärke −", () =>
		{
			if (!_media.ChangeSpotifyVolume(-0.05f))
			{
				NotifyUnavailable();
			}
		});
		Add("Stummschalten", () =>
		{
			if (!_media.ChangeSpotifyVolume(0f, toggleMute: true))
			{
				NotifyUnavailable();
			}
		});
		menu.Items.Add(new Separator());
		System.Windows.Controls.MenuItem lyricsMenu = new System.Windows.Controls.MenuItem
		{
			Header = $"Lyrics & Suche — {_lyricResult.Source} ({_lyricResult.Quality})",
			Foreground = System.Windows.Media.Brushes.White
		};
		menu.Items.Add(lyricsMenu);
		AddLyricsAction("Automatisch suchen", ToggleLyricsAuto, _settings.AutoLyricsSearch);
		AddLyricsAction("Nur-Lesetext anzeigen (ohne Synchronisierung)", () =>
		{
			_settings.PlainLyricsReader = !_settings.PlainLyricsReader;
			SavePlacement();
			if (_lyricResult.Quality == "Plain")
			{
				ShowPlainLyrics();
			}
		}, _settings.PlainLyricsReader);
		AddLyricsAction("Erneut im Internet suchen", () =>
		{
			BackgroundTask.Observe(ManualSearchAsync());
		});
		AddLyricsAction("Alternative LRCLIB-Versionen suchen", () =>
		{
			BackgroundTask.Observe(SearchAlternativesAsync());
		});
		AddLyricsAction("Eigene LRC/TXT-Datei importieren", ImportOwnLrc);
		if (_lyricsService.Library.HasImport(_songKey))
		{
			AddLyricsAction("Eigenen Import entfernen", RemoveOwnLrc);
		}
		IReadOnlyList<LyricAlternative> readOnlyList = _lyricsService.Alternatives(_songKey);
		if (readOnlyList.Count > 0)
		{
			System.Windows.Controls.MenuItem menuItem = new System.Windows.Controls.MenuItem
			{
				Header = $"Andere passende LRCLIB-Versionen ({readOnlyList.Count})",
				Foreground = System.Windows.Media.Brushes.White
			};
			lyricsMenu.Items.Add(menuItem);
			foreach (LyricAlternative item in readOnlyList.Take(12))
			{
				int id = item.Id;
				string text = $"{item.Quality} · {item.Title} · {item.Album} · {item.Duration:F0}s";
				if (text.Length > 95)
				{
					text = text.Substring(0, 95) + "…";
				}
				System.Windows.Controls.MenuItem menuItem2 = new System.Windows.Controls.MenuItem
				{
					Header = text,
					Foreground = System.Windows.Media.Brushes.White
				};
				menuItem2.Click += (object _, RoutedEventArgs _) =>
				{
					BackgroundTask.Observe(ChooseLyricsAsync(id));
				};
				menuItem.Items.Add(menuItem2);
			}
			if (_lyricsService.Library.SelectedId(_songKey) > 0)
			{
				AddLyricsAction("Manuelle Auswahl zurücksetzen", () =>
				{
					_lyricsService.Library.RemoveSelection(_songKey);
					BackgroundTask.Observe(ManualSearchAsync());
				});
			}
		}
		lyricsMenu.Items.Add(new Separator());
		lyricsMenu.Items.Add(new System.Windows.Controls.MenuItem
		{
			Header = "Status: " + _lyricResult.Status,
			IsEnabled = false
		});
		menu.Items.Add(new Separator());
		System.Windows.Controls.MenuItem menuItem3 = new System.Windows.Controls.MenuItem
		{
			Header = $"Lyrics-Synchronisation (gesamt {_syncSettings.EffectiveMs(_songKey, _deviceKey):+0;-0;0} ms)",
			Foreground = System.Windows.Media.Brushes.White
		};
		menu.Items.Add(menuItem3);
		System.Windows.Controls.MenuItem newItem = new System.Windows.Controls.MenuItem
		{
			Header = "+ früher / − später",
			IsEnabled = false
		};
		menuItem3.Items.Add(newItem);
		System.Windows.Controls.MenuItem menuItem4 = new System.Windows.Controls.MenuItem
		{
			Header = $"Dieser Song ({_syncSettings.SongMs(_songKey):+0;-0;0} ms)",
			Foreground = System.Windows.Media.Brushes.White
		};
		menuItem3.Items.Add(menuItem4);
		int[] array = new int[3] { 50, 100, 500 };
		foreach (int num2 in array)
		{
			int delta = num2;
			OffsetItem(menuItem4.Items, $"+{delta} ms früher", () =>
			{
				_syncSettings.AdjustSong(_songKey, delta);
			});
			OffsetItem(menuItem4.Items, $"−{delta} ms später", () =>
			{
				_syncSettings.AdjustSong(_songKey, -delta);
			});
		}
		OffsetItem(menuItem4.Items, "Song-Offset zurücksetzen", () =>
		{
			_syncSettings.ResetSong(_songKey);
		});
		System.Windows.Controls.MenuItem menuItem5 = new System.Windows.Controls.MenuItem
		{
			Header = $"Global ({_syncSettings.GlobalMs:+0;-0;0} ms)",
			Foreground = System.Windows.Media.Brushes.White
		};
		menuItem3.Items.Add(menuItem5);
		array = new int[3] { 50, 100, 500 };
		foreach (int num3 in array)
		{
			int delta2 = num3;
			OffsetItem(menuItem5.Items, $"+{delta2} ms früher", () =>
			{
				_syncSettings.AdjustGlobal(delta2);
			});
			OffsetItem(menuItem5.Items, $"−{delta2} ms später", () =>
			{
				_syncSettings.AdjustGlobal(-delta2);
			});
		}
		OffsetItem(menuItem5.Items, "Global zurücksetzen", _syncSettings.ResetGlobal);
		if (_deviceKey != null)
		{
			System.Windows.Controls.MenuItem menuItem6 = new System.Windows.Controls.MenuItem
			{
				Header = $"Audiogerät ({_syncSettings.DeviceMs(_deviceKey):+0;-0;0} ms)",
				Foreground = System.Windows.Media.Brushes.White
			};
			menuItem3.Items.Add(menuItem6);
			array = new int[3] { 50, 100, 500 };
			foreach (int num4 in array)
			{
				int delta3 = num4;
				OffsetItem(menuItem6.Items, $"+{delta3} ms früher", () =>
				{
					_syncSettings.AdjustDevice(_deviceKey, delta3);
				});
				OffsetItem(menuItem6.Items, $"−{delta3} ms später", () =>
				{
					_syncSettings.AdjustDevice(_deviceKey, -delta3);
				});
			}
			OffsetItem(menuItem6.Items, "Gerät zurücksetzen", () =>
			{
				_syncSettings.ResetDevice(_deviceKey);
			});
		}
		Add("Sync-Diagnose kopieren", () =>
		{
			try
			{
				System.Windows.Clipboard.SetText($"Clock={_media.Clock.Estimated()?.TotalSeconds:F2}s; TimestampAge={_media.Clock.SampleAgeMs:F1}ms; ClockCorrection={_media.Clock.LastErrorMs:F1}ms; LyricsOffset={_syncSettings.EffectiveMs(_songKey, _deviceKey)}ms; Line={_activeLyricIndex}; SongRecognition={_media.LastRecognitionDelayMs:F1}ms; LyricsLoad={_lastLyricsReadyMs:F1}ms; LyricsLookup={_lyricsService.LastLookupMs:F1}ms");
			}
			catch (Exception exception)
			{
				SettingsStore.Log(exception);
			}
		});
		menu.Items.Add(new Separator());
		Add("Position verschieben (nächster Linksklick)", () =>
		{
			_moveMode = true;
			Cursor = System.Windows.Input.Cursors.SizeAll;
		});
		Add("Größe: 75 %", () =>
		{
			SetScale(0.75);
		});
		Add("Größe: 100 %", () =>
		{
			SetScale(1.0);
		});
		Add("Größe: 125 %", () =>
		{
			SetScale(1.25);
		});
		Add("Bewegungen reduzieren", () =>
		{
			_settings.ReducedMotion = !_settings.ReducedMotion;
			ApplyControlSettings();
			SavePlacement();
		}, _settings.ReducedMotion);
		System.Windows.Controls.MenuItem menuItem7 = new System.Windows.Controls.MenuItem
		{
			Header = "Animationsprofil",
			Foreground = System.Windows.Media.Brushes.White
		};
		menu.Items.Add(menuItem7);
		string[] array2 = new string[5] { "Ultra Light", "Balanced", "Smooth", "High Refresh", "Cinematic" };
		foreach (string text2 in array2)
		{
			string value = text2;
			System.Windows.Controls.MenuItem menuItem8 = new System.Windows.Controls.MenuItem
			{
				Header = value,
				IsCheckable = true,
				IsChecked = (_settings.RenderProfile == value),
				Foreground = System.Windows.Media.Brushes.White
			};
			menuItem8.Click += (object _, RoutedEventArgs _) =>
			{
				_settings.RenderProfile = value;
				SavePlacement();
			};
			menuItem7.Items.Add(menuItem8);
		}
		System.Windows.Controls.MenuItem menuItem9 = new System.Windows.Controls.MenuItem
		{
			Header = "Vinyl-Qualität",
			Foreground = System.Windows.Media.Brushes.White
		};
		menu.Items.Add(menuItem9);
		(VinylQuality, string)[] array3 = new (VinylQuality, string)[3]
		{
			(VinylQuality.UltraLight, "Ultra Light"),
			(VinylQuality.Balanced, "Balanced"),
			(VinylQuality.Cinematic, "Cinematic")
		};
		foreach ((VinylQuality, string) tuple in array3)
		{
			(VinylQuality, string) choice = tuple;
			System.Windows.Controls.MenuItem menuItem10 = new System.Windows.Controls.MenuItem
			{
				Header = choice.Item2,
				Foreground = System.Windows.Media.Brushes.White,
				IsCheckable = true,
				IsChecked = (Vinyl.Quality == choice.Item1)
			};
			menuItem10.Click += (object _, RoutedEventArgs _) =>
			{
				Vinyl.SetQuality(choice.Item1);
				_settings.VinylQuality = choice.Item1.ToString();
				SavePlacement();
			};
			menuItem9.Items.Add(menuItem10);
		}
		Add("Albumcover dreht mit", () =>
		{
			Vinyl.CoverRotates = !Vinyl.CoverRotates;
			_settings.CoverRotates = Vinyl.CoverRotates;
			Vinyl.InvalidateVisual();
			SavePlacement();
		}, _settings.CoverRotates);
		Add("Mit Windows starten", ToggleAutoStart, _settings.AutoStart);
		Add("Klickdurchlässig (Tray zur Steuerung)", ToggleClickThrough, _settings.ClickThrough);
		menu.Items.Add(new Separator());
		Add("Overlay ausblenden", HideOverlay);
		Add("Charli Vision beenden", Close);
		return menu;
		void Add(string title, Action action, bool? check = null)
		{
			System.Windows.Controls.MenuItem menuItem11 = new System.Windows.Controls.MenuItem
			{
				Header = title,
				Foreground = System.Windows.Media.Brushes.White
			};
			if (check.HasValue)
			{
				menuItem11.IsCheckable = true;
				menuItem11.IsChecked = check.Value;
			}
			menuItem11.Click += (object _, RoutedEventArgs _) =>
			{
				action();
			};
			menu.Items.Add(menuItem11);
		}
		void AddLyricsAction(string title, Action run, bool? selected = null)
		{
			System.Windows.Controls.MenuItem menuItem11 = new System.Windows.Controls.MenuItem
			{
				Header = title,
				Foreground = System.Windows.Media.Brushes.White
			};
			if (selected.HasValue)
			{
				menuItem11.IsCheckable = true;
				menuItem11.IsChecked = selected.Value;
			}
			menuItem11.Click += (object _, RoutedEventArgs _) =>
			{
				run();
			};
			lyricsMenu.Items.Add(menuItem11);
		}
		void OffsetItem(ItemCollection entries, string label, Action action)
		{
			System.Windows.Controls.MenuItem menuItem11 = new System.Windows.Controls.MenuItem
			{
				Header = label,
				Foreground = System.Windows.Media.Brushes.White
			};
			menuItem11.Click += (object _, RoutedEventArgs _) =>
			{
				action();
				_activeLyricIndex = -100;
				UpdateLyrics();
			};
			entries.Add(menuItem11);
		}
	}

	internal void OpenSettings()
	{
		if (_closing || _hotkeys == null)
		{
			return;
		}
		if (_glassMenu != null)
		{
			_glassMenu.ActivateMenu();
			return;
		}
		System.Drawing.Point position = System.Windows.Forms.Cursor.Position;
		GlassMenuWindow glassMenuWindow = (_glassMenu = new GlassMenuWindow(this, _settings, _hotkeys, new System.Windows.Point(position.X, position.Y)));
		glassMenuWindow.Closed += (object? _, EventArgs _) =>
		{
			_glassMenu = null;
		};
		glassMenuWindow.Show();
		glassMenuWindow.Activate();
	}

	internal void OpenAdvancedSettings(string section = "Playback")
	{
		if (_closing)
		{
			return;
		}
		if (_settingsWindow != null)
		{
			if (_settingsWindow.WindowState == WindowState.Minimized)
			{
				_settingsWindow.WindowState = WindowState.Normal;
			}
			_settingsWindow.Show();
			_settingsWindow.Activate();
			_settingsWindow.NavigateTo(section);
		}
		else if (_hotkeys != null)
		{
			SettingsWindow settingsWindow = (_settingsWindow = new SettingsWindow(this, _settings, _hotkeys));
			settingsWindow.Closed += (object? _, EventArgs _) =>
			{
				_settingsWindow = null;
			};
			settingsWindow.Show();
			settingsWindow.Activate();
			settingsWindow.NavigateTo(section);
		}
	}

	internal void PreviewSettingsSection(string section)
	{
		_settingsWindow?.NavigateTo(section);
	}

	internal void CaptureGlassPreview()
	{
		_glassMenu?.SavePreview(Path.Combine(SettingsStore.DirectoryPath, "glass-preview.png"));
	}

	internal void CaptureSettingsPreview()
	{
		_settingsWindow?.SavePreview(Path.Combine(SettingsStore.DirectoryPath, "chromatic-settings-preview.png"));
	}

	internal void CaptureGlassSyncPreview()
	{
		_glassMenu?.CaptureSyncPreview(Path.Combine(SettingsStore.DirectoryPath, "glass-sync-preview.png"));
	}

	internal double ComputeVinylRpm()
	{
		double num = Math.Clamp(_settings.VinylBaseRpm, 24.0, 52.0);
		if (!_settings.AdaptiveVinylTempoEnabled || !_tempo.EstimatedBpm.HasValue)
		{
			return num;
		}
		double num2 = MusicTempoEstimator.TargetRpm(_tempo.EstimatedBpm) - 33.333;
		return Math.Clamp(num + num2, 24.0, 52.0);
	}

	internal void ApplyControlSettings()
	{
        _lyricsService.ConfigureDiskCache(_settings.LyricsCacheLimitMb, _settings.LyricsCacheDays);
		Vinyl.TargetRotationRpm = ComputeVinylRpm();
		Vinyl.CoverRotates = _settings.CoverRotates;
		Vinyl.CenterTransparent = _settings.VinylCenterTransparent;
		Vinyl.RotationEnabled = _settings.VinylRotationEnabled;
		Vinyl.SmoothingFactor = _settings.AudioSmoothing;
        bool hyperPulse = _settings.HyperPulseEnabled && !_settings.ReducedMotion;
        Vinyl.HyperPulseEnabled = hyperPulse;
        _audio.HyperPulseEnabled = hyperPulse;
		_audio.Sensitivity = _settings.AudioSensitivity;
		string selectedLyricsColor = LyricsTextColorMode.Normalize(_settings.LyricsTextColor);
        _lyricMotion.ConfigureBlack(EffectiveInk(),_chromatic.Tokens.Palette.Accent);
		if (_lastHighContrast != _settings.HighContrastLyrics || _lastLyricsTextColor != selectedLyricsColor)
		{
			_lastHighContrast = _settings.HighContrastLyrics;
			_lastLyricsTextColor = selectedLyricsColor;
			_forceThemeRefresh = true;
            ApplyTheme();
		}
		if (Enum.TryParse<VinylQuality>(_settings.VinylQuality, ignoreCase: true, out var result))
		{
			Vinyl.SetQuality(result);
		}
		if (Math.Abs(Width - 1080.0 * _settings.Scale) > 0.5)
		{
			Width = 1080.0 * _settings.Scale;
		}
		if (Math.Abs(Height - 480.0 * _settings.Scale) > 0.5)
		{
			Height = 480.0 * _settings.Scale;
		}
		double num = Math.Min(460.0, 450.0 * _settings.VinylScale);
		Vinyl.Width = num;
		Vinyl.Height = num;
		TitleRegion.Margin = new Thickness(12.0 + _settings.LyricsSpacing, 14.0, 32.0, 14.0);
		if (_colorModeWasEnabled != _settings.AlbumColorsEnabled)
		{
			_colorModeWasEnabled = _settings.AlbumColorsEnabled;
			SetChromaticTarget(_settings.AlbumColorsEnabled ? _lastAlbumPalette : AlbumPalette.Neutral);
		}
		bool num2 = ConfigureLyricMotion() || Math.Abs(_lastRenderedLyricsScale - _settings.LyricsScale) > 0.001 || _lastRenderedReducedMotion != _settings.ReducedMotion;
		_lastRenderedLyricsScale = _settings.LyricsScale;
		_lastRenderedReducedMotion = _settings.ReducedMotion;
		if (num2 || _activeLyricIndex == -100)
		{
			_activeLyricIndex = -100;
			if (_lines.Count > 0)
			{
				UpdateLyrics();
			}
		}
	}

	internal void ExecuteAction(VisionAction action)
	{
		if (_closing)
		{
			return;
		}
		switch (action)
		{
		case VisionAction.PlayPause:
			BackgroundTask.Observe(SafeMedia(_media.Toggle));
			break;
		case VisionAction.Next:
			BackgroundTask.Observe(SafeMedia(_media.Next));
			break;
		case VisionAction.Previous:
			BackgroundTask.Observe(SafeMedia(_media.Previous));
			break;
		case VisionAction.VolumeUp:
			if (!_media.ChangeSpotifyVolume(0.05f))
			{
				NotifyUnavailable();
			}
			break;
		case VisionAction.VolumeDown:
			if (!_media.ChangeSpotifyVolume(-0.05f))
			{
				NotifyUnavailable();
			}
			break;
		case VisionAction.Mute:
			if (!_media.ChangeSpotifyVolume(0f, toggleMute: true))
			{
				NotifyUnavailable();
			}
			break;
		case VisionAction.LyricsEarlier:
			AdjustLyrics("Song", 50);
			break;
		case VisionAction.LyricsLater:
			AdjustLyrics("Song", -50);
			break;
		case VisionAction.ToggleOverlay:
			if (IsVisible)
			{
				HideOverlay();
			}
			else
			{
				ShowOverlay();
			}
			break;
		case VisionAction.OpenSettings:
			OpenSettings();
			break;
		case VisionAction.PositionMode:
			ShowOverlay();
			PrepareMove();
			break;
		case VisionAction.CycleProfile:
		{
			string[] array = new string[] { "Balanced", "Smooth", "High Refresh", "Adaptive", "Cinematic", "Ultra Light" };
			int num = Array.IndexOf(array, _settings.RenderProfile);
			_settings.RenderProfile = array[(num + 1) % array.Length];
			SavePlacement();
			break;
		}
		}
	}

	internal LiveAcceptanceSample CaptureLiveAcceptanceSample()
    {
        var sample=_framePacing.GetSample();
        // The overlay deliberately does not take keyboard focus. Focus is not a
        // reliable visibility test while a user works in Spotify or another app.
        return new LiveAcceptanceSample(_playing,IsVisible && WindowState!=WindowState.Minimized,
            _media.Clock.Valid,LyricsRendererVisible,_songKey,_lyricResult.Quality,
            _media.Clock.LastErrorMs,sample.P95Ms,sample.P99Ms,sample.Samples,_measuredWorkMs,_lyricsPipelineState,_lyricResult.Source,_lyricsService.LastProviderAttempts);
    }

    internal string GetLiveDiagnostics()
	{
		FramePacingSample sample = _framePacing.GetSample();
		using Process process = Process.GetCurrentProcess();
		string value = ((sample.Samples >= 20) ? $"WPF-Update-Intervall: Ø {sample.MeanMs:F1} ms | P95 {sample.P95Ms:F1} ms | P99 {sample.P99Ms:F1} ms ({sample.Samples} Samples, geschätzte Budgetausfälle {sample.EstimatedMisses})" : "WPF-Framezeiten: nicht messbar – Overlay verdeckt, pausiert oder zu wenige Samples");
		return $"Spotify: {((_lastTrack is null) ? "keine Sitzung" : (_playing ? "Wiedergabe" : "Pause"))}\nPlayback-Clock: {(_media.Clock.Valid ? "gültig" : "nicht verfügbar")}, Abweichung {_media.Clock.LastErrorMs:F1} ms\nLyrics: {_lyricResult.Quality} · {_lyricResult.Source} · {_lines.Count} Zeilen\nAudio-Loopback: {(_audio.Available ? "aktiv" : "inaktiv")} · RMS {_audio.LastRms:F5}\nVinyl-Renderaufruf: {Vinyl.LastRenderMs:F3} ms · {Vinyl.Quality}\n{value}\nRAM: {(double)process.WorkingSet64 / 1048576.0:F1} MB · Monitore: {Screen.AllScreens.Length}\nZiel: {_settings.RenderProfile} / {_targetFrameMs:F2} ms | Dekoration: {_decorationBudgetMs:F2} ms | UI-Arbeit: {_measuredWorkMs:F2} ms\nGaming: {(_settings.GamingMode && _fullscreenActive ? "aktiv" : "inaktiv")}\nWPF-Zeiten sind keine GPU-Present-Zeitstempel.";
	}

	internal int SyncOffset(string scope)
	{
		if (!(scope == "Global"))
		{
			if (scope == "Gerät")
			{
				return _syncSettings.DeviceMs(_deviceKey);
			}
			return _syncSettings.SongMs(_songKey);
		}
		return _syncSettings.GlobalMs;
	}

	internal void AdjustLyrics(string scope, int milliseconds)
	{
		if (!(scope == "Global"))
		{
			if (scope == "Gerät")
			{
				_syncSettings.AdjustDevice(_deviceKey, milliseconds);
			}
			else
			{
				_syncSettings.AdjustSong(_songKey, milliseconds);
			}
		}
		else
		{
			_syncSettings.AdjustGlobal(milliseconds);
		}
		_activeLyricIndex = -100;
		UpdateLyrics();
	}

	internal void ResetLyrics(string scope)
	{
		if (!(scope == "Global"))
		{
			if (scope == "Gerät")
			{
				_syncSettings.ResetDevice(_deviceKey);
			}
			else
			{
				_syncSettings.ResetSong(_songKey);
			}
		}
		else
		{
			_syncSettings.ResetGlobal();
		}
		_activeLyricIndex = -100;
		UpdateLyrics();
	}

	internal void SetLyricsAuto(bool enabled)
	{
		if (_settings.AutoLyricsSearch != enabled)
		{
			ToggleLyricsAuto();
		}
	}

	internal void SetPlainReader(bool enabled)
	{
		_settings.PlainLyricsReader = enabled;
		SettingsStore.Save(_settings);
		if (_lyricResult.Quality == "Plain")
		{
			if (enabled)
			{
				ShowPlainLyrics();
			}
			else
			{
				ClearLyrics();
			}
		}
	}

	internal void RescanLyrics()
	{
		BackgroundTask.Observe(ManualSearchAsync());
	}

	internal void SearchLyricVersions()
	{
		BackgroundTask.Observe(SearchAlternativesAsync());
	}

	internal void ImportLyrics()
	{
		ImportOwnLrc();
	}

	internal void SetClickThrough(bool enabled)
	{
		if (_settings.ClickThrough != enabled)
		{
			ToggleClickThrough();
		}
	}

	internal void SetAutoStart(bool enabled)
	{
		if (_settings.AutoStart != enabled)
		{
			ToggleAutoStart();
		}
	}

	internal void PrepareMove()
	{
		if (!_settings.PositionLocked)
		{
			_moveMode = true;
			Cursor = System.Windows.Input.Cursors.SizeAll;
		}
	}

	internal void MoveToMonitor(int index)
    {
        Screen[] screens=Screen.AllScreens;
        if (index<0 || index>=screens.Length) return;
        RememberMonitorPlacement();
        var screen=screens[index];
        var pos=_settings.MonitorPositions.GetValueOrDefault(screen.DeviceName) ?? new MonitorPlacement(.5,.5);
        if (DesktopGeometry.Move(new WindowInteropHelper(this).Handle,screen,Width,Height,pos.X,pos.Y))
        {
            _placementSaveTimer.Stop(); _placementSaveTimer.Start();
            _desktop.QueuePlacement();
        }
    }

    private void RememberMonitorPlacement()
    {
        nint hwnd=new WindowInteropHelper(this).Handle;
        if (DesktopGeometry.Bounds(hwnd) is not Rectangle bounds || bounds.Width<=0 || bounds.Height<=0) return;
        Screen screen=Screen.FromHandle(hwnd);
        if (!DesktopGeometry.SufficientlyVisible(bounds,new[]{screen})) return;
        var pos=DesktopGeometry.Relative(screen.WorkingArea,bounds);
        _settings.MonitorPositions[screen.DeviceName]=new MonitorPlacement(pos.X,pos.Y);
    }

    private void OnDisplaySettingsChanged(object? sender,EventArgs e)
    {
        if(_closing || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(() =>
        {
            if(_closing) return;
            var screens=Screen.AllScreens;
            nint hwnd=new WindowInteropHelper(this).Handle;
            if (screens.Length>0 && DesktopGeometry.Bounds(hwnd) is Rectangle bounds && !DesktopGeometry.SufficientlyVisible(bounds,screens))
            {
                var screen=Screen.PrimaryScreen ?? screens[0];
                var pos=_settings.MonitorPositions.GetValueOrDefault(screen.DeviceName) ?? new MonitorPlacement(.5,.5);
                DesktopGeometry.Move(hwnd,screen,Width,Height,pos.X,pos.Y);
            }
            _desktop.QueuePlacement();
        }));
    }

    internal void ShowOverlayFromSettings()
	{
		ShowOverlay();
	}

	internal void HideOverlayFromSettings()
	{
		HideOverlay();
	}

	internal void ExitFromSettings()
	{
		Close();
	}

	internal void CopySyncDiagnostics()
	{
		try
		{
			System.Windows.Clipboard.SetText($"Clock={_media.Clock.Estimated()?.TotalSeconds:F2}s; TimestampAge={_media.Clock.SampleAgeMs:F1}ms; ClockCorrection={_media.Clock.LastErrorMs:F1}ms; LyricsOffset={_syncSettings.EffectiveMs(_songKey, _deviceKey)}ms; Line={_activeLyricIndex}; LyricsProvider={_lyricResult.Source}; LyricsQuality={_lyricResult.Quality}; Lookup={_lyricsService.LastLookupMs:F1}ms");
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private static async Task SafeMedia(Func<Task> command)
	{
		try
		{
			await command();
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private void SetScale(double factor)
	{
		_settings.Scale = factor;
		Width = 1080.0 * factor;
		Height = 480.0 * factor;
		SavePlacement();
	}

	private void ShowOverlay()
	{
		if (WindowState == WindowState.Minimized)
		{
			WindowState = WindowState.Normal;
		}
		Show();
		_settings.ClickThrough = false;
		UpdateWindowStyles();
		if (_playing && !_audio.Running)
		{
			_audio.Start();
		}
		StartFrameUpdates();
		_desktop.QueuePlacement();
	}

	private void HideOverlay()
	{
		_audio.Stop();
		StopFrameUpdates();
		Hide();
	}

	private void ToggleAutoStart()
	{
		try
		{
			using RegistryKey registryKey = Registry.CurrentUser.CreateSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run");
			if (!_settings.AutoStart)
			{
				string? processPath = Environment.ProcessPath;
				if (string.IsNullOrWhiteSpace(processPath) || !processPath.EndsWith("CharliVision.exe", StringComparison.OrdinalIgnoreCase))
				{
					return;
				}
				registryKey?.SetValue("CharliVision", '"' + processPath + '"');
			}
			else
			{
				registryKey?.DeleteValue("CharliVision", throwOnMissingValue: false);
			}
			_settings.AutoStart = !_settings.AutoStart;
			SavePlacement();
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private void ToggleClickThrough()
	{
		_settings.ClickThrough = !_settings.ClickThrough;
		UpdateWindowStyles();
		SavePlacement();
	}

	private void UpdateWindowStyles()
	{
		nint handle = new WindowInteropHelper(this).Handle;
		if (handle != IntPtr.Zero)
		{
			int windowLong = GetWindowLong(handle, -20);
			windowLong |= 0x8080080;
			windowLong = ((!_settings.ClickThrough) ? (windowLong & -33) : (windowLong | 0x20));
			SetWindowLong(handle, -20, windowLong);
		}
	}

	[DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
	private static extern int GetWindowLong(nint hwnd, int index);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
	private static extern int SetWindowLong(nint hwnd, int index, int value);

	private void SavePlacement()
	{
		if (!_closing)
		{
			RememberMonitorPlacement();
            _settings.Left = Left;
			_settings.Top = Top;
			SettingsStore.Save(_settings);
		}
	}

	private async Task EnsureDailyBackupAsync()
    {
        if(Interlocked.CompareExchange(ref _dailyBackupRunning,1,0)!=0)return;
        try
        {
            var token=_dailyBackupCancellation.Token;
            await Task.Run(() =>
            {
                if(VisionDataBackup.IsDailyBackupDue(SettingsStore.DirectoryPath,DateTime.UtcNow))
                    VisionDataBackup.Create(SettingsStore.DirectoryPath,token);
            },token);
        }
        finally { Interlocked.Exchange(ref _dailyBackupRunning,0); }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
	{
		_closing = true;
        _placementSaveTimer.Stop();
        _dailyBackupTimer.Stop(); _dailyBackupCancellation.Cancel();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _chromatic.Changed -= OnChromaticChanged;
        RememberMonitorPlacement();
		_settings.Left = Left;
		_settings.Top = Top;
		SettingsStore.Save(_settings);
		_glassMenu?.Close();
		_settingsWindow?.Close();
		_hotkeys?.Dispose();
		_mediaTimer.Stop();
		StopFrameUpdates();
		_audio.Dispose();
		_media.Dispose();
		_desktop.Dispose();
		_lyricsCancellation?.Cancel();
		_lyricsCancellation?.Dispose();
		_lyricsService.Dispose();
		_tray.Visible = false;
		_tray.Dispose();
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.12.0")]
	internal Delegate _DecompiledDelegate(Type delegateType, string handler)
	{
		return Delegate.CreateDelegate(delegateType, this, handler);
	}
}
