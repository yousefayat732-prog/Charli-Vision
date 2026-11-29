using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CharliVision;

public sealed class LyricsLibrary
{
	private sealed class State
	{
		public Dictionary<string, int> ChosenIds { get; set; } = new Dictionary<string, int>();
	}

	private readonly string _root;

	private readonly string _path;

	private State _state;

	public LyricsLibrary(string? root = null)
	{
		_root = root ?? Path.Combine(SettingsStore.DirectoryPath, "Lyrics");
		_path = Path.Combine(_root, "choices.json");
		try
		{
			_state = (File.Exists(_path) ? (JsonSerializer.Deserialize<State>(File.ReadAllText(_path)) ?? new State()) : new State());
			State state = _state;
			if (state.ChosenIds == null)
			{
				Dictionary<string, int> dictionary = (state.ChosenIds = new Dictionary<string, int>());
			}
		}
		catch
		{
			_state = new State();
		}
	}

	public int SelectedId(string key)
	{
		return _state.ChosenIds.GetValueOrDefault(key);
	}

	public void Select(string key, int id)
	{
		if (!string.IsNullOrEmpty(key) && id > 0)
		{
			if (_state.ChosenIds.Count > 200 && !_state.ChosenIds.ContainsKey(key))
			{
				_state.ChosenIds.Clear();
			}
			_state.ChosenIds[key] = id;
			Save();
		}
	}

	public void RemoveSelection(string key)
	{
		if (_state.ChosenIds.Remove(key))
		{
			Save();
		}
	}

	private static string SafeKey(string key)
	{
		if (key.Length != 24 || !Regex.IsMatch(key, "^[0-9A-F]{24}$"))
		{
			throw new ArgumentException("Untrusted lyrics library key.");
		}
		return key;
	}

	private string FileFor(string key)
	{
		return Path.Combine(_root, SafeKey(key) + ".lrc");
	}

	private string WordsFor(string key)
	{
		return Path.Combine(_root, SafeKey(key) + ".words.yaml");
	}

	public string? GetImportWords(string key)
	{
		try
		{
			string text = WordsFor(key);
			if (!File.Exists(text) || new FileInfo(text).Length > 250000)
			{
				return null;
			}
			return File.ReadAllText(text, Encoding.UTF8);
		}
		catch
		{
			return null;
		}
	}

	public void ImportWords(string key, string yaml)
	{
		if (string.IsNullOrWhiteSpace(yaml) || yaml.Length > 250000)
		{
			throw new InvalidDataException("Generated words are empty or too large");
		}
		IReadOnlyList<LyricLine> readOnlyList = WordLyricsParser.ParseLyricsfile(yaml);
		if (readOnlyList.Count == 0 || !readOnlyList.Any((LyricLine l) =>
		{
			IReadOnlyList<LyricWord> words = l.Words;
			return words != null && words.Count > 0;
		}))
		{
			throw new InvalidDataException("Generated timestamps failed validation");
		}
		Directory.CreateDirectory(_root);
		string text = WordsFor(key);
		string text2 = text + ".tmp";
		File.WriteAllText(text2, yaml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		File.Move(text2, text, overwrite: true);
	}

	public bool HasImport(string key)
	{
		try
		{
			return File.Exists(FileFor(key)) || File.Exists(WordsFor(key));
		}
		catch
		{
			return false;
		}
	}

	public string? GetImport(string key)
	{
		try
		{
			string text = FileFor(key);
			if (!File.Exists(text) || new FileInfo(text).Length > 220000)
			{
				return null;
			}
			return File.ReadAllText(text, Encoding.UTF8);
		}
		catch
		{
			return null;
		}
	}

	public void Import(string key, string content)
	{
		if (string.IsNullOrWhiteSpace(content) || content.Length > 200000)
		{
			throw new InvalidDataException("Lyrics file is empty or too large.");
		}
		Directory.CreateDirectory(_root);
		string text = FileFor(key);
		string text2 = text + ".tmp";
		File.WriteAllText(text2, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		File.Move(text2, text, overwrite: true);
	}

	public void DeleteImport(string key)
	{
		try
		{
			File.Delete(FileFor(key));
			File.Delete(WordsFor(key));
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
		}
	}

	private void Save()
	{
		try
		{
			Directory.CreateDirectory(_root);
			string text = _path + ".tmp";
			File.WriteAllText(text, JsonSerializer.Serialize(_state, new JsonSerializerOptions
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
