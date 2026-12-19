using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace MaiDeck.Services;

/// <summary>
/// Resolves jacket images for B50 entries / catalog / custom charts.
/// Order: local LocalAssets override (incl. our A002) -> extracted JP cache
/// (assets/jackets) -> Aqua Net static host (best effort) -> default cover.
/// Never throws for missing images.
/// </summary>
public sealed class JacketService
{
    private const string AssetsHost = "https://static.msm.moe/";
    private static readonly string[] Exts = { ".png", ".jpg", ".jpeg", ".webp" };
    private static readonly Regex UiJacketRegex = new(@"ui_jacket_(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly GamePaths _paths;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, bool> _negative = new();
    private readonly object _cacheLock = new();
    private readonly object _zipLock = new();
    private ZipArchive? _jacketZip;
    private bool _jacketZipTried;
    private readonly Func<int, byte[]?>? _embeddedJacket;
    private readonly Func<byte[]>? _defaultCoverLoader;

    public JacketService(GamePaths paths, HttpMessageHandler? handler = null,
        Func<int, byte[]?>? embeddedJacket = null, Func<byte[]>? defaultCover = null)
    {
        _paths = paths;
        _embeddedJacket = embeddedJacket;
        _defaultCoverLoader = defaultCover;
        _http = handler is null
            ? new HttpClient { Timeout = TimeSpan.FromSeconds(2.5) }
            : new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2.5) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MaiDeck/1.0");
    }

    public static string UrlFor(int musicId) => $"/api/jacket/{musicId:000000}";

    /// <summary>Turn an incoming id (may be 12023, "012023", "ui_jacket_012023.png") into numeric id.</summary>
    public static bool TryParseId(string? raw, out int numeric)
    {
        numeric = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        var m = UiJacketRegex.Match(s);
        if (m.Success) s = m.Groups[1].Value;
        var digits = new string(s.Where(char.IsDigit).ToArray());
        return digits.Length > 0 && int.TryParse(digits, out numeric);
    }

    private static string Key(int num) => $"{num:000000}";

