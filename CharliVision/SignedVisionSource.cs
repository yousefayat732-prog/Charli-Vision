using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace CharliVision;

internal sealed class SignedVisionSource : IUpdateSource
{
	internal const string AppId = "CharliVision.Desktop";

	private IUpdateSource? _inner;

	private const string LatestPage = "https://github.com/yousefayat732-prog/Charli-Vision/releases/latest";

	private const string ReleasePrefix = "https://github.com/yousefayat732-prog/Charli-Vision/releases/download/";

	private static readonly HttpClient Http = new HttpClient
	{
		Timeout = TimeSpan.FromSeconds(30L)
	};

	private static readonly HttpClient RedirectHttp = new HttpClient(new HttpClientHandler
	{
		AllowAutoRedirect = false
	})
	{
		Timeout = TimeSpan.FromSeconds(15L)
	};

	private VelopackAsset[] _trusted = Array.Empty<VelopackAsset>();

	internal static string StableReleaseBase(string? tag)
	{
		if (tag == null || !tag.StartsWith("v", StringComparison.Ordinal) || !Version.TryParse(tag.Substring(1), out Version? result) || result.Build < 0 || result.Revision != -1 || tag != "v" + result.ToString(3))
		{
			throw new InvalidDataException("Invalid stable release tag.");
		}
		return "https://github.com/yousefayat732-prog/Charli-Vision/releases/download/" + tag + "/";
	}

	internal static string StableRedirectTag(Uri? location)
	{
		Uri baseUri = new Uri("https://github.com/yousefayat732-prog/Charli-Vision/releases/latest");
		if (location is null)
		{
			throw new InvalidDataException("Missing stable release redirect.");
		}
		Uri uri = (location.IsAbsoluteUri ? location : new Uri(baseUri, location));
		if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || !uri.AbsolutePath.StartsWith("/yousefayat732-prog/Charli-Vision/releases/tag/", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Untrusted stable release redirect.");
		}
		string text = uri.AbsolutePath.Substring("/yousefayat732-prog/Charli-Vision/releases/tag/".Length);
		StableReleaseBase(text);
		return text;
	}

	internal static bool BelongsToRelease(VelopackAsset a, string tag)
	{
		string text = a.Type.ToString();
		if (ValidAsset(a) && "v" + a.Version.ToString() == tag && (text == "Full" || text == "Delta"))
		{
			return a.FileName == "CharliVision.Desktop-" + a.Version?.ToString() + "-" + text.ToLowerInvariant() + ".nupkg";
		}
		return false;
	}

