using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CharliVision;

internal static class VisionProfiles
{
    internal sealed record Profile(string RenderProfile, string VinylQuality, bool ReducedMotion, bool GamingMode,
        bool PerformanceAutopilot, bool AlbumColorsEnabled, string LyricsTextColor, double LyricsScale,
        double VinylScale, double LyricsGlow, double AudioSensitivity, double AudioSmoothing,
        bool LyricsAtmosphereEnabled, double LyricsAtmosphereStrength, bool HighContrastLyrics,
        double VinylBaseRpm, bool AdaptiveVinylTempoEnabled, string? LyricsAnimationMode = null, bool? HyperPulseEnabled = null);
    internal static Profile Capture(AppSettings s) => new(s.RenderProfile, s.VinylQuality, s.ReducedMotion, s.GamingMode,
        s.PerformanceAutopilot, s.AlbumColorsEnabled, s.LyricsTextColor, s.LyricsScale, s.VinylScale,
        s.LyricsGlow, s.AudioSensitivity, s.AudioSmoothing, s.LyricsAtmosphereEnabled, s.LyricsAtmosphereStrength,
        s.HighContrastLyrics, s.VinylBaseRpm, s.AdaptiveVinylTempoEnabled, WordMotionCurve.NormalizeMode(s.LyricsAnimationMode), s.HyperPulseEnabled);
    private static double Limit(double x, double min, double max, double fallback) => double.IsFinite(x) ? Math.Clamp(x,min,max) : fallback;
    internal static void Apply(AppSettings s, Profile p)
    {
        s.RenderProfile = p.RenderProfile is "Ultra Light" or "Balanced" or "Smooth" or "High Refresh" or "Cinematic" or "Adaptive" ? p.RenderProfile : "Balanced";
        s.VinylQuality = p.VinylQuality is "UltraLight" or "Balanced" or "Cinematic" ? p.VinylQuality : "Balanced";
        s.ReducedMotion=p.ReducedMotion; s.GamingMode=p.GamingMode; s.PerformanceAutopilot=p.PerformanceAutopilot;
        s.AlbumColorsEnabled=p.AlbumColorsEnabled; s.LyricsTextColor=LyricsTextColorMode.Normalize(p.LyricsTextColor);
        s.LyricsScale=Limit(p.LyricsScale,.7,1.4,1); s.VinylScale=Limit(p.VinylScale,.7,1.18,1);
        s.LyricsGlow=Limit(p.LyricsGlow,0,1,.55); s.AudioSensitivity=Limit(p.AudioSensitivity,.5,2.5,1);
        s.AudioSmoothing=Limit(p.AudioSmoothing,.5,2.5,1); s.LyricsAtmosphereEnabled=p.LyricsAtmosphereEnabled;
        s.LyricsAtmosphereStrength=Limit(p.LyricsAtmosphereStrength,0,.65,.3); s.HighContrastLyrics=p.HighContrastLyrics;
        s.VinylBaseRpm=Limit(p.VinylBaseRpm,24,52,33.333); s.AdaptiveVinylTempoEnabled=p.AdaptiveVinylTempoEnabled;
        if (p.LyricsAnimationMode != null) s.LyricsAnimationMode=WordMotionCurve.NormalizeMode(p.LyricsAnimationMode);
        if (p.HyperPulseEnabled.HasValue) s.HyperPulseEnabled = p.HyperPulseEnabled.Value;
    }
    private static string PathFor(string root,int slot)
    {
        if(slot is <1 or >3) throw new ArgumentOutOfRangeException(nameof(slot));
        return Path.Combine(root,"Profiles",$"slot-{slot}.json");
    }
    internal static void Save(string root,int slot,AppSettings s)
    {
        string file=PathFor(root,slot); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(Capture(s))); File.Move(temp,file,true); }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    internal static void Load(string root,int slot,AppSettings s)
    {
        string file=PathFor(root,slot);
        if(!File.Exists(file)) throw new FileNotFoundException("Profil noch nicht gespeichert.");
        if(new FileInfo(file).Length>65536) throw new InvalidDataException("Profil zu gross.");
        var p=JsonSerializer.Deserialize<Profile>(File.ReadAllText(file)) ?? throw new InvalidDataException("Ungueltiges Profil.");
        Apply(s,p);
    }
    internal static void Preset(AppSettings s,string name)
    {
        var p=Capture(s);
        Apply(s,name switch {
            "Gaming"=>p with {RenderProfile="High Refresh",VinylQuality="UltraLight",GamingMode=true,PerformanceAutopilot=true,LyricsAtmosphereEnabled=false},
            "Cinema"=>p with {RenderProfile="Cinematic",VinylQuality="Cinematic",GamingMode=false,PerformanceAutopilot=false,LyricsAtmosphereEnabled=true,ReducedMotion=false},
            "Adaptive"=>p with {RenderProfile="Adaptive",VinylQuality="Balanced",GamingMode=false,PerformanceAutopilot=true},
            _=>p
        });
    }
}
