using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace CharliVision;

public static class SettingsStore
{
	public static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
		Environment.GetEnvironmentVariable("CHARLI_VISION_RECON_QA") == "1" ? "CharliVision-Reconstructed-QA" : "CharliVision");

	public static readonly string FilePath = Path.Combine(DirectoryPath, "settings.json");

	public static AppSettings Load()
	{
		try
		{
			if (File.Exists(FilePath))
			{
				return Normalize(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings());
			}
		}
		catch (Exception innerException)
		{
			Log(new InvalidDataException("Einstellungen konnten nicht geladen werden. Sichere Standardwerte werden verwendet.", innerException));
		}
		return Normalize(new AppSettings());
	}

	private static AppSettings Normalize(AppSettings settings)
	{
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
		settings.LyricsSpacing = Math.Clamp(settings.LyricsSpacing, 0.0, 70.0);
		settings.VinylBaseRpm = (double.IsFinite(settings.VinylBaseRpm) ? Math.Clamp(settings.VinylBaseRpm, 24.0, 52.0) : 33.333);
		settings.AudioSensitivity = Math.Clamp(settings.AudioSensitivity, 0.5, 2.5);
		settings.AudioSmoothing = Math.Clamp(settings.AudioSmoothing, 0.5, 2.5);
		settings.LyricsGlow = Math.Clamp(settings.LyricsGlow, 0.0, 1.0);
		settings.LyricsTextColor = LyricsTextColorMode.Normalize(settings.LyricsTextColor);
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
		try
		{
			Directory.CreateDirectory(DirectoryPath);
			string text = FilePath + ".tmp";
			File.WriteAllText(text, JsonSerializer.Serialize(settings, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			File.Move(text, FilePath, overwrite: true);
		}
		catch (Exception innerException)
		{
			Log(new IOException("Einstellungen konnten nicht gespeichert werden.", innerException));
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
