using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace CharliVision;

internal static class VisionDataBackup
{
    private const long MaxFileBytes = 16 * 1024 * 1024;
    private const long MaxTotalBytes = 512 * 1024 * 1024;
    private const int MaxFiles = 10000;
    private static readonly object Gate = new();
    private static readonly string[] RootFiles = { "settings.json", "settings.json.last-good", "lyrics-sync.json", "alignment-engine.json", "omnisync-index.json" };
    private static readonly string[] DataFolders = { "Lyrics", "LyricsCacheV10", "Profiles", "GenesisResults" };
    private static readonly Regex GeneratedName = new(@"^vision-\d{8}-\d{6}-[0-9a-f]{32}\.zip$", RegexOptions.CultureInvariant);
    internal sealed record FileRecord(string Path, long Bytes, string Sha256);
    internal sealed record Manifest(int Schema, string Version, DateTimeOffset CreatedUtc, FileRecord[] Files);

    private static bool Allowed(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || path.Contains(':') || path.StartsWith('/')) return false;
        string[] parts = path.Split('/');
        if (parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.EndsWith('.') || p.EndsWith(' ') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return false;
        if (parts.Length == 1) return RootFiles.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
        return DataFolders.Contains(parts[0], StringComparer.OrdinalIgnoreCase) &&
            new[] { ".json", ".lrc", ".yaml", ".yml", ".ttml" }.Contains(Path.GetExtension(parts[^1]), StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumerateSafe(string root)
    {
        foreach (string name in RootFiles)
        {
            string file = Path.Combine(root, name);
            if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) yield return file;
        }
        foreach (string name in DataFolders)
        {
            string dir = Path.Combine(root, name);
            if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (string file in Directory.EnumerateFiles(dir, "*", options)) if (Allowed(Path.GetRelativePath(root, file).Replace('\\', '/'))) yield return file;
        }
    }

    internal static bool IsDailyBackupDue(string root,DateTime utcNow)
    {
        string folder=Path.Combine(root,"Backups");
        if(!Directory.Exists(folder))return true;
        if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked backup folder.");
        return !Directory.EnumerateFiles(folder,"vision-*.zip").Any(path=>GeneratedName.IsMatch(Path.GetFileName(path)) &&
            (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0 && File.GetLastWriteTimeUtc(path)<=utcNow.AddMinutes(5) &&
            utcNow-File.GetLastWriteTimeUtc(path)<TimeSpan.FromDays(1));
    }

    internal static string Create(string root, CancellationToken token = default)
    {
        lock (Gate)
        {
            string folder = Path.Combine(root, "Backups");
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException("Backup folder is a reparse point.");
            string target = Path.Combine(folder, $"vision-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
            string temporary = target + ".tmp";
            var records = new List<FileRecord>();
            long total = 0;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    foreach (string file in EnumerateSafe(root))
                    {
                        token.ThrowIfCancellationRequested();
                        string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                        var info = new FileInfo(file);
                        long length = info.Length;
                        if (length > MaxFileBytes || total + length > MaxTotalBytes || records.Count >= MaxFiles) throw new IOException("Backup size limit exceeded.");
                        byte[] bytes;
                        using (var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            if (source.Length != length) throw new IOException("Source changed during backup.");
                            bytes = new byte[(int)length];
                            source.ReadExactly(bytes);
                        }
                        var entry = archive.CreateEntry(rel, CompressionLevel.Fastest);
                        using (var output = entry.Open()) output.Write(bytes);
                        records.Add(new FileRecord(rel, length, Convert.ToHexString(SHA256.HashData(bytes))));
                        total += length;
                    }
                    var manifest = archive.CreateEntry("manifest.json", CompressionLevel.Fastest);
                    using var m = manifest.Open();
                    JsonSerializer.Serialize(m, new Manifest(1, typeof(VisionDataBackup).Assembly.GetName().Version?.ToString() ?? "unknown", DateTimeOffset.UtcNow, records.ToArray()));
                }
                Verify(temporary);
                File.Move(temporary, target);
                // Retention is restricted to this service's own verified snapshot names.
                foreach (var old in Directory.EnumerateFiles(folder, "vision-*.zip").Where(x => GeneratedName.IsMatch(Path.GetFileName(x))).OrderByDescending(File.GetCreationTimeUtc).Skip(10))
                {
                    if (old.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                    try { if ((File.GetAttributes(old) & FileAttributes.ReparsePoint) == 0) File.Delete(old); }
                    catch (Exception ex) { SettingsStore.Log(ex); }
                }
                return target;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    internal static Manifest Verify(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries) if (!entries.TryAdd(entry.FullName, entry)) throw new InvalidDataException("Duplicate backup entry.");
        if (!entries.Remove("manifest.json", out var manifestEntry) || manifestEntry.Length > 4 * 1024 * 1024) throw new InvalidDataException("Missing or oversized backup manifest.");
        Manifest manifest;
        using (var stream = manifestEntry.Open()) manifest = JsonSerializer.Deserialize<Manifest>(stream) ?? throw new InvalidDataException("Invalid manifest.");
        if (manifest.Schema != 1 || manifest.Files == null || manifest.Files.Length != entries.Count || entries.Count > MaxFiles) throw new InvalidDataException("Backup manifest mismatch.");
        long total = 0;
        foreach (var file in manifest.Files)
        {
            if (file == null || !Allowed(file.Path) || file.Bytes < 0 || file.Bytes > MaxFileBytes || total + file.Bytes > MaxTotalBytes ||
                !entries.Remove(file.Path, out var entry) || entry.Length != file.Bytes) throw new InvalidDataException("Invalid backup file record.");
            using var input = entry.Open();
            if (!Convert.ToHexString(SHA256.HashData(input)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Backup checksum mismatch.");
            total += file.Bytes;
        }
        return manifest;
    }

    // Restore is deliberately staged in a NEW folder. Never overwrite a live settings/library directory.
    internal static void RestoreToNewDirectory(string archivePath, string target)
    {
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("Restore destination already exists.");
        Manifest manifest = Verify(archivePath);
        Directory.CreateDirectory(target);
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var file in manifest.Files)
        {
            var entry = archive.GetEntry(file.Path) ?? throw new InvalidDataException("Backup entry missing.");
            string path = Path.Combine(target, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            byte[] bytes = new byte[checked((int)file.Bytes)];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1 || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Backup changed during restore.");
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(bytes);
        }
    }
}
