using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace CharliVision;

public static class SettingsStore
{
	public static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
		ResolveProfileName());

	private static string ResolveProfileName() { if (Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA") != "1") return "CharliVision.Renaissance"; var slot = Environment.GetEnvironmentVariable("CHARLI_VISION_QA_SLOT"); return "CharliVision-Renaissance-QA" + (slot != null && System.Text.RegularExpressions.Regex.IsMatch(slot, @"\A[A-Za-z0-9-]{1,32}\z") ? "-" + slot : ""); }
    public static readonly string FilePath = Path.Combine(DirectoryPath, "settings.json");

	private static readonly object SaveGate = new();

    public static AppSettings Load() => LoadFrom(FilePath);

    internal static AppSettings LoadFrom(string path)
    {
        lock (SaveGate)
        {
            foreach (string candidate in new[] { path, path + ".last-good" })
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(candidate));
                    if (settings == null) throw new InvalidDataException("Empty settings document.");
                    return Normalize(settings);
                }
                catch (Exception ex)
                {
                    Log(new InvalidDataException("Could not load settings candidate.", ex));
                }
            }
            return Normalize(new AppSettings());
        }
    }

    private static AppSettings Normalize(AppSettings settings)
	{
        settings.MonitorPositions ??= new();
        settings.OmniMusicFolders=(settings.OmniMusicFolders??new()).Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
        if(settings.OmniLanguage is not ("en" or "de" or "fr" or "es" or "it" or "ar" or "auto"))settings.OmniLanguage="auto";
        var genesis=GenesisOptions.From(settings);
        settings.GenesisProfile=genesis.Profile;
        settings.GenesisModel=genesis.Model;
        settings.GenesisDevice=genesis.Device;
        settings.GenesisSeparation=genesis.Separation;
        settings.GenesisThreads=Math.Clamp(settings.GenesisThreads,1,4);
		if (settings.Hotkeys == null)
		{
			Dictionary<string, string> dictionary = (settings.Hotkeys = new Dictionary<string, string>());
		}
		if (settings.LyricsDisplayVersion < 1)
		{
			settings.PlainLyricsReader = true;
			settings.LyricsDisplayVersion = 1;
		}
		settings.Scale = Math.Clamp(settings.Scale, 0.65, 1.65);
		settings.VinylScale = Math.Clamp(settings.VinylScale, 0.7, 1.18);
		settings.LyricsScale = Math.Clamp(settings.LyricsScale, 0.7, 1.4);
		settings.LyricsAnimationMode = WordMotionCurve.NormalizeMode(settings.LyricsAnimationMode);
		settings.LyricsSpacing = Math.Clamp(settings.LyricsSpacing, 0.0, 70.0);
		settings.VinylBaseRpm = (double.IsFinite(settings.VinylBaseRpm) ? Math.Clamp(settings.VinylBaseRpm, 24.0, 52.0) : 33.333);
		settings.AudioSensitivity = Math.Clamp(settings.AudioSensitivity, 0.5, 2.5);
		settings.AudioSmoothing = Math.Clamp(settings.AudioSmoothing, 0.5, 2.5);
		settings.LyricsGlow = Math.Clamp(settings.LyricsGlow, 0.0, 1.0);
		settings.LyricsTextColor = LyricsTextColorMode.Normalize(settings.LyricsTextColor);
        settings.LyricsCacheLimitMb = Math.Clamp(settings.LyricsCacheLimitMb, 10, 200);
        settings.LyricsCacheDays = Math.Clamp(settings.LyricsCacheDays, 1, 90);
        settings.BlackInkAccent=BlackInkOptions.Unit(settings.BlackInkAccent,.72);
        settings.BlackInkGlow=BlackInkOptions.Unit(settings.BlackInkGlow,.38);
        settings.BlackInkLift=BlackInkOptions.Unit(settings.BlackInkLift,1);
        settings.BlackInkContrast=BlackInkOptions.Unit(settings.BlackInkContrast,.5);
        settings.WhiteInkAccent=BlackInkOptions.Unit(settings.WhiteInkAccent,.80);
        settings.WhiteInkGlow=BlackInkOptions.Unit(settings.WhiteInkGlow,.55);
        settings.WhiteInkLift=BlackInkOptions.Unit(settings.WhiteInkLift,1);
        settings.WhiteInkContrast=BlackInkOptions.Unit(settings.WhiteInkContrast,.5);
		settings.LyricsAtmosphereStrength = (double.IsFinite(settings.LyricsAtmosphereStrength) ? Math.Clamp(settings.LyricsAtmosphereStrength, 0.0, 0.65) : 0.3);
		return settings;
	}

	public static void Save(AppSettings settings)
    {
        try { SaveTo(FilePath, settings); }
        catch (Exception ex) { Log(new IOException("Could not save settings.", ex)); }
    }

    internal static void SaveTo(string path, AppSettings settings)
    {
        lock (SaveGate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
                if (!File.Exists(path))
                {
                    File.Move(temp, path);
                    return;
                }
                bool valid = false;
                try { valid = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) != null; }
                catch (JsonException) { }
                catch (NotSupportedException) { }
                if (valid)
                    File.Replace(temp, path, path + ".last-good", ignoreMetadataErrors: true);
                else
                {
                    File.Copy(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
                    File.Move(temp, path, true);
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    public static void Log(Exception exception)
	{
		try
		{
			Directory.CreateDirectory(DirectoryPath);
			File.AppendAllText(Path.Combine(DirectoryPath, "errors.log"), DateTimeOffset.Now.ToString("u") + "  " + exception?.ToString() + Environment.NewLine);
		}
		catch
		{
		}
	}
}
