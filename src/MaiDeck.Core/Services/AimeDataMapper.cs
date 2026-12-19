using System.Globalization;
using System.Text.Json;
using MaiDeck.Models;

namespace MaiDeck.Services;

/// <summary>
/// Turns Aqua Net JSON (card list, playerInfo, profile/export, statistic, playlog/listDetail)
/// into the flat <see cref="AimeSnapshot"/> used by the Aime card page, enriching song data
/// (title/artist/constant) from the local JP 1.71 catalog.
/// </summary>
public static class AimeDataMapper
{
    public static readonly string[] RankLabels = { "D", "C", "B", "BB", "BBB", "A", "AA", "AAA", "S", "S+", "SS", "SS+", "SSS", "SSS+" };

    public static string RankLabel(int? scoreRank) =>
        scoreRank is >= 0 and < 14 ? RankLabels[scoreRank.Value] : "—";

    public static int DifficultyIndex(string? difficulty)
    {
        var s = (difficulty ?? "").Trim().ToLowerInvariant().Replace(" ", "");
        if (s.Contains("re:master") || s.Contains("remaster") || s.Contains("re.master")) return 4;
        if (s.StartsWith("master")) return 3;
        if (s.StartsWith("expert")) return 2;
        if (s.StartsWith("advanced")) return 1;
        if (s.StartsWith("basic")) return 0;
        return -1;
    }

