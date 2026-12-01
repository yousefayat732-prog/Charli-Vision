using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Locators;

namespace CharliVision;

public sealed class VisionUpdateService
{
	private sealed record Manifest(string Version, string FileName, string Sha256, long Size);

	private sealed record Offer(Manifest Manifest, Uri Url);

	private const string ReleasesApi = "https://api.github.com/repos/yousefayat732-prog/Charli-Vision/releases/latest";

	private const string ReleaseAssetPrefix = "/yousefayat732-prog/Charli-Vision/releases/download/";

	private const string ManifestName = "CharliVision-update.json";

	private const string SignatureName = "CharliVision-update.sig";

	private const long MaximumInstallerSize = 650000000L;

	private const string PublicKey = "-----BEGIN PUBLIC KEY-----\nMIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAyOhzPQlBfUd89HCOsa3q\nfGfQ436K+4D8irm8L/02jOHrhyIuaUyTb0ZWAxOfcdIC+FVs0NW13RZ31q1qHa3S\nOg7wYrDts0sDOT0f/2idK7o8VhfeEf6dEwgEX/p5f1zPnk5H6bXcrzQKdh3aLLE/\nlu7Upp/dFGMqlRbUjvy7xFnL3HCT2KqEib4jGFF0H33oKw85M1eG03BF8V9NY9PG\nF6jdViLe97ys5VpRWU1uhB+pFBioBuTJBuS8JbHvnqBKYkeqyglBMThv/BYxndTn\nt63cW1FZBqUVL33LNRrhuFYvlSMQGpDLQrD5zWUXDw1qap1v/4M5QKnMh5NEpkeO\n7X0dF5j2lyaziA1nQXKQnCE4y+kr9OgqCJmetpzXCAbNsZoe2D9YKp6/a/f42aZy\n+TK83X9lJlgHvrvmGPDcBuC89fKfV5JDvYk/tYOxKZuLWu6O6P8n/QKbq7w613TT\nBiQPQcqQ6AzDvc1/db5JkFTDPzpIZFQcdSUqh4byR8EhAgMBAAE=\n-----END PUBLIC KEY-----";

	private readonly HttpClient _http = new HttpClient
	{
		Timeout = TimeSpan.FromMinutes(15L)
	};

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private UpdateInfo? _update;

	private UpdateManager? _manager;

	private DateTime _lastChecked = DateTime.MinValue;

	public static VisionUpdateService Shared { get; } = new VisionUpdateService();

