using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaiDeck.Models;

/// <summary>
/// Payload of <c>GET /api/b50</c> (and <c>GET /api/b50?demo=1</c>).
/// Field names follow docs/API_CONTRACT.md §2; explicit <see cref="JsonPropertyNameAttribute"/>
/// attributes keep the JSON contract stable regardless of serializer naming options.
/// </summary>
public sealed class B50Payload
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; } = true;

    [JsonPropertyName("demo")]
    public bool Demo { get; set; }

    /// <summary>ISO-8601 timestamp with UTC offset, e.g. 2026-12-18T18:30:00+08:00.</summary>
    [JsonPropertyName("fetchedAt")]
    public DateTimeOffset FetchedAt { get; set; }

    [JsonPropertyName("player")]
    public B50Player Player { get; set; } = new();

    [JsonPropertyName("best35")]
    public List<B50Entry> Best35 { get; set; } = new();

    [JsonPropertyName("new15")]
    public List<B50Entry> New15 { get; set; } = new();

    [JsonPropertyName("totals")]
    public B50Totals Totals { get; set; } = new();

    [JsonPropertyName("warnings")]
    public List<string> Warnings { get; set; } = new();
}

/// <summary>Player summary shown in the B50 header.</summary>
public sealed class B50Player
{
    [JsonPropertyName("userName")]
    public string? UserName { get; set; }

    [JsonPropertyName("rating")]
    public int Rating { get; set; }

    [JsonPropertyName("highestRating")]
    public int? HighestRating { get; set; }

    [JsonPropertyName("playCount")]
    public int? PlayCount { get; set; }

    [JsonPropertyName("iconId")]
    public int? IconId { get; set; }

    [JsonPropertyName("iconUrl")]
    public string? IconUrl { get; set; }

    [JsonPropertyName("versionLabel")]
    public string VersionLabel { get; set; } = "";
}

/// <summary>One normalised entry of the Best 35 / New 15 lists.</summary>
public sealed class B50Entry
{
    [JsonPropertyName("rank")]
    public int Rank { get; set; }

    [JsonPropertyName("musicId")]
    public int MusicId { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("artist")]
    public string? Artist { get; set; }

    /// <summary>0 BASIC, 1 ADVANCED, 2 EXPERT, 3 MASTER, 4 Re:MASTER.</summary>
    [JsonPropertyName("difficultyIndex")]
    public int? DifficultyIndex { get; set; }

    [JsonPropertyName("difficulty")]
    public string? Difficulty { get; set; }

    /// <summary>Chart constant, e.g. 14.0 (ratingBase / 10).</summary>
    [JsonPropertyName("constant")]
    public double? Constant { get; set; }

    [JsonPropertyName("levelText")]
    public string? LevelText { get; set; }

    /// <summary>Achievement percentage, e.g. 100.5 for 100.5%.</summary>
    [JsonPropertyName("achievement")]
    public double? Achievement { get; set; }

    /// <summary>Raw score: achievement * 10000, e.g. 1005000.</summary>
    [JsonPropertyName("score")]
    public int? Score { get; set; }

    [JsonPropertyName("rankLabel")]
    public string? RankLabel { get; set; }

    [JsonPropertyName("rating")]
    public int? Rating { get; set; }

    /// <summary>Constant * 10 as an integer, e.g. 140 for 14.0.</summary>
    [JsonPropertyName("ratingBase")]
    public int? RatingBase { get; set; }

    [JsonPropertyName("jacket")]
    public string? Jacket { get; set; }

    [JsonPropertyName("genre")]
    public string? Genre { get; set; }

    [JsonPropertyName("versionId")]
    public int? VersionId { get; set; }

    [JsonPropertyName("versionName")]
    public string? VersionName { get; set; }

    [JsonPropertyName("isNew")]
    public bool IsNew { get; set; }
}

/// <summary>Rating sums; Total = Best35 + New15.</summary>
public sealed class B50Totals
{
    [JsonPropertyName("best35")]
    public int Best35 { get; set; }

    [JsonPropertyName("new15")]
    public int New15 { get; set; }

    [JsonPropertyName("total")]
    public int Total { get; set; }
}

/// <summary>Result of a successful Aqua Net email/password login.</summary>
public sealed class AquaLoginResult
{
    [JsonPropertyName("token")]
    public string Token { get; set; } = "";

    /// <summary>Display name returned by Aqua Net (falls back to the email in the client).</summary>
    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    [JsonPropertyName("email")]
    public string Email { get; set; } = "";

    /// <summary>Raw role objects as returned by Aqua Net (shape may evolve server-side).</summary>
    [JsonPropertyName("roles")]
    public List<JsonElement> Roles { get; set; } = new();

    [JsonPropertyName("permissions")]
    public List<JsonElement> Permissions { get; set; } = new();

    /// <summary>Alias kept for callers that use the playerInfo style spelling.</summary>
    [JsonIgnore]
    public string UserName
    {
        get => Username;
        set => Username = value ?? "";
    }
}