    public static AimeSnapshot Build(
        IReadOnlyList<AimeCardDto> cards,
        AimeCardReadResult cardRead,
        JsonElement playerInfo,
        JsonElement profileExport,
        JsonElement? statistic,
        JsonElement? playlogDetail,
        Catalog? catalog,
        DateTimeOffset fetchedAt,
        IEnumerable<string>? extraWarnings = null)
    {
        var warnings = new List<string>();
        if (extraWarnings is not null) warnings.AddRange(extraWarnings);
        if (catalog is null) warnings.Add("未加载本地日服 1.71 曲库：曲名/定数/等级可能显示不全（不影响读取游戏存档数据）。");

        var snap = new AimeSnapshot
        {
            Cards = cards.ToList(),
            LocalCode = cardRead.AccessCode,
            LocalFilePath = cardRead.FilePath,
            LocalFileError = cardRead.Error,
            LocalSource = cardRead.Source,
            LocalCardKind = cardRead.CardKind,
            LocalReaderName = cardRead.ReaderName,
            FetchedAt = fetchedAt,
            Warnings = warnings,
        };

        if (snap.LocalCode is not null)
        {
            snap.LocalCard = cards.FirstOrDefault(c => c.AccessCodes.Any(a => AimeCardFile.Matches(a, snap.LocalCode)));
            if (snap.LocalCard is null)
                warnings.Add("这张 Aime 卡（" + AimeCardFile.Mask(snap.LocalCode) + "）不在当前 Aqua Net 账号的卡片列表中；仍显示本账号的游戏数据。");
        }
        snap.DisplayCard = snap.LocalCard ?? cards.FirstOrDefault(c => c.IsMasterCard) ?? cards.FirstOrDefault();
        if (cards.Count == 0)
            warnings.Add("Aqua Net 账号下没有已绑定的 Aime 卡。");

        // ---------------- profile (playerInfo + profile/export.userData)
        JsonElement userData = default;
        if (TryProp(profileExport, "userData", out var ud) && ud.ValueKind == JsonValueKind.Object) userData = ud;

        var p = snap.Profile;
        p.UserName = FirstNonEmpty(Str(playerInfo, "userName"), SafeStr(userData, "userName"));
        p.Title = Str(playerInfo, "title");
        p.TitleRarity = Str(playerInfo, "titleRarity");
        p.Comment = Str(playerInfo, "comment");
        p.PlayerId = Int(playerInfo, "playerId");
        p.PlayerRating = Int(playerInfo, "playerRating") ?? IntOrNull(userData, "playerRating");
        p.HighestRating = Int(playerInfo, "highestRating") ?? IntOrNull(userData, "highestRating");
        p.PlayCount = Int(playerInfo, "playCount") ?? IntOrNull(userData, "playCount");
        p.CourseRank = Int(playerInfo, "courseRank");
        p.ClassRank = Int(playerInfo, "classRank");
        p.TotalAwake = Int(playerInfo, "totalAwake");
        p.MusicRating = IntOrNull(userData, "musicRating");
        p.LastPlayDate = FirstNonEmpty(Str(playerInfo, "lastPlayDate"), SafeStr(userData, "lastPlayDate"));
        p.FirstPlayDate = SafeStr(userData, "firstPlayDate");
        p.GameId = FirstNonEmpty(SafeStr(userData, "lastGameId"), Str(profileExport, "gameId"));
        p.AccessCode = SafeStr(userData, "accessCode");
        p.LastRomVersion = SafeStr(userData, "lastRomVersion");
        p.LastDataVersion = SafeStr(userData, "lastDataVersion");
        p.FirstRomVersion = SafeStr(userData, "firstRomVersion");

        // ---------------- statistics
        if (statistic is { ValueKind: JsonValueKind.Object } st)
        {
            var s = snap.Stats;
            s.Total = IntOrNull(st, "total");
            s.Clear = IntOrNull(st, "clear") ?? 0;
            s.FullCombo = IntOrNull(st, "fullCombo") ?? 0;
            s.FullComboPlus = IntOrNull(st, "fullComboPlus") ?? 0;
            s.FullSync = IntOrNull(st, "fullSync") ?? 0;
            s.FullSyncPlus = IntOrNull(st, "fullSyncPlus") ?? 0;
            s.FullSyncDx = IntOrNull(st, "fullSyncDx") ?? 0;
            s.FullSyncDxPlus = IntOrNull(st, "fullSyncDxPlus") ?? 0;
            s.AllPerfect = IntOrNull(st, "allPerfect") ?? 0;
            s.AllPerfectPlus = IntOrNull(st, "allPerfectPlus") ?? 0;
            s.RankS = IntOrNull(st, "rankS") ?? 0;
            s.RankSp = IntOrNull(st, "rankSP") ?? 0;
            s.RankSs = IntOrNull(st, "rankSS") ?? 0;
            s.RankSsp = IntOrNull(st, "rankSSP") ?? 0;
            s.RankSss = IntOrNull(st, "rankSSS") ?? 0;
            s.RankSssp = IntOrNull(st, "rankSSSP") ?? 0;
        }

        // ---------------- recent plays (playlog/listDetail content[])
        if (playlogDetail is { ValueKind: JsonValueKind.Object } pd)
        {
            foreach (var item in ArrayOf(pd, "content"))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var music = ObjOf(item, "music");
                var summary = ObjOf(item, "summary");
                var chart = ObjOf(item, "chart");
                var detail = ObjOf(chart, "detail");
                var userInfo = ObjOf(item, "userInfo");
                var badge = ObjOf(item, "badge");

                var musicId = IntOrNull(music, "id") ?? 0;
                var diffRaw = Str(music, "difficulty");
                var diffIdx = DifficultyIndex(diffRaw);
                var song = catalog?.GetSong(musicId);
                var catChart = song?.GetChart(diffIdx);
                var levelText = catChart?.LevelText ?? "";
                if (string.IsNullOrWhiteSpace(levelText) || levelText == "0.0") levelText = Str(music, "level");

                var play = new AimePlay
                {
                    Id = IntOrNull(item, "id") ?? 0,
                    MusicId = musicId,
                    Title = FirstNonEmpty(Str(music, "title"), song?.Title ?? ""),
                    Artist = FirstNonEmpty(Str(music, "artist"), song?.Artist ?? ""),
                    DifficultyIndex = Math.Max(0, diffIdx),
                    Difficulty = diffIdx >= 0 ? Catalog.DifficultyNames[diffIdx] : (string.IsNullOrWhiteSpace(diffRaw) ? "—" : diffRaw.ToUpperInvariant()),
                    LevelText = levelText,
                    Constant = catChart is { Constant: > 0 } ? catChart.Constant : null,
                    AchievementRaw = IntOrNull(summary, "achievement") ?? 0,
                    ScoreRank = IntOrNull(summary, "scoreRank"),
                    DxScore = IntOrNull(summary, "dxScore") ?? 0,
                    MaxDxScore = IntOrNull(summary, "maxDxScore") ?? 0,
                    MaxCombo = IntOrNull(summary, "maxCombo") ?? 0,
                    TotalCombo = IntOrNull(summary, "totalCombo") ?? 0,
                    MaxSync = IntOrNull(summary, "maxSync") ?? 0,
                    TotalSync = IntOrNull(summary, "totalSync") ?? 0,
                    FastCount = IntOrNull(chart, "fastCount") ?? 0,
                    LateCount = IntOrNull(chart, "lateCount") ?? 0,
                    PlayDate = FormatDate(Str(summary, "playDate")),
                    Track = IntOrNull(summary, "track") ?? 0,
                    BeforeRating = IntOrNull(userInfo, "beforeRating"),
                    AfterRating = IntOrNull(userInfo, "afterRating"),
                    BeforeDxRating = IntOrNull(userInfo, "beforeDeluxRating"),
                    AfterDxRating = IntOrNull(userInfo, "afterDeluxRating"),
                    IsNewRecord = BoolOf(badge, "isAchieveNewRecord") || BoolOf(badge, "isDeluxscoreNewRecord"),
                };
                play.RankLabel = RankLabel(play.ScoreRank);

                if (detail.ValueKind == JsonValueKind.Object)
                {
                    foreach (var noteType in new[] { "tapNote", "holdNote", "slideNote", "touchNote", "breakNote" })
                    {
                        var n = ObjOf(detail, noteType);
                        if (n.ValueKind != JsonValueKind.Object) continue;
                        play.CriticalPerfect += IntOrNull(n, "criticalPerfect") ?? 0;
                        play.Perfect += IntOrNull(n, "perfect") ?? 0;
                        play.Great += IntOrNull(n, "great") ?? 0;
                        play.Good += IntOrNull(n, "good") ?? 0;
                        play.Miss += IntOrNull(n, "miss") ?? 0;
                    }
                }
                snap.RecentPlays.Add(play);
            }
        }