	public string InstalledVersion =>
        (Attribute.GetCustomAttribute(typeof(VisionUpdateService).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))
            as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion.Split('+')[0]
        ?? typeof(VisionUpdateService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

	public string AvailableVersion { get; private set; } = "—";

	public string ReleaseNotes { get; private set; } = "";

	public string Status { get; private set; } = "Noch nicht nach Updates gesucht";

	public bool CanInstall => _update != null;

	public long InstallerBytes => _update?.TargetFullRelease.Size ?? 0;

	public static bool IsNewer(string current, string candidate)
    {
        string installed = current.TrimStart('v','V').Split('+')[0];
        string target = candidate.TrimStart('v','V').Split('+')[0];
        // The stable signed feed must never install an unsigned preview.
        if (!Version.TryParse(target,out var next) || next.Build < 0 || next.Revision != -1 || target != next.ToString(3)) return false;
        int suffix = installed.IndexOf('-');
        string core = suffix >= 0 ? installed.Substring(0,suffix) : installed;
        if (!Version.TryParse(core,out var previous)) return false;
        return next > previous || (next == previous && suffix >= 0);
    }

    private static Uri VerifiedAssetUrl(JsonElement asset, string expectedFile)
	{
		if (!asset.TryGetProperty("name", out var value) || value.GetString() != expectedFile || !asset.TryGetProperty("browser_download_url", out var value2) || !Uri.TryCreate(value2.GetString(), UriKind.Absolute, out Uri? result) || result.Scheme != Uri.UriSchemeHttps || !result.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || !result.AbsolutePath.StartsWith("/yousefayat732-prog/Charli-Vision/releases/download/", StringComparison.OrdinalIgnoreCase) || !result.AbsolutePath.EndsWith("/" + expectedFile, StringComparison.Ordinal))
		{
			throw new InvalidDataException("Ungültiges Release-Asset.");
		}
		return result;
	}

	private static Uri FindAsset(JsonElement assets, string filename)
	{
		foreach (JsonElement item in assets.EnumerateArray())
		{
			if (item.TryGetProperty("name", out var value) && value.GetString() == filename)
			{
				return VerifiedAssetUrl(item, filename);
			}
		}
		throw new InvalidDataException("Release-Asset fehlt: " + filename);
	}

	private async Task<byte[]> SmallDownload(Uri url, CancellationToken token)
	{
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
		request.Headers.UserAgent.ParseAdd("CharliVision/1.0");
		using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
		response.EnsureSuccessStatusCode();
		long? contentLength = response.Content.Headers.ContentLength;
		if (contentLength.HasValue)
		{
			long valueOrDefault = contentLength.GetValueOrDefault();
			if (valueOrDefault > 262144)
			{
				throw new InvalidDataException("Release-Metadaten zu groß.");
			}
		}
		using Stream stream = await response.Content.ReadAsStreamAsync(token);
		using MemoryStream memory = new MemoryStream();
		byte[] buffer = new byte[8192];
		int num;
		while ((num = await stream.ReadAsync(buffer, token)) != 0)
		{
			if (memory.Length + num > 262144)
			{
				throw new InvalidDataException("Release-Metadaten zu groß.");
			}
			memory.Write(buffer, 0, num);
		}
		return memory.ToArray();
	}

	internal static bool VerifySignedManifest(byte[] manifest, byte[] signatureBytes)
	{
		try
		{
			byte[] signature = Convert.FromBase64String(Encoding.ASCII.GetString(signatureBytes).Trim());
			using RSA rSA = RSA.Create();
			rSA.ImportFromPem("-----BEGIN PUBLIC KEY-----\nMIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAyOhzPQlBfUd89HCOsa3q\nfGfQ436K+4D8irm8L/02jOHrhyIuaUyTb0ZWAxOfcdIC+FVs0NW13RZ31q1qHa3S\nOg7wYrDts0sDOT0f/2idK7o8VhfeEf6dEwgEX/p5f1zPnk5H6bXcrzQKdh3aLLE/\nlu7Upp/dFGMqlRbUjvy7xFnL3HCT2KqEib4jGFF0H33oKw85M1eG03BF8V9NY9PG\nF6jdViLe97ys5VpRWU1uhB+pFBioBuTJBuS8JbHvnqBKYkeqyglBMThv/BYxndTn\nt63cW1FZBqUVL33LNRrhuFYvlSMQGpDLQrD5zWUXDw1qap1v/4M5QKnMh5NEpkeO\n7X0dF5j2lyaziA1nQXKQnCE4y+kr9OgqCJmetpzXCAbNsZoe2D9YKp6/a/f42aZy\n+TK83X9lJlgHvrvmGPDcBuC89fKfV5JDvYk/tYOxKZuLWu6O6P8n/QKbq7w613TT\nBiQPQcqQ6AzDvc1/db5JkFTDPzpIZFQcdSUqh4byR8EhAgMBAAE=\n-----END PUBLIC KEY-----");
			return rSA.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
		}
		catch (CryptographicException)
		{
			return false;
		}
		catch (FormatException)
		{
			return false;
		}
	}

	public async Task CheckAsync(bool force = false, CancellationToken token = default(CancellationToken))
	{
		if (force)
		{
			await _gate.WaitAsync(token);
		}
		else if (!(await _gate.WaitAsync(0, token)))
		{
			return;
		}
		try
		{
			if (!force && DateTime.UtcNow - _lastChecked < TimeSpan.FromHours(18))
			{
				return;
			}
			_update = null;
			AvailableVersion = "—";
			ReleaseNotes = "";
			Status = "Signierten Velopack-Updatekanal prüfen …";
			// Require the exact signed full archive even when Velopack can reuse a cached package.
			// Delta reconstruction is not guaranteed to reproduce the signed archive bytes.
			UpdateManager manager = new UpdateManager(new SignedVisionSource(), new UpdateOptions { AllowVersionDowngrade = false, MaximumDeltasBeforeFallback = -1 }, VelopackLocator.Current);
			if (!manager.IsInstalled || manager.AppId != "CharliVision.Desktop")
			{
				Status = "Einmalige Velopack-Migration erforderlich.";
				return;
			}
			token.ThrowIfCancellationRequested();
			UpdateInfo? updateInfo = await manager.CheckForUpdatesAsync();
			token.ThrowIfCancellationRequested();
			_lastChecked = DateTime.UtcNow;
			if (updateInfo == null)
			{
				Status = "Aktuell — " + InstalledVersion;
				return;
			}
			if (!SignedVisionSource.ValidAsset(updateInfo.TargetFullRelease) || !IsNewer(InstalledVersion, updateInfo.TargetFullRelease.Version.ToString()))
			{
				throw new InvalidDataException("Nicht zugelassenes Update.");
			}
			_manager = manager;
			_update = updateInfo;
			AvailableVersion = updateInfo.TargetFullRelease.Version.ToString();
			ReleaseNotes = updateInfo.TargetFullRelease.NotesMarkdown ?? "";
			if (ReleaseNotes.Length > 1600)
			{
				ReleaseNotes = ReleaseNotes.Substring(0, 1600);
			}
			Status = "Update verfügbar — Signatur verifiziert: " + AvailableVersion;
		}
		catch (Exception ex) when (!(ex is OperationCanceledException))
		{
			_update = null;
			_lastChecked = DateTime.UtcNow.AddHours(-17.0);
			Status = "Updateprüfung fehlgeschlagen: " + ex.Message;
			SettingsStore.Log(ex);
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<bool> DownloadAndStartInstallerAsync(IProgress<(long received, long total)>? progress = null, CancellationToken token = default(CancellationToken))
	{
		await _gate.WaitAsync(token);
		try
		{
			UpdateInfo? update = _update;
			if (update != null)
			{
				UpdateManager? manager = _manager;
				if (manager != null)
				{
					Status = "Signierte Updatepakete werden geladen …";
					await manager.DownloadUpdatesAsync(update, (int p) =>
					{
						progress?.Report((Math.Clamp(p, 0, 100), 100L));
					}, token);
					token.ThrowIfCancellationRequested();
					if (!SignedVisionSource.ValidAsset(update.TargetFullRelease)) throw new InvalidDataException("Ungültiges Updatepaket.");
					string packagePath = Path.Combine(VelopackLocator.Current.PackagesDir ?? throw new InvalidDataException("Paketverzeichnis fehlt."), update.TargetFullRelease.FileName);
					await SignedVisionSource.VerifyPackageFileAsync(update.TargetFullRelease, packagePath, token);
					Status = "Updatepaket geprüft — Neustart wird vorbereitet";
					Status = "App data backup is being created and verified...";
                    await Task.Run(() => VisionDataBackup.Create(SettingsStore.DirectoryPath, token), token);
                    token.ThrowIfCancellationRequested();
                    await SignedVisionSource.VerifyPackageFileAsync(update.TargetFullRelease, packagePath, token);
                    manager.WaitExitThenApplyUpdates(update.TargetFullRelease);
					return true;
				}
			}
			return false;
		}
		catch (Exception ex) when (!(ex is OperationCanceledException))
		{
			Status = "Update fehlgeschlagen: " + ex.Message;
			SettingsStore.Log(ex);
			return false;
		}
		finally
		{
			_gate.Release();
		}
	}
}