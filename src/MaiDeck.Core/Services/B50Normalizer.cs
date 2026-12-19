using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MaiDeck.Models;

namespace MaiDeck.Services;

/// <summary>
/// Turns raw Aqua Net <c>playerInfo</c> + <c>rating</c> JSON into the frozen B50 payload
/// described in docs/API_CONTRACT.md §2.
///
/// The normaliser is deliberately defensive about the raw field shapes (musicId vs
/// music.id, numeric vs string difficulty, ratingBase as int/float/missing, score as
/// raw ×10000 or a percentage, rating missing, ...).  It only uses BCL types plus the
/// <see cref="Catalog"/> duck type provided by MaiDeck.
/// </summary>
public static class B50Normalizer
{
    public const string GameVersion = AquaNetClient.GameVersionLabel;

    /// <summary>0 BASIC, 1 ADVANCED, 2 EXPERT, 3 MASTER, 4 Re:MASTER.</summary>
    public static readonly string[] DifficultyNames = { "BASIC", "ADVANCED", "EXPERT", "MASTER", "Re:MASTER" };

    private static readonly string[] ProfileKeys =
    {
        "userName", "username", "playerName", "player_name", "playerRating", "player_rating",
        "highestRating", "highest_rating", "playCount", "play_count", "iconId", "icon_id",
    };

    private static readonly string[] RatingTopKeys =
    {
        "bestRatingList", "best_rating_list", "best35", "bestList", "bestRating",
        "newRatingList", "new_rating_list", "new15", "newList", "newRating", "rating",
    };

    private static readonly string[] BestListKeys =
        { "bestRatingList", "best_rating_list", "best35", "bestList", "bestRating" };

    private static readonly string[] NewListKeys =
        { "newRatingList", "new_rating_list", "new15", "newList", "newRating" };

    // (minimum raw score, coefficient) - confirmed against Aqua Net's web JS / maimai DX formula.
    private static readonly (int Threshold, double Coefficient)[] RatingCoefficients =
    {
        (1005000, 22.4),
        (1000000, 21.6),
        (995000, 21.1),
        (990000, 20.8),
        (980000, 20.3),
        (970000, 20.0),
        (960000, 17.6),
        (950000, 16.8),
        (940000, 15.2),
        (900000, 13.6),
        (800000, 12.0),
        (750000, 11.2),
        (700000, 10.4),
        (600000, 9.6),
        (500000, 8.0),
    };

    private static readonly (int Threshold, string Label)[] RankThresholds =
    {
        (1005000, "SSS+"),
        (1000000, "SSS"),
        (995000, "SS+"),
        (990000, "SS"),
        (985000, "S+"),
        (980000, "S"),
        (950000, "AAA"),
        (920000, "AA"),
        (900000, "A"),
        (800000, "BBB"),
        (700000, "BB"),
        (600000, "B"),
        (500000, "C"),
    };

    // ------------------------------------------------------------------ public helpers

    /// <summary>Aqua Net / msm.moe jacket-less icon URL for a numeric icon id (6-digit padded).</summary>
    public static string? ProfileIconUrl(int? iconId)
    {
        if (iconId is null || iconId.Value < 0) return null;
        return $"{AquaNetClient.AssetsHost}mai2/icon/UI_Icon_{iconId.Value:000000}.png";
    }

    /// <summary>``"日服 1.71 · MAGiCAL"`` (or just ``"日服 1.71"`` without a catalog).</summary>
    public static string VersionLabel(Catalog? catalog)
    {
        var baseLabel = $"日服 {GameVersion}";
        if (catalog is null) return baseLabel;
        var name = catalog.LatestVersion?.Name;
        if (string.IsNullOrWhiteSpace(name) && catalog.LatestVersion is not null)
            name = catalog.VersionName(catalog.LatestVersion.Id);
        return string.IsNullOrWhiteSpace(name) ? baseLabel : $"{baseLabel} · {name.Trim()}";
    }

    /// <summary>``0`` → "BASIC" … ``4`` → "Re:MASTER"; null for invalid indexes.</summary>
    public static string? DifficultyName(int? index)
    {
        if (index is null) return null;
        var i = index.Value;
        return i >= 0 && i < DifficultyNames.Length ? DifficultyNames[i] : null;
    }

