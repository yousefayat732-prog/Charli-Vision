using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CharliVision;

internal sealed class PersistentLyricsCache
{
    private sealed record Entry(int Schema, string Key, DateTimeOffset Saved, LyricResult Result);
    private readonly string _root;
    private readonly object _gate = new();
    private TimeSpan _lifetime = TimeSpan.FromDays(30);
    private long _totalLimit = 100L * 1024 * 1024;
    private const long MaxBytes = 1000000L;
    private const int MaxEntries = 200;
    public PersistentLyricsCache(string root) { _root = root; }

    internal void Configure(int megabytes, int days)
    {
        lock (_gate)
        {
            _totalLimit = Math.Clamp(megabytes, 10, 200) * 1024L * 1024;
            _lifetime = TimeSpan.FromDays(Math.Clamp(days, 1, 90));
        }
    }

    private static bool KeyValid(string key) => key != null && key.Length == 24 && key.All(Uri.IsHexDigit);
    private string FileFor(string key) => Path.Combine(_root, key + ".json");
    private bool SafeRoot() => !Directory.Exists(_root) || (File.GetAttributes(_root) & FileAttributes.ReparsePoint) == 0;
    private static bool SafeFile(string path) => File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    internal static bool Eligible(LyricResult value)
    {
        if (value == null || !(value.Source == "LRCLIB" || value.Source == "LRCLIB (gewählt)" || value.Source == "LRCLIB (erweiterte Suche)" || value.Source == "LRCLIB (alternative Metadaten)")) return false;
        if (!value.Synchronized) return value.Quality == "Plain" && !string.IsNullOrWhiteSpace(value.PlainText) && value.PlainText.Length <= 70000;
        if (value.Quality is not ("Word" or "Line") || value.Lines == null || value.Lines.Count is < 1 or > 3000) return false;
        TimeSpan previous = TimeSpan.Zero;
        foreach (var line in value.Lines)
        {
            if (line == null || line.Time < previous || line.Time > TimeSpan.FromHours(3) || line.Text == null || line.Text.Length > 10000) return false;
            previous = line.Time;
            if (line.Words != null)
                foreach (var word in line.Words)
                    if (word == null || word.Start < TimeSpan.Zero || word.Start > TimeSpan.FromHours(3) ||
                        (word.End.HasValue && (word.End.Value < word.Start || word.End.Value > TimeSpan.FromHours(3))) || word.Text == null)
                        return false;
        }
        return true;
    }

    public LyricResult? Read(string key)
    {
        if (!KeyValid(key)) return null;
        lock (_gate)
        {
            try
            {
                string path = FileFor(key);
                if (!SafeRoot() || !SafeFile(path) || new FileInfo(path).Length > MaxBytes) return null;
                var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(path));
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (entry == null || entry.Schema != 1 || entry.Key != key || entry.Saved > now.AddMinutes(5) ||
                    now - entry.Saved > _lifetime || !Eligible(entry.Result)) return null;
                try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                return entry.Result;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            { return null; }
        }
    }

    public void Write(string key, LyricResult value)
    {
        if (!KeyValid(key) || !Eligible(value)) return;
        lock (_gate)
        {
            try
            {
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Entry(1, key, DateTimeOffset.UtcNow, value));
                if (bytes.LongLength > MaxBytes || !SafeRoot()) return;
                Directory.CreateDirectory(_root);
                string path = FileFor(key);
                if (File.Exists(path) && !SafeFile(path)) return;
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, path, true);
                    File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                TrimLocked();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            { SettingsStore.Log(ex); }
        }
    }

    private void TrimLocked()
    {
        long bytes = 0;
        int count = 0;
        DateTime now = DateTime.UtcNow;
        var files = new DirectoryInfo(_root).EnumerateFiles("*.json")
            .Where(f => KeyValid(Path.GetFileNameWithoutExtension(f.Name)) && (f.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderByDescending(f => f.LastAccessTimeUtc > f.LastWriteTimeUtc ? f.LastAccessTimeUtc : f.LastWriteTimeUtc).ToArray();
        foreach (var f in files)
        {
            if (count >= MaxEntries || f.Length > MaxBytes || bytes + f.Length > _totalLimit || now - f.LastWriteTimeUtc > _lifetime)
            {
                try { f.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            else { count++; bytes += f.Length; }
        }
    }

    public void Remove(string key)
    {
        if (!KeyValid(key)) return;
        lock (_gate)
        {
            try { string path = FileFor(key); if (SafeRoot() && SafeFile(path)) File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SettingsStore.Log(ex); }
        }
    }
}
