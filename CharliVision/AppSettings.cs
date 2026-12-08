using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CharliVision;

public sealed record MonitorPlacement(double X, double Y);

public sealed class AppSettings
{
	public double? Left { get; set; }

	public double? Top { get; set; }
    public Dictionary<string,MonitorPlacement> MonitorPositions { get; set; } = new();

	public double Scale { get; set; } = 1.0;

	public bool AlwaysOnTop { get; set; }

	public bool ClickThrough { get; set; }

	public bool AutoStart { get; set; }

	public bool AutomaticUpdateChecks { get; set; } = true;
    public bool AutomaticDailyBackup { get; set; }

	public bool ReducedMotion { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool PerformanceAutopilot { get; set; }
    public bool GamingMode { get; set; }
    public int LyricsCacheLimitMb { get; set; } = 100;
    public int LyricsCacheDays { get; set; } = 30;

	public string RenderProfile { get; set; } = "Balanced";

	public string VinylQuality { get; set; } = "Balanced";

	public bool CoverRotates { get; set; } = true;

	public bool AutoLyricsSearch { get; set; } = true;
    public bool GenesisEnabled { get; set; } = true;
    public bool OmniEnabled { get; set; } = true;
    public bool OmniAutomaticAi { get; set; }
    public bool OmniRefreshIndex { get; set; } = true;
    public bool OmniOnlineWordUpgrade { get; set; } = true;
    public bool OmniLrclib { get; set; } = true;
    public bool OmniBetter { get; set; } = true;
    public bool OmniOvh { get; set; } = true;
    public List<string> OmniMusicFolders { get; set; } = new();
    public string OmniLanguage { get; set; } = "auto";
    public bool GenesisTranscriptionEnabled { get; set; } = true;
    public bool GenesisAlignmentEnabled { get; set; } = true;
    public string GenesisProfile { get; set; } = "Balanced";
    public string GenesisModel { get; set; } = "auto";
    public string GenesisDevice { get; set; } = "cpu";
    public int GenesisThreads { get; set; } = 4;
    public bool GenesisGamingProtection { get; set; } = true;
    public bool GenesisUseCache { get; set; } = true;
    public string GenesisSeparation { get; set; } = "auto";

	public bool PlainLyricsReader { get; set; } = true;

	public int LyricsDisplayVersion { get; set; }

	public bool VinylCenterTransparent { get; set; } = true;

	public bool GlobalHotkeysEnabled { get; set; }

	public Dictionary<string, string> Hotkeys { get; set; } = new Dictionary<string, string>();

	public bool AlbumColorsEnabled { get; set; } = true;

	public bool PositionLocked { get; set; }

	public bool VinylRotationEnabled { get; set; } = true;

	public bool AdaptiveVinylTempoEnabled { get; set; } = true;

	public double VinylBaseRpm { get; set; } = 33.333;

	public double VinylScale { get; set; } = 1.0;

	public double LyricsScale { get; set; } = 1.0;

	public string LyricsAnimationMode { get; set; } = "Classic";

	public double LyricsSpacing { get; set; }

    public bool HyperPulseEnabled { get; set; } = true;

	public double AudioSensitivity { get; set; } = 1.0;

	public double AudioSmoothing { get; set; } = 1.0;

	public double LyricsGlow { get; set; } = 0.55;

	public bool HighContrastLyrics { get; set; }
    public bool SmartBackgroundContrast { get; set; }

	public string LyricsTextColor { get; set; } = "Auto";
    public bool BlackInkTransitions { get; set; } = true;
    public double BlackInkAccent { get; set; } = .72;
    public double BlackInkGlow { get; set; } = .38;
    public double BlackInkLift { get; set; } = 1;
    public double BlackInkContrast { get; set; } = .5;
    public bool WhiteInkTransitions { get; set; } = true;
    public double WhiteInkAccent { get; set; } = .80;
    public double WhiteInkGlow { get; set; } = .55;
    public double WhiteInkLift { get; set; } = 1;
    public double WhiteInkContrast { get; set; } = .5;

	public bool LyricsAtmosphereEnabled { get; set; } = true;

	public double LyricsAtmosphereStrength { get; set; } = 0.3;
}