    private static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        _ => "application/octet-stream",
    };

    private byte[] DefaultCover()
    {
        if (_defaultCoverLoader is not null)
        {
            try
            {
                var data = _defaultCoverLoader();
                if (data is { Length: > 0 }) return data;
            }
            catch
            {
                // fall through to file
            }
        }
        try { return File.ReadAllBytes(_paths.DefaultCover); }
        catch { return Array.Empty<byte>(); }
    }

    private static IEnumerable<string> CandidateNames(string rawKey, string aliasKey)
    {
        var names = new List<string>();
        foreach (var k in new[] { rawKey, aliasKey })
        {
            names.Add(k);
            var unpadded = k.TrimStart('0');
            if (unpadded.Length > 0 && unpadded != k) names.Add(unpadded);
            names.Add("ui_jacket_" + k);
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>All LocalAssets folders that AquaMai's LoadLocalImages reads (A002 first, then the rest).</summary>
    private List<string> LocalAssetDirs()
    {
        var dirs = new List<string>();
        var sa = _paths.StreamingAssets;
        if (string.IsNullOrEmpty(sa)) return dirs;
        try
        {
            var all = Directory.EnumerateDirectories(sa, "A???")
                .OrderBy(d => Path.GetFileName(d) == GamePaths.CustomDataDir ? 0 : 1)
                .ThenBy(d => Path.GetFileName(d), StringComparer.Ordinal);
            foreach (var d in all)
            {
                var la = Path.Combine(d, "LocalAssets");
                if (Directory.Exists(la)) dirs.Add(la);
            }
            // game-root LocalAssets (Package/LocalAssets) has the highest AquaMai priority
            var pkg = _paths.PackageDir;
            if (!string.IsNullOrEmpty(pkg))
            {
                var rootLa = Path.Combine(pkg, "LocalAssets");
                if (Directory.Exists(rootLa)) dirs.Add(rootLa);
            }
        }
        catch
        {
            // ignore
        }
        return dirs;
    }

    private (byte[] Bytes, string ContentType)? FindLocal(int numeric, string key, string aliasKey)
    {
        var names = CandidateNames(key, aliasKey).ToList();
        foreach (var dir in LocalAssetDirs())
        {
            foreach (var name in names)
            {
                foreach (var ext in Exts)
                {
                    var p = Path.Combine(dir, name + ext);
                    try
                    {
                        if (File.Exists(p) && new FileInfo(p).Length > 100)
                            return (File.ReadAllBytes(p), ContentTypeFor(p));
                    }
                    catch
                    {
                        // try next candidate
                    }
                }
            }
        }
        return null;
    }

    private (byte[] Bytes, string ContentType)? FindCache(int numeric, string key, string aliasKey)
    {
        // The jacket cache is extracted from the game's AssetBundleImages and is keyed by
        // musicId % 10000 (same as ui_jacket_XXXXXX.ab / ui_jacket_XXXXXX_s.ab). DX songs and
        // official songs with id >= 10000 (e.g. MAGiCAL 11365) therefore need the mod-10000 alias
        // ("001365"), not the full id ("011365"). Custom ids keep their own alias first.
        var cacheAlias = Key(numeric % 10000);
        var keys = new[] { cacheAlias, key, aliasKey }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var k in keys)
        {
            foreach (var (name, ctype) in new[] { ($"{k}.jpg", "image/jpeg"), ($"{k}.png", "image/png") })
            {
                var p = Path.Combine(_paths.JacketCacheDir, name);
                try
                {
                    if (File.Exists(p) && new FileInfo(p).Length > 500)
                        return (File.ReadAllBytes(p), ctype);
                }
                catch
                {
                    // try next
                }
            }
        }
        return FindCacheInZip(keys);
    }

    private (byte[] Bytes, string ContentType)? FindCacheInZip(List<string> keys)
    {
        var path = _paths.JacketArchivePath;
        if (!File.Exists(path)) return null;
        lock (_zipLock)
        {
            try
            {
                if (_jacketZip is null && !_jacketZipTried)
                {
                    _jacketZipTried = true;
                    _jacketZip = ZipFile.OpenRead(path);
                }
                if (_jacketZip is null) return null;
                foreach (var k in keys)
                {
                    foreach (var (ext, ctype) in new[] { (".jpg", "image/jpeg"), (".png", "image/png") })
                    {
                        var entry = _jacketZip.GetEntry(k + ext);
                        if (entry is null || entry.Length < 500) continue;
                        using var s = entry.Open();
                        using var ms = new MemoryStream();
                        s.CopyTo(ms);
                        return (ms.ToArray(), ctype);
                    }
                }
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private async Task<(byte[] Bytes, string ContentType)?> TryRemoteAsync(string key)
    {
        if (_negative.ContainsKey(key)) return null;
        try
        {
            using var resp = await _http.GetAsync(AssetsHost + "mai2/jacket/" + key + ".png").ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _negative[key] = true;
                return null;
            }
            var ctype = resp.Content.Headers.ContentType?.MediaType ?? "";
            var data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (data.Length < 300 || !ctype.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                _negative[key] = true;
                return null;
            }
            try
            {
                lock (_cacheLock)
                {
                    Directory.CreateDirectory(_paths.JacketCacheDir);
                    var target = Path.Combine(_paths.JacketCacheDir, key + ".png");
                    var tmp = target + ".tmp";
                    File.WriteAllBytes(tmp, data);
                    File.Move(tmp, target, overwrite: true);
                }
            }
            catch
            {
                // caching is optional
            }
            return (data, "image/png");
        }
        catch
        {
            _negative[key] = true;
            return null;
        }
    }

    public async Task<(byte[] Bytes, string ContentType)> GetAsync(int musicId, bool allowRemote = true)
    {
        var key = Key(musicId);
        // The game looks up custom-chart jackets by (musicId % 10000); official songs use their own id.
        // Only custom ids in our 200000+ range may fall back to the alias, otherwise e.g. 012023 would
        // wrongly pick up the unrelated old jacket 002023.
        var useAlias = musicId >= 200000;
        var aliasKey = useAlias ? Key(musicId % 10000) : key;

        var local = FindLocal(musicId, key, aliasKey);
        if (local is not null) return local.Value;

        // Images embedded in the single-file desktop executable (all JP 1.71 official jackets).
        if (_embeddedJacket is not null)
        {
            try
            {
                var emb = _embeddedJacket(musicId);
                if (emb is { Length: > 300 }) return (emb, "image/jpeg");
            }
            catch
            {
                // fall through
            }
        }

        var cache = FindCache(musicId, key, aliasKey);
        if (cache is not null) return cache.Value;

        if (allowRemote)
        {
            var remote = await TryRemoteAsync(key).ConfigureAwait(false);
            if (remote is not null) return remote.Value;
            // alias might be the request for a mod-10000 style id
            if (useAlias && aliasKey != key)
            {
                remote = await TryRemoteAsync(aliasKey).ConfigureAwait(false);
                if (remote is not null) return remote.Value;
            }
        }

        var fallback = DefaultCover();
        return (fallback, fallback.Length > 0 ? "image/png" : "application/octet-stream");
    }
}
