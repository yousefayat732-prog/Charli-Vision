using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace CharliVision;

public sealed class LyricsSyncSettings
{
	private sealed class Model
	{
		public int GlobalMs { get; set; }

		public Dictionary<string, int> Songs { get; set; } = new Dictionary<string, int>();

		public Dictionary<string, int> Devices { get; set; } = new Dictionary<string, int>();
	}

	private readonly string _path;

	private Model _model;

	public int GlobalMs => _model.GlobalMs;

	public LyricsSyncSettings(string? filePath = null)
	{
		_path = filePath ?? Path.Combine(SettingsStore.DirectoryPath, "lyrics-sync.json");
		try
		{
			_model = (File.Exists(_path) ? (JsonSerializer.Deserialize<Model>(File.ReadAllText(_path)) ?? new Model()) : new Model());
			Model model = _model;
			if (model.Songs == null)
			{
				Dictionary<string, int> dictionary = (model.Songs = new Dictionary<string, int>());
			}
			model = _model;
			if (model.Devices == null)
			{
				Dictionary<string, int> dictionary = (model.Devices = new Dictionary<string, int>());
			}
		}
		catch
		{
			_model = new Model();
		}
		_model.GlobalMs = Clamp(_model.GlobalMs);
	}

	private static int Clamp(int n)
	{
		return Math.Clamp(n, -5000, 5000);
	}

	private static string Key(string text)
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Normalize(NormalizationForm.FormKC)))).Substring(0, 24);
	}

	public static string SongKey(string title, string artist, string album, TimeSpan? duration)
	{
		return Key(normalize(title) + "\n" + normalize(artist) + "\n" + normalize(album) + "\n" + (int)Math.Round(duration?.TotalSeconds ?? 0.0));
		static string normalize(string t)
		{
			return t.Trim().ToUpperInvariant();
		}
	}

	public static string? DeviceKey()
	{
		try
		{
			using MMDeviceEnumerator mMDeviceEnumerator = new MMDeviceEnumerator();
			using MMDevice mMDevice = mMDeviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
			return Key(mMDevice.ID);
		}
		catch
		{
			return null;
		}
	}

	public int SongMs(string key)
	{
		return _model.Songs.GetValueOrDefault(key);
	}

	public int DeviceMs(string? key)
	{
		if (key != null)
		{
			return _model.Devices.GetValueOrDefault(key);
		}
		return 0;
	}

	public int EffectiveMs(string song, string? device)
	{
		return Clamp(GlobalMs + SongMs(song) + DeviceMs(device));
	}

	public TimeSpan? Apply(TimeSpan? playback, string song, string? device)
	{
		if (!playback.HasValue)
		{
			return null;
		}
		return TimeSpan.FromTicks(Math.Max(0L, playback.Value.Ticks + TimeSpan.FromMilliseconds(EffectiveMs(song, device)).Ticks));
	}

	public void AdjustGlobal(int delta)
	{
		_model.GlobalMs = Clamp(_model.GlobalMs + delta);
		Save();
	}

	public void AdjustSong(string key, int delta)
	{
		if (string.IsNullOrEmpty(key))
		{
			return;
		}
		int num = Clamp(SongMs(key) + delta);
		if (num == 0)
		{
			_model.Songs.Remove(key);
		}
		else
		{
			if (_model.Songs.Count >= 250 && !_model.Songs.ContainsKey(key))
			{
				_model.Songs.Clear();
			}
			_model.Songs[key] = num;
		}
		Save();
	}

	public void AdjustDevice(string? key, int delta)
	{
		if (key != null)
		{
			int num = Clamp(DeviceMs(key) + delta);
			if (num == 0)
			{
				_model.Devices.Remove(key);
			}
			else
			{
				_model.Devices[key] = num;
			}
			Save();
		}
	}

	public void ResetSong(string key)
	{
		_model.Songs.Remove(key);
		Save();
	}

	public void ResetGlobal()
	{
		_model.GlobalMs = 0;
		Save();
	}

	public void ResetDevice(string? key)
	{
		if (key != null)
		{
			_model.Devices.Remove(key);
			Save();
		}
	}

	private void Save()
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? SettingsStore.DirectoryPath);
			string text = _path + ".tmp";
			File.WriteAllText(text, JsonSerializer.Serialize(_model, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			File.Move(text, _path, overwrite: true);
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}
}
