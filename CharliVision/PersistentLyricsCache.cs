using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CharliVision;

internal sealed class PersistentLyricsCache
{
	private sealed record Entry(int Schema, string Key, DateTimeOffset Saved, LyricResult Result);

	private readonly string _root;

	private readonly object _gate = new object();

	private static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

	private const long MaxBytes = 1000000L;

	private const int MaxEntries = 200;

	public PersistentLyricsCache(string root)
	{
		_root = root;
	}

	private static bool KeyValid(string key)
	{
		if (key.Length == 24)
		{
			return key.All(Uri.IsHexDigit);
		}
		return false;
	}

	private string FileFor(string key)
	{
		return Path.Combine(_root, key + ".json");
	}

	internal static bool Eligible(LyricResult value)
	{
		bool flag = value.Source == "LRCLIB" || value.Source == "LRCLIB (gewählt)" || value.Source == "LRCLIB (erweiterte Suche)";
		if (flag)
		{
			bool flag2 = value.Synchronized;
			if (flag2)
			{
				string quality = value.Quality;
				bool flag3 = ((quality == "Word" || quality == "Line") ? true : false);
				flag2 = flag3;
			}
			flag = (flag2 && value.Lines.Count > 0 && value.Lines.Count <= 3000 && value.Lines.All((LyricLine l) => l.Time >= TimeSpan.Zero && l.Time <= TimeSpan.FromHours(3) && l.Text.Length <= 10000)) || (!value.Synchronized && value.Quality == "Plain" && !string.IsNullOrWhiteSpace(value.PlainText) && value.PlainText.Length <= 70000);
		}
		return flag;
	}

	public LyricResult? Read(string key)
	{
		if (!KeyValid(key))
		{
			return null;
		}
		lock (_gate)
		{
			try
			{
				string text = FileFor(key);
				if (!File.Exists(text) || new FileInfo(text).Length > 1000000)
				{
					return null;
				}
				Entry entry = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(text));
				DateTimeOffset utcNow = DateTimeOffset.UtcNow;
				return ((object)entry != null && entry.Schema == 1 && entry.Key == key && entry.Saved <= utcNow.AddMinutes(5.0) && utcNow - entry.Saved <= Lifetime && Eligible(entry.Result)) ? entry.Result : null;
			}
			catch
			{
				return null;
			}
		}
	}

	public void Write(string key, LyricResult value)
	{
		if (!KeyValid(key) || !Eligible(value))
		{
			return;
		}
		lock (_gate)
		{
			try
			{
				byte[] array = JsonSerializer.SerializeToUtf8Bytes(new Entry(1, key, DateTimeOffset.UtcNow, value));
				if ((long)array.Length > 1000000L)
				{
					return;
				}
				Directory.CreateDirectory(_root);
				string text = FileFor(key);
				string text2 = text + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try
				{
					File.WriteAllBytes(text2, array);
					File.Move(text2, text, overwrite: true);
				}
				finally
				{
					if (File.Exists(text2))
					{
						File.Delete(text2);
					}
				}
				foreach (FileInfo item in (from f in new DirectoryInfo(_root).EnumerateFiles("*.json")
					where KeyValid(Path.GetFileNameWithoutExtension(f.Name))
					orderby f.LastWriteTimeUtc descending
					select f).ToArray().Where((FileInfo f, int i) => i >= 200 || DateTime.UtcNow - f.LastWriteTimeUtc > Lifetime))
				{
					item.Delete();
				}
			}
			catch
			{
			}
		}
	}

	public void Remove(string key)
	{
		if (!KeyValid(key))
		{
			return;
		}
		lock (_gate)
		{
			try
			{
				File.Delete(FileFor(key));
			}
			catch
			{
			}
		}
	}
}
