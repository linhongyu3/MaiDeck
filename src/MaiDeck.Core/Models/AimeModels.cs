namespace MaiDeck.Models;

/// <summary>One Aime card bound to the Aqua Net account (from GET /api/card/list).</summary>
public sealed class AimeCardDto
{
    public long Id { get; set; }
    public bool IsMasterCard { get; set; }
    public string RegisterTime { get; set; } = "";
    public string AccessTime { get; set; } = "";
    public List<string> AccessCodes { get; set; } = new();
}

/// <summary>Player profile of the Aime card (merged from playerInfo + profile/export).</summary>
public sealed class AimeProfile
{
    public string UserName { get; set; } = "";
    public string Title { get; set; } = "";
    public string TitleRarity { get; set; } = "";
    public string Comment { get; set; } = "";
    public int? PlayerId { get; set; }
    public int? PlayerRating { get; set; }
    public int? HighestRating { get; set; }
    public int? PlayCount { get; set; }
    public int? CourseRank { get; set; }
    public int? ClassRank { get; set; }
    public int? TotalAwake { get; set; }
    public int? MusicRating { get; set; }
    public string LastPlayDate { get; set; } = "";
    public string FirstPlayDate { get; set; } = "";
    public string GameId { get; set; } = "";
    public string AccessCode { get; set; } = "";
    public string LastRomVersion { get; set; } = "";
    public string LastDataVersion { get; set; } = "";
    public string FirstRomVersion { get; set; } = "";
}

/// <summary>Aggregated play statistics returned by GET /api/game/mai2/statistic.</summary>
public sealed class AimeStats
{
    public int? Total { get; set; }
    public int Clear { get; set; }
    public int FullCombo { get; set; }
    public int FullComboPlus { get; set; }
    public int FullSync { get; set; }
    public int FullSyncPlus { get; set; }
    public int FullSyncDx { get; set; }
    public int FullSyncDxPlus { get; set; }
    public int AllPerfect { get; set; }
    public int AllPerfectPlus { get; set; }
    public int RankS { get; set; }
    public int RankSp { get; set; }
    public int RankSs { get; set; }
    public int RankSsp { get; set; }
    public int RankSss { get; set; }
    public int RankSssp { get; set; }
}

/// <summary>One recent play (from GET /api/game/mai2/playlog/listDetail).</summary>
public sealed class AimePlay
{
    public int Id { get; set; }
    public int MusicId { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Difficulty { get; set; } = "";
    public int DifficultyIndex { get; set; }
    public string LevelText { get; set; } = "";
    public double? Constant { get; set; }
    public int AchievementRaw { get; set; }
    public double Achievement => AchievementRaw / 10000.0;
    public int? ScoreRank { get; set; }
    public string RankLabel { get; set; } = "";
    public int DxScore { get; set; }
    public int MaxDxScore { get; set; }
    public int MaxCombo { get; set; }
    public int TotalCombo { get; set; }
    public int MaxSync { get; set; }
    public int TotalSync { get; set; }
    public int FastCount { get; set; }
    public int LateCount { get; set; }
    public string PlayDate { get; set; } = "";
    public int Track { get; set; }
    public int? BeforeRating { get; set; }
    public int? AfterRating { get; set; }
    public int? BeforeDxRating { get; set; }
    public int? AfterDxRating { get; set; }
    public int CriticalPerfect { get; set; }
    public int Perfect { get; set; }
    public int Great { get; set; }
    public int Good { get; set; }
    public int Miss { get; set; }
    public bool IsNewRecord { get; set; }
}

/// <summary>One played chart score (from profile/export userMusicDetailList).</summary>
public sealed class AimeScore
{
    public int MusicId { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public int DifficultyIndex { get; set; }
    public string Difficulty { get; set; } = "";
    public string LevelText { get; set; } = "";
    public double? Constant { get; set; }
    public int AchievementRaw { get; set; }
    public double Achievement => AchievementRaw / 10000.0;
    public int ScoreRank { get; set; }
    public string RankLabel { get; set; } = "";
    public int PlayCount { get; set; }
    public int DxScore { get; set; }
    public bool IsFullCombo { get; set; }
    public bool IsFullSync { get; set; }
}

/// <summary>Everything shown by the "Aime 卡 · 游戏数据" page for one read.</summary>
public sealed class AimeSnapshot
{
    public List<AimeCardDto> Cards { get; set; } = new();
    /// <summary>Card whose access code matches the local DEVICE\aime.txt.</summary>
    public AimeCardDto? LocalCard { get; set; }
    /// <summary>Card to display: local card, else the account's master card / first card.</summary>
    public AimeCardDto? DisplayCard { get; set; }
    public string? LocalCode { get; set; }
    public string? LocalFilePath { get; set; }
    public string? LocalFileError { get; set; }
    /// <summary>"aime.txt" | "felica.txt" | "reader" | "manual".</summary>
    public string? LocalSource { get; set; }
    public string? LocalCardKind { get; set; }
    public string? LocalReaderName { get; set; }
    public AimeProfile Profile { get; set; } = new();
    public AimeStats Stats { get; set; } = new();
    public List<AimePlay> RecentPlays { get; set; } = new();
    public List<AimeScore> Scores { get; set; } = new();
    public DateTimeOffset FetchedAt { get; set; }
    public List<string> Warnings { get; set; } = new();
}