    /// <summary>
    /// Normalise a difficulty given as index 0..4, numeric string, or name
    /// ("MASTER", "Master", "Re:MASTER", "Re:Master", "remaster", full-width colon, ...).
    /// Returns null when it cannot be mapped.
    /// </summary>
    public static int? NormalizeDifficultyIndex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            if (double.IsFinite(number) && number == Math.Floor(number) && number >= 0 && number <= 4)
                return (int)number;
            return null;
        }
        var compact = new string(text.ToLowerInvariant()
            .Where(ch => ch is not (':' or '：' or ' ' or '_' or '-' or '\t' or '\u3000'))
            .ToArray());
        return compact switch
        {
            "basic" or "beginner" => 0,
            "advanced" or "advance" => 1,
            "expert" => 2,
            "master" => 3,
            "remaster" => 4,
            _ => null,
        };
    }

    /// <summary>Maimai DX achievement coefficient for a raw score (achievement × 10000).</summary>
    public static double RatingCoefficient(int score)
    {
        foreach (var (threshold, coefficient) in RatingCoefficients)
            if (score >= threshold) return coefficient;
        return 7.0;
    }

    /// <summary>
    /// Single-chart rating: <c>floor(constant × achievement/100 × coefficient)</c>, where
    /// <paramref name="score"/> is the raw achievement × 10000 (1005000 = 100.5%).
    /// </summary>
    public static int? CalcRating(double constant, int score)
    {
        if (!double.IsFinite(constant) || constant <= 0 || score < 0) return null;
        var coefficient = RatingCoefficient(score);
        var value = constant * (score / 10000.0) / 100.0 * coefficient;
        // The tiny epsilon only guards against binary floating point landing just below an
        // integer (e.g. 314.99999999999994 instead of 315).
        return (int)Math.Floor(value + 1e-9);
    }

    /// <summary>Score rank label for a raw score (×10000), per the API contract.</summary>
    public static string? RankLabel(int? score)
    {
        if (score is null || score.Value < 0) return null;
        var s = score.Value;
        foreach (var (threshold, label) in RankThresholds)
            if (s >= threshold) return label;
        return "D";
    }

    // ------------------------------------------------------------------ Normalize

    /// <summary>
    /// Normalise <c>playerInfo</c> + <c>rating</c> data into a <see cref="B50Payload"/>.
    /// <paramref name="profile"/> may be null or any non-object JSON (<c>Undefined</c>, <c>Null</c>);
    /// <paramref name="rating"/> may be an object or any other JSON value (treated as empty).
    /// The returned payload has <c>Ok = true</c>, <c>Demo = false</c> and a current
    /// <c>FetchedAt</c>; the caller can override them.
    /// </summary>
    public static B50Payload Normalize(JsonElement? profile, JsonElement rating, Catalog? catalog)
    {
        var warnings = new List<string>();
        if (catalog is null) warnings.Add("未加载本地曲库，曲目资料（艺术家/版本/定数）可能不完整");

        var profileEl = default(JsonElement);
        var hasProfile = profile is { } p && p.ValueKind == JsonValueKind.Object;
        if (hasProfile)
        {
            profileEl = profile!.Value;
            if (!HasAnyKey(profileEl, ProfileKeys)
                && TryValue(profileEl, "data", out var nestedProfile)
                && nestedProfile.ValueKind == JsonValueKind.Object)
            {
                profileEl = nestedProfile;
            }
        }

        var ratingEl = rating;
        if (ratingEl.ValueKind == JsonValueKind.Object
            && !HasAnyKey(ratingEl, RatingTopKeys)
            && TryValue(ratingEl, "data", out var nestedRating)
            && nestedRating.ValueKind == JsonValueKind.Object)
        {
            ratingEl = nestedRating;
        }

        List<JsonElement> rawBest;
        List<JsonElement> rawNew;
        if (ratingEl.ValueKind != JsonValueKind.Object)
        {
            warnings.Add("Rating 数据为空或格式异常，已按空列表处理");
            rawBest = new List<JsonElement>();
            rawNew = new List<JsonElement>();
        }
        else
        {
            rawBest = ReadRatingList(ratingEl, BestListKeys, "Best 35", warnings);
            rawNew = ReadRatingList(ratingEl, NewListKeys, "New 15", warnings);
        }

        var best35 = NormalizeList(rawBest, false, catalog, warnings);
        var new15 = NormalizeList(rawNew, true, catalog, warnings);

        var bestTotal = 0;
        foreach (var e in best35) bestTotal += e.Rating ?? 0;
        var newTotal = 0;
        foreach (var e in new15) newTotal += e.Rating ?? 0;
        var total = bestTotal + newTotal;

        // ---- player summary ------------------------------------------------------
        string? userName = null;
        int? profileRating = null;
        int? highestRating = null;
        int? playCount = null;
        int? iconId = null;
        if (hasProfile)
        {
            userName = GetString(profileEl, "userName", "username", "playerName", "player_name", "nickname", "name");
            profileRating = GetInt(profileEl, "playerRating", "player_rating") ?? GetInt(profileEl, "rating");
            highestRating = GetInt(profileEl, "highestRating", "highest_rating", "highestRatingValue", "maxRating");
            playCount = GetInt(profileEl, "playCount", "play_count", "playcount", "playTimes");
            iconId = GetInt(profileEl, "iconId", "icon_id", "icon");
        }
        if (profileRating is not null && profileRating.Value != total)
        {
            warnings.Add($"玩家资料 Rating（{profileRating.Value}）与 B50 合计（{total}）不一致，已以玩家资料为准");
        }
        var ratingValue = profileRating ?? total;

        var player = new B50Player
        {
            UserName = userName,
            Rating = ratingValue,
            HighestRating = highestRating,
            PlayCount = playCount,
            IconId = iconId,
            IconUrl = ProfileIconUrl(iconId),
            VersionLabel = VersionLabel(catalog),
        };
        var totals = new B50Totals { Best35 = bestTotal, New15 = newTotal, Total = total };

        return new B50Payload
        {
            Ok = true,
            Demo = false,
            FetchedAt = TruncateToSeconds(DateTimeOffset.Now),
            Player = player,
            Best35 = best35,
            New15 = new15,
            Totals = totals,
            Warnings = warnings,
        };
    }

    /// <summary>Drop sub-second ticks so the JSON timestamp matches the contract example.</summary>
    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
        => new(value.Ticks - (value.Ticks % TimeSpan.TicksPerSecond), value.Offset);

    // ------------------------------------------------------------------ list handling

    private static List<JsonElement> ReadRatingList(JsonElement obj, string[] keys, string label, List<string> warnings)
    {
        foreach (var key in keys)
        {
            if (!TryProp(obj, key, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().ToList();
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                warnings.Add($"Rating 数据的 {key}（{label}）为空，已按 0 首处理");
                return new List<JsonElement>();
            }
            warnings.Add($"Rating 数据的 {key}（{label}）不是数组，已忽略");
            return new List<JsonElement>();
        }
        warnings.Add($"Rating 数据缺少 {keys[0]}（{label}）");
        return new List<JsonElement>();
    }

    private static List<B50Entry> NormalizeList(
        List<JsonElement> rawItems, bool isNew, Catalog? catalog, List<string> warnings)
    {
        var entries = new List<B50Entry>();
        for (var i = 0; i < rawItems.Count; i++)
        {
            var entry = NormalizeItem(rawItems[i], isNew, catalog, warnings);
            if (entry is null)
            {
                warnings.Add($"第 {i + 1} 个 Rating 条目无法解析，已跳过");
                continue;
            }
            entries.Add(entry);
        }
        // Stable sort by single-chart rating descending.  LINQ OrderByDescending is stable, so
        // ties keep the server's original order; entries without a rating go last.
        var sorted = entries.OrderByDescending(e => e.Rating ?? int.MinValue).ToList();
        for (var i = 0; i < sorted.Count; i++) sorted[i].Rank = i + 1;
        return sorted;
    }

    private static B50Entry? NormalizeItem(JsonElement raw, bool isNew, Catalog? catalog, List<string> warnings)
    {
        if (raw.ValueKind is not (JsonValueKind.Object or JsonValueKind.Number or JsonValueKind.String))
            return null;

        var item = raw;
        var music = default(JsonElement);
        var musicEl = default(JsonElement);
        var hasMusic = raw.ValueKind == JsonValueKind.Object
                       && TryValue(raw, "music", out musicEl)
                       && musicEl.ValueKind == JsonValueKind.Object;
        if (hasMusic) music = musicEl;

        // ---- musicId -------------------------------------------------------------
        int? musicId;
        if (raw.ValueKind == JsonValueKind.Object)
        {
            musicId = GetInt(item, "musicId", "music_id", "musicID", "songId", "song_id");
            if (musicId is null && hasMusic) musicId = GetInt(music, "id", "musicId", "music_id");
            if (musicId is null) musicId = GetInt(item, "id");
        }
        else
        {
            musicId = ElementToInt(raw);
        }
        if (musicId is null || musicId.Value <= 0)
        {
            warnings.Add("服务端返回了缺少有效 musicId 的条目，已跳过");
            return null;
        }
        var id = musicId.Value;
        var song = catalog?.GetSong(id);

        // ---- title / artist / genre / version ------------------------------------
        var title = GetString(item, "musicName", "music_name", "title", "songName", "song_name", "songTitle", "song_title", "name")
                    ?? (hasMusic ? GetString(music, "title", "musicName", "name") : null)
                    ?? NonEmpty(song?.Title);

        string? artist = NonEmpty(song?.Artist)
                         ?? GetString(item, "artist", "artistName", "artist_name")
                         ?? (hasMusic ? GetString(music, "artist", "artistName", "artist_name") : null);

        string? genre = NonEmpty(song?.GenreName)
                        ?? GetString(item, "genre", "genreName", "genre_name")
                        ?? (hasMusic ? GetString(music, "genre", "genreName", "genre_name") : null);

        int? versionId;
        string? versionName;
        if (song is not null)
        {
            versionId = song.AddVersionId;
            versionName = NonEmpty(song.AddVersionName);
        }
        else
        {
            versionId = GetInt(item, "versionId", "version_id", "addVersionId", "add_version_id");
            versionName = null;
        }
        if (versionId is null && hasMusic)
            versionId = GetInt(music, "versionId", "version_id", "addVersionId", "add_version_id");
        versionName ??= GetString(item, "versionName", "version_name", "addVersionName", "add_version_name");
        if (versionName is null && hasMusic)
            versionName = GetString(music, "versionName", "version_name", "addVersionName", "add_version_name");
        if (versionName is null && versionId is not null && catalog is not null)
        {
            var catalogName = catalog.VersionName(versionId.Value);
            if (!string.IsNullOrWhiteSpace(catalogName)) versionName = catalogName.Trim();
        }

        // ---- difficulty ----------------------------------------------------------
        int? difficultyIndex = DifficultyIndexFromElement(item, "level");
        if (difficultyIndex is null) difficultyIndex = DifficultyIndexFromElement(item, "difficultyIndex");
        if (difficultyIndex is null) difficultyIndex = DifficultyIndexFromElement(item, "difficulty_index");
        if (difficultyIndex is null && hasMusic)
        {
            difficultyIndex = DifficultyIndexFromElement(music, "level");
            if (difficultyIndex is null) difficultyIndex = DifficultyIndexFromElement(music, "difficulty");
        }
        if (difficultyIndex is null) difficultyIndex = DifficultyIndexFromElement(item, "difficulty");

        var difficulty = DifficultyName(difficultyIndex);
        Chart? chart = null;
        if (song is not null)
        {
            if (difficultyIndex is not null) chart = song.GetChart(difficultyIndex.Value);
            if (chart is null && difficulty is not null)
            {
                chart = song.Charts.FirstOrDefault(
                    c => string.Equals(c.Difficulty, difficulty, StringComparison.OrdinalIgnoreCase));
            }
            // Catalog placeholders for absent difficulties have no constant/level/enabled flag.
            if (chart is not null && chart.Constant <= 0 && chart.Level <= 0 && !chart.Enabled)
                chart = null;
        }

        // ---- constant / ratingBase / levelText -----------------------------------
        var ratingBaseRaw = GetNumber(item, "ratingBase", "rating_base", "ratingbase");
        if (ratingBaseRaw is null && hasMusic)
            ratingBaseRaw = GetNumber(music, "ratingBase", "rating_base", "ratingbase");

        double? constant = null;
        int? ratingBase = null;
        if (ratingBaseRaw is not null && ratingBaseRaw.Value > 0)
        {
            constant = Math.Round(ratingBaseRaw.Value / 10.0, 2, MidpointRounding.AwayFromZero);
            ratingBase = (int)Math.Round(ratingBaseRaw.Value, MidpointRounding.AwayFromZero);
        }
        if (constant is null && chart is not null && chart.Constant > 0)
        {
            constant = Math.Round(chart.Constant, 2, MidpointRounding.AwayFromZero);
            ratingBase = (int)Math.Round(constant.Value * 10.0, MidpointRounding.AwayFromZero);
        }
        if (constant is null)
        {
            var itemConstant = GetNumber(item, "constant", "chartConstant", "chart_constant");
            if (itemConstant is not null && itemConstant.Value > 0)
            {
                constant = Math.Round(itemConstant.Value, 2, MidpointRounding.AwayFromZero);
                ratingBase ??= (int)Math.Round(constant.Value * 10.0, MidpointRounding.AwayFromZero);
            }
        }

        string? levelText = null;
        if (constant is not null)
        {
            levelText = FormatLevel(constant.Value);
        }
        else
        {
            levelText = GetString(item, "levelText", "level_text", "displayLevel", "display_level");
            if (levelText is null && chart is not null)
            {
                if (!string.IsNullOrWhiteSpace(chart.LevelText) && chart.LevelText != "0.0")
                    levelText = chart.LevelText.Trim();
                else
                    levelText = $"{chart.Level}.{chart.LevelDecimal}";
            }
        }

        // ---- score / achievement -------------------------------------------------
        var scoreRaw = GetNumber(item, "score", "achievementScore", "achievement_score");
        var achievementRaw = GetNumber(item, "achievement", "achievements", "rate", "achievementRate", "achievement_rate");
        if (scoreRaw is not null && scoreRaw.Value > 0 && scoreRaw.Value <= 100.5)
        {
            // Some feeds put the percentage (e.g. 100.5) into "score".
            scoreRaw *= 10000.0;
        }
        if (scoreRaw is null && achievementRaw is not null)
        {
            var percent = achievementRaw.Value > 0 && achievementRaw.Value <= 1.5
                ? achievementRaw.Value * 100.0
                : achievementRaw.Value;
            scoreRaw = percent * 10000.0;
        }
        if (scoreRaw is not null && (scoreRaw.Value < 0 || scoreRaw.Value > int.MaxValue)) scoreRaw = null;
        int? score = scoreRaw is not null
            ? (int)Math.Round(scoreRaw.Value, MidpointRounding.AwayFromZero)
            : null;
        double? achievement;
        if (score is not null)
        {
            achievement = Math.Round(score.Value / 10000.0, 4, MidpointRounding.AwayFromZero);
        }
        else if (achievementRaw is not null)
        {
            var percent = achievementRaw.Value > 0 && achievementRaw.Value <= 1.5
                ? achievementRaw.Value * 100.0
                : achievementRaw.Value;
            achievement = Math.Round(percent, 4, MidpointRounding.AwayFromZero);
        }
        else
        {
            achievement = null;
        }

        // ---- single-chart rating -------------------------------------------------
        int? rating = null;
        var ratingRaw = GetNumber(item, "rating", "singleRating", "single_rating", "ratingValue", "rating_value");
        if (ratingRaw is not null && ratingRaw.Value >= 0 && ratingRaw.Value <= int.MaxValue)
            rating = (int)Math.Round(ratingRaw.Value, MidpointRounding.AwayFromZero);
        else if (constant is not null && score is not null)
            rating = CalcRating(constant.Value, score.Value);

        var label = score is not null ? RankLabel(score) : null;
        var jacket = $"/api/jacket/{id:000000}";

        // ---- warnings -------------------------------------------------------------
        if (catalog is not null && song is null)
            warnings.Add($"本地曲库未找到 musicId={id}（{title ?? "未知曲名"}）的资料，艺术家/版本等信息可能缺失");
        if (title is null) warnings.Add($"musicId={id} 缺少曲名");
        if (difficultyIndex is null)
            warnings.Add($"musicId={id} 缺少难度信息（level/difficulty）");
        else if (song is not null && chart is null)
            warnings.Add($"本地曲库中 musicId={id} 没有 {difficulty} 难度的资料");
        if (constant is null) warnings.Add($"musicId={id} 缺少定数（ratingBase 与本地曲库均无）");
        if (score is null) warnings.Add($"musicId={id} 缺少成绩（score/achievement）");
        if (rating is null && constant is not null && score is not null)
            warnings.Add($"musicId={id} 的单曲 Rating 无法计算");

        return new B50Entry
        {
            Rank = 0, // assigned after sorting
            MusicId = id,
            Title = title,
            Artist = artist,
            DifficultyIndex = difficultyIndex,
            Difficulty = difficulty,
            Constant = constant,
            LevelText = levelText,
            Achievement = achievement,
            Score = score,
            RankLabel = label,
            Rating = rating,
            RatingBase = ratingBase,
            Jacket = jacket,
            Genre = genre,
            VersionId = versionId,
            VersionName = versionName,
            IsNew = isNew,
        };
    }

    // ------------------------------------------------------------------ JSON helpers

    private static bool TryProp(JsonElement obj, string name, out JsonElement value)
    {
        value = default;
        if (obj.ValueKind != JsonValueKind.Object) return false;
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        return false;
    }

    private static bool TryValue(JsonElement obj, string name, out JsonElement value)
    {
        if (TryProp(obj, name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            return true;
        value = default;
        return false;
    }

    private static bool HasAnyKey(JsonElement obj, string[] keys)
    {
        foreach (var key in keys)
            if (TryProp(obj, key, out _)) return true;
        return false;
    }

    private static string? GetString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (TryValue(obj, name, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString();
                if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
        }
        return null;
    }

    private static double? GetNumber(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryValue(obj, name, out var v)) continue;
            switch (v.ValueKind)
            {
                case JsonValueKind.Number:
                    if (v.TryGetDouble(out var d) && double.IsFinite(d)) return d;
                    break;
                case JsonValueKind.String:
                    var s = (v.GetString() ?? "").Trim().Replace(",", "");
                    if (s.EndsWith("%", StringComparison.Ordinal)) s = s[..^1].Trim();
                    if (s.Length > 0 && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var sd)
                        && double.IsFinite(sd)) return sd;
                    break;
            }
        }
        return null;
    }

    private static int? GetInt(JsonElement obj, params string[] names)
    {
        var number = GetNumber(obj, names);
        if (number is null) return null;
        if (number.Value > int.MaxValue || number.Value < int.MinValue) return null;
        return (int)Math.Round(number.Value, MidpointRounding.AwayFromZero);
    }

    private static int? ElementToInt(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Number:
                if (el.TryGetDouble(out var d) && double.IsFinite(d) && d >= 0 && d <= int.MaxValue)
                    return (int)Math.Round(d, MidpointRounding.AwayFromZero);
                return null;
            case JsonValueKind.String:
                var s = (el.GetString() ?? "").Trim();
                return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;
            default:
                return null;
        }
    }

    private static int? DifficultyIndexFromElement(JsonElement obj, string name)
    {
        if (!TryValue(obj, name, out var value)) return null;
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                if (value.TryGetDouble(out var d) && double.IsFinite(d) && d == Math.Floor(d) && d >= 0 && d <= 4)
                    return (int)d;
                return null;
            case JsonValueKind.String:
                return NormalizeDifficultyIndex(value.GetString());
            default:
                return null;
        }
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FormatLevel(double constant)
    {
        var rounded = Math.Round(constant, 2, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded * 10 - Math.Round(rounded * 10)) < 1e-9)
            return rounded.ToString("0.0", CultureInfo.InvariantCulture);
        return rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