        // ---------------- played chart scores (profile/export.userMusicDetailList)
        foreach (var s in ArrayOf(profileExport, "userMusicDetailList"))
        {
            if (s.ValueKind != JsonValueKind.Object) continue;
            var musicId = IntOrNull(s, "musicId") ?? 0;
            var diffIdx = Math.Clamp(IntOrNull(s, "level") ?? 0, 0, 4);
            var song = catalog?.GetSong(musicId);
            var catChart = song?.GetChart(diffIdx);
            var score = new AimeScore
            {
                MusicId = musicId,
                Title = song?.Title ?? $"#{musicId}",
                Artist = song?.Artist ?? "",
                DifficultyIndex = diffIdx,
                Difficulty = Catalog.DifficultyNames[diffIdx],
                LevelText = catChart?.LevelText ?? "",
                Constant = catChart is { Constant: > 0 } ? catChart.Constant : null,
                AchievementRaw = IntOrNull(s, "achievement") ?? 0,
                ScoreRank = IntOrNull(s, "scoreRank") ?? 0,
                PlayCount = IntOrNull(s, "playCount") ?? 0,
                DxScore = IntOrNull(s, "deluxscoreMax") ?? 0,
                IsFullCombo = (IntOrNull(s, "comboStatus") ?? 0) > 0,
                IsFullSync = (IntOrNull(s, "syncStatus") ?? 0) > 0,
            };
            score.RankLabel = RankLabel(score.ScoreRank);
            snap.Scores.Add(score);
        }
        snap.Scores = snap.Scores.OrderByDescending(x => x.AchievementRaw).ThenBy(x => x.MusicId).ToList();

        return snap;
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

    private static JsonElement ObjOf(JsonElement obj, string name) =>
        TryProp(obj, name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    private static IEnumerable<JsonElement> ArrayOf(JsonElement obj, string name)
    {
        if (!TryProp(obj, name, out var v) || v.ValueKind != JsonValueKind.Array) return Enumerable.Empty<JsonElement>();
        return v.EnumerateArray();
    }

    private static string Str(JsonElement obj, string name)
    {
        if (!TryProp(obj, name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => (v.GetString() ?? "").Trim(),
            JsonValueKind.Number => v.ToString(),
            _ => "",
        };
    }

    private static string SafeStr(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object ? Str(obj, name) : "";

    private static int? IntOrNull(JsonElement obj, string name)
    {
        if (!TryProp(obj, name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    private static int? Int(JsonElement obj, string name) => IntOrNull(obj, name);

    private static bool BoolOf(JsonElement obj, string name)
    {
        if (!TryProp(obj, name, out var v)) return false;
        return v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b) && b);
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v!.Trim();
        return "";
    }

    private static string FormatDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt))
            return dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return raw.Trim();
    }
}