	private static async Task<byte[]> ReadBounded(Stream input)
	{
		using MemoryStream output = new MemoryStream();
		using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30L));
		byte[] buffer = new byte[8192];
		int num;
		while ((num = await input.ReadAsync(buffer.AsMemory(), timeout.Token)) != 0)
		{
			if (output.Length + num > 262144)
			{
				throw new InvalidDataException("Update metadata too large.");
			}
			output.Write(buffer, 0, num);
		}
		return output.ToArray();
	}

	private static async Task<byte[]> ReadUrl(string url)
	{
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
		request.Headers.UserAgent.ParseAdd("CharliVision/1.7.4");
		request.Headers.CacheControl = new CacheControlHeaderValue
		{
			NoCache = true,
			MaxAge = TimeSpan.Zero
		};
		using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
		response.EnsureSuccessStatusCode();
		long? contentLength = response.Content.Headers.ContentLength;
		if (contentLength.HasValue)
		{
			long valueOrDefault = contentLength.GetValueOrDefault();
			if (valueOrDefault > 262144)
			{
				throw new InvalidDataException("Update metadata too large.");
			}
		}
		using Stream input = await response.Content.ReadAsStreamAsync();
		return await ReadBounded(input);
	}

	private static async Task<(string Tag, string Base)> ResolveRelease()
	{
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Head, "https://github.com/yousefayat732-prog/Charli-Vision/releases/latest");
		request.Headers.UserAgent.ParseAdd("CharliVision/1.7.4");
		request.Headers.CacheControl = new CacheControlHeaderValue
		{
			NoCache = true,
			MaxAge = TimeSpan.Zero
		};
		using HttpResponseMessage httpResponseMessage = await RedirectHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
		int statusCode = (int)httpResponseMessage.StatusCode;
		if (statusCode != 301 && statusCode != 302 && statusCode != 303 && statusCode != 307 && statusCode != 308)
		{
			throw new InvalidDataException("No stable release redirect returned.");
		}
		string text = StableRedirectTag(httpResponseMessage.Headers.Location);
		return (Tag: text, Base: StableReleaseBase(text));
	}

	internal static bool ValidAsset(VelopackAsset a)
	{
		if (a.PackageId == "CharliVision.Desktop" && a.FileName == Path.GetFileName(a.FileName) && a.FileName.StartsWith("CharliVision.Desktop-", StringComparison.Ordinal) && a.FileName.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) && a.Size > 0 && a.Size <= 650000000)
		{
			string sHA = a.SHA256;
			if (sHA != null && sHA.Length == 64)
			{
				return a.SHA256.All(Uri.IsHexDigit);
			}
		}
		return false;
	}

	private static bool Matches(VelopackAsset a, VelopackAsset b)
	{
		if (ValidAsset(a) && ValidAsset(b) && a.FileName == b.FileName && a.Version == b.Version && a.Type == b.Type && a.Size == b.Size && string.Equals(a.SHA1, b.SHA1, StringComparison.OrdinalIgnoreCase))
		{
			return string.Equals(a.SHA256, b.SHA256, StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	internal static void RejectAmbiguousMetadata(byte[] raw)
	{
		using JsonDocument doc = JsonDocument.Parse(raw);
		static void Check(JsonElement node)
		{
			if (node.ValueKind == JsonValueKind.Object)
			{
				var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (JsonProperty property in node.EnumerateObject())
				{
					if (!names.Add(property.Name)) throw new InvalidDataException("Mehrdeutige Update-Metadaten.");
					Check(property.Value);
				}
			}
			else if (node.ValueKind == JsonValueKind.Array)
				foreach (JsonElement item in node.EnumerateArray()) Check(item);
		}
		Check(doc.RootElement);
	}

	internal static VelopackAsset[] SelectReleaseAssets(VelopackAsset[] assets, string tag)
	{
		StableReleaseBase(tag);
		var selected = assets.Where(a => BelongsToRelease(a, tag)).ToArray();
		if (selected.Count(a => a.Type.ToString() == "Full") != 1 ||
			selected.Count(a => a.Type.ToString() == "Delta") > 1)
			throw new InvalidDataException("Signiertes Vollpaket fehlt oder ist mehrdeutig.");
		return selected;
	}

	private static VelopackAssetFeed Authenticate(byte[] raw, byte[] signature)
	{
		if (!VisionUpdateService.VerifySignedManifest(raw, signature))
		{
			throw new InvalidDataException("Update-Index-Signatur ungültig.");
		}
		RejectAmbiguousMetadata(raw);
		VelopackAssetFeed velopackAssetFeed = VelopackAssetFeed.FromJson(new UTF8Encoding(false, true).GetString(raw));
		if (velopackAssetFeed.Assets == null || velopackAssetFeed.Assets.Length == 0 || velopackAssetFeed.Assets.Any((VelopackAsset a) => !ValidAsset(a)))
		{
			throw new InvalidDataException("Unzulässige signierte Pakete.");
		}
		return velopackAssetFeed;
	}

	public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
	{
		_trusted = Array.Empty<VelopackAsset>();
		if (appId != "CharliVision.Desktop" || channel != "win")
		{
			throw new InvalidDataException("Unbekannte App oder Update-Kanal.");
		}
		_inner = null;
		Exception? last = null;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			try
			{
				(string Tag, string Base) release = await ResolveRelease();
				Task<byte[]> rawTask = ReadUrl(release.Base + "releases.win.json");
				Task<byte[]> signatureTask = ReadUrl(release.Base + "releases.win.json.sig");
				InlineArray2<Task<byte[]>> buffer = default;
				buffer[0] = rawTask;
				buffer[1] = signatureTask;
				await Task.WhenAll<byte[]>(buffer);
				VelopackAsset[] array = SelectReleaseAssets(Authenticate(await rawTask, await signatureTask).Assets, release.Tag);
				_inner = new SimpleWebSource(release.Base);
				_trusted = array;
				return new VelopackAssetFeed
				{
					Assets = array
				};
			}
			catch (Exception ex) when ((ex is HttpRequestException || ex is InvalidDataException || ex is JsonException || ex is TaskCanceledException || ex is InvalidOperationException || ex is KeyNotFoundException) ? true : false)
			{
				last = ex;
				if (attempt < 2)
				{
					await Task.Delay(TimeSpan.FromSeconds((attempt == 0) ? 1 : 3));
				}
			}
		}
		throw new InvalidDataException("Release-Daten vorübergehend nicht verfügbar oder inkonsistent. Bitte erneut prüfen.", last);
	}

	internal static async Task VerifyPackageFileAsync(VelopackAsset entry, string localFile, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		if (!ValidAsset(entry) || (File.GetAttributes(localFile) & FileAttributes.ReparsePoint) != 0)
			throw new InvalidDataException("Ungültiges Updatepaket.");
		using FileStream stream = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan | FileOptions.Asynchronous);
		if (stream.Length != entry.Size || !Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).Equals(entry.SHA256, StringComparison.OrdinalIgnoreCase))
			throw new InvalidDataException("Paket-Prüfsumme ungültig.");
		token.ThrowIfCancellationRequested();
	}

	public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset entry, string localFile, Action<int> progress, CancellationToken cancelToken = default(CancellationToken))
	{
		if (!_trusted.Any((VelopackAsset a) => Matches(a, entry)))
		{
			throw new InvalidDataException("Paket ist nicht im signierten Index.");
		}
		try
		{
			await (_inner ?? throw new InvalidDataException("Keine authentifizierte Updatequelle.")).DownloadReleaseEntry(logger, entry, localFile, progress, cancelToken);
			await VerifyPackageFileAsync(entry, localFile, cancelToken);
		}
		catch
		{
			try
			{
				File.Delete(localFile);
			}
			catch
			{
			}
			throw;
		}
	}
}