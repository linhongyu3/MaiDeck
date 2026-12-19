using System.Text.Json;
using MaiDeck.Models;

namespace MaiDeck.Services;

/// <summary>
/// Deterministic offline example B50 for the demo button (<c>GET /api/b50?demo=1</c>).
///
/// Every song/chart/constant comes from the local JP 1.71 <see cref="Catalog"/>; nothing is
/// hard-coded from another region.  Simulated achievements are realistic and every
/// single-chart rating is produced with the real maimai DX formula
/// (<see cref="B50Normalizer.CalcRating"/>).  The entries are then built by
/// <see cref="B50Normalizer.Normalize"/> so they follow exactly the same normalisation rules
/// as live Aqua Net data.
/// </summary>
public static class DemoB50
{
    /// <summary>Fixed RNG seed: the same catalog always produces the exact same demo.</summary>
    public const int Seed = 20261218;

    public const string DemoUserName = "MaiDeck 演示";
    public const int DemoPlayCount = 1286;
    public const int DemoIconId = 1;
    public const int HighestRatingOffset = 138;
    public const int BestCount = 35;
    public const int NewCount = 15;

    private const int MinScore = 500000;
    private const int MaxScore = 1005000;

    private sealed class Candidate
    {
        public required Song Song { get; init; }
        public required Chart Chart { get; init; }
        public int Score { get; init; }
        public int Rating { get; init; }
    }

    /// <summary>
    /// Deterministic SplitMix64 PRNG.  Avoids any dependence on <see cref="Random"/>'s
    /// implementation details so the demo stays byte-for-byte stable across runtimes.
    /// </summary>
    private sealed class SplitMix64
    {
        private ulong _state;

        public SplitMix64(ulong seed) => _state = seed;

        public double NextDouble()
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / 9007199254740992.0);
        }

        public double Uniform(double min, double max) => min + (max - min) * NextDouble();
    }

    /// <summary>
    /// Build the demo B50 payload.  <paramref name="now"/> overrides the fetch timestamp
    /// (defaults to the current local time).  When the catalog is missing/empty or has too
    /// few usable songs it still returns a valid payload with warnings and as many entries
    /// as it could generate.
    /// </summary>
    public static B50Payload Generate(Catalog catalog, DateTimeOffset? now = null)
    {
        var fetchedAt = now ?? TruncateToSeconds(DateTimeOffset.Now);

        if (catalog is null || catalog.Songs.Count == 0)
        {
            return Empty(catalog, fetchedAt,
                new List<string> { "未加载本地曲库，无法生成示例 Best 35 / New 15 数据" });
        }

        var songs = catalog.Songs.Values.OrderBy(s => s.Id).ToList();

        // Candidate pool: one chart per song - its highest-constant enabled
        // EXPERT / MASTER / Re:MASTER chart.  Utage-only songs (index 0 single charts)
        // are not part of a normal rating list and are skipped.  If a (tiny or synthetic)
        // catalog has no EXPERT+ charts at all, fall back to any enabled chart with a constant.
        List<(Song Song, Chart Chart)> pool = BuildPool(songs, normalOnly: true);
        if (pool.Count == 0) pool = BuildPool(songs, normalOnly: false);
        if (pool.Count == 0)
        {
            return Empty(catalog, fetchedAt,
                new List<string> { "本地曲库中没有可用于生成示例数据的谱面（需要至少 1 首带定数的可用谱面）" });
        }

        var latestId = catalog.LatestVersion?.Id ?? 0;
        if (latestId == 0 && catalog.LatestVersion is null)
        {
            var ids = pool.Select(c => c.Song.AddVersionId).Distinct().ToList();
            if (ids.Count > 0) latestId = ids.Max();
        }
        var latestName = catalog.LatestVersion?.Name?.Trim() ?? "";
        if (latestName.Length == 0)
        {
            var fromCatalog = catalog.VersionName(latestId)?.Trim() ?? "";
            latestName = fromCatalog.Length > 0 ? fromCatalog : $"版本 {latestId}";
        }

        // Simulate one achievement (and therefore one rating) per candidate.  A per-version
        // "affinity" plus light noise makes the Best 35 span many versions instead of only
        // the newest/highest-constant charts; the current version gets a strong affinity so
        // the New 15 looks like a player who practised the new songs.
        var versions = pool.Select(c => c.Song.AddVersionId).Distinct().OrderBy(v => v).ToList();
        var rng = new SplitMix64(Seed);
        var affinity = new Dictionary<int, double>();
        foreach (var version in versions)
        {
            affinity[version] = version == latestId ? rng.Uniform(0.45, 0.60) : rng.Uniform(0.0, 0.50);
        }

        var candidates = new List<Candidate>(pool.Count);
        foreach (var (song, chart) in pool)
        {
            var noise = (rng.NextDouble() + rng.NextDouble() + rng.NextDouble() - 1.5) / 1.5; // -1..1
            var baseAch = 100.5 - Math.Max(0.0, chart.Constant - 13.0) * 0.5;
            var achievement = Math.Clamp(baseAch + affinity[song.AddVersionId] * 0.8 + noise * 0.45, 80.0, 100.5);
            var score = (int)Math.Round(achievement * 10000.0, MidpointRounding.AwayFromZero);
            score = Math.Clamp(score, MinScore, MaxScore);
            var rating = B50Normalizer.CalcRating(chart.Constant, score) ?? 0;
            candidates.Add(new Candidate { Song = song, Chart = chart, Score = score, Rating = rating });
        }

        var ordered = candidates.OrderByDescending(c => c.Rating).ThenBy(c => c.Song.Id).ToList();
        var best = ordered.Take(BestCount).ToList();
        var new15 = ordered.Where(c => c.Song.AddVersionId == latestId).Take(NewCount).ToList();

        var bestItems = new List<object>();
        foreach (var c in best)
        {
            bestItems.Add(new
            {
                musicId = c.Song.Id,
                musicName = c.Song.Title,
                level = c.Chart.Index,
                ratingBase = (int)Math.Round(c.Chart.Constant * 10.0, MidpointRounding.AwayFromZero),
                score = c.Score,
                rating = c.Rating,
            });
        }
        var newItems = new List<object>();
        foreach (var c in new15)
        {
            newItems.Add(new
            {
                musicId = c.Song.Id,
                musicName = c.Song.Title,
                level = c.Chart.Index,
                ratingBase = (int)Math.Round(c.Chart.Constant * 10.0, MidpointRounding.AwayFromZero),
                score = c.Score,
                rating = c.Rating,
            });
        }

        var bestTotal = best.Sum(c => c.Rating);
        var newTotal = new15.Sum(c => c.Rating);
        var total = bestTotal + newTotal;

        var ratingJson = JsonSerializer.Serialize(new
        {
            rating = total,
            bestRatingList = bestItems,
            newRatingList = newItems,
        });
        var profileJson = JsonSerializer.Serialize(new
        {
            userName = DemoUserName,
            playerRating = total,
            highestRating = total + HighestRatingOffset,
            playCount = DemoPlayCount,
            iconId = DemoIconId,
        });

        B50Payload payload;
        using (var ratingDoc = JsonDocument.Parse(ratingJson))
        using (var profileDoc = JsonDocument.Parse(profileJson))
        {
            // Reuse the real normaliser so artist/genre/version/constant/jacket/rankLabel and
            // all totals are produced by exactly the same code path as live data.
            payload = B50Normalizer.Normalize(profileDoc.RootElement, ratingDoc.RootElement, catalog);
        }

        payload.Ok = true;
        payload.Demo = true;
        payload.FetchedAt = fetchedAt;

        if (best.Count < BestCount)
            payload.Warnings.Add($"本地曲库可用曲目不足：Best 35 仅生成 {best.Count} 首（需要 {BestCount} 首）");
        if (new15.Count < NewCount)
            payload.Warnings.Add($"当前版本（{latestName}）可用曲目不足：New 15 仅生成 {new15.Count} 首（需要 {NewCount} 首）");

        return payload;
    }

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
        => new(value.Ticks - (value.Ticks % TimeSpan.TicksPerSecond), value.Offset);

    private static List<(Song Song, Chart Chart)> BuildPool(List<Song> songs, bool normalOnly)
    {
        var pool = new List<(Song Song, Chart Chart)>();
        foreach (var song in songs)
        {
            Chart? best = null;
            foreach (var chart in song.Charts)
            {
                if (!chart.Enabled || !double.IsFinite(chart.Constant) || chart.Constant <= 0) continue;
                if (normalOnly && (chart.Index < 2 || chart.Index > 4)) continue;
                if (best is null
                    || chart.Constant > best.Constant + 1e-9
                    || (Math.Abs(chart.Constant - best.Constant) <= 1e-9 && chart.Index > best.Index))
                {
                    best = chart;
                }
            }
            if (best is not null) pool.Add((song, best));
        }
        return pool;
    }

    private static B50Payload Empty(Catalog? catalog, DateTimeOffset fetchedAt, List<string> warnings)
    {
        return new B50Payload
        {
            Ok = true,
            Demo = true,
            FetchedAt = fetchedAt,
            Player = new B50Player
            {
                UserName = DemoUserName,
                Rating = 0,
                HighestRating = HighestRatingOffset,
                PlayCount = DemoPlayCount,
                IconId = DemoIconId,
                IconUrl = B50Normalizer.ProfileIconUrl(DemoIconId),
                VersionLabel = B50Normalizer.VersionLabel(catalog),
            },
            Best35 = new List<B50Entry>(),
            New15 = new List<B50Entry>(),
            Totals = new B50Totals { Best35 = 0, New15 = 0, Total = 0 },
            Warnings = warnings,
        };
    }
}
