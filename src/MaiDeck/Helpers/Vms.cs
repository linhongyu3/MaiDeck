using System.Globalization;
using System.Windows.Media;
using MaiDeck.Models;
using MaiDeck.Services;

namespace MaiDeck.Helpers;

/// <summary>Small palette + brush helper for code-built UI fragments.</summary>
public static class Palette
{
    public static SolidColorBrush B(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static readonly SolidColorBrush Primary = B("#66CCFF");
    public static readonly SolidColorBrush PrimaryDeep = B("#0B7FAD");
    public static readonly SolidColorBrush Ink = B("#0E2433");
    public static readonly SolidColorBrush Muted = B("#5E7A8C");
    public static readonly SolidColorBrush Muted2 = B("#8AA2B2");
    public static readonly SolidColorBrush Danger = B("#D64F4A");
    public static readonly SolidColorBrush Success = B("#0F9D6B");
    public static readonly SolidColorBrush White = B("#FFFFFF");
    public static readonly SolidColorBrush PrimarySoft = B("#EAF8FF");
    public static readonly SolidColorBrush Border = B("#E3F1F9");

    public static readonly string[] DifficultyNames = { "BASIC", "ADVANCED", "EXPERT", "MASTER", "Re:MASTER" };

    public static (Brush Bg, Brush Fg) DifficultyColors(int index) => index switch
    {
        0 => (B("#67C94A"), White),
        1 => (B("#F3983E"), White),
        2 => (B("#F26C6C"), White),
        3 => (B("#B06CE8"), White),
        4 => (B("#EFE6FF"), B("#6B46B8")),
        _ => (B("#E8F3F9"), Muted),
    };

    public static Brush RankColor(string? rank) => rank switch
    {
        "SSS+" or "SSS" => B("#0B86B5"),
        "SS+" or "SS" => B("#1D8FBD"),
        "S+" or "S" => B("#3A9BC2"),
        "AAA" or "AA" or "A" => B("#5A7B8F"),
        _ => Muted2,
    };
}

public sealed class SongCardVm
{
    public string RankText { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string DifficultyText { get; set; } = "";
    public Brush DiffBg { get; set; } = Palette.Muted;
    public Brush DiffFg { get; set; } = Palette.White;
    public string ConstantText { get; set; } = "—";
    public string AchievementText { get; set; } = "—";
    public string RankLabelText { get; set; } = "—";
    public Brush RankFg { get; set; } = Palette.Muted;
    public string RatingText { get; set; } = "—";
    public ImageSource? Jacket { get; set; }
    public string Tooltip { get; set; } = "";
}

public sealed class AudioItemVm
{
    public required Song Song { get; init; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Meta { get; set; } = "";
    public string Badge { get; set; } = "";
    public Brush BadgeBg { get; set; } = Palette.PrimarySoft;
    public Brush BadgeFg { get; set; } = Palette.PrimaryDeep;
}

public sealed class CustomItemVm
{
    public int MusicId { get; set; }
    public string RemoveAutomationId => $"custom-remove-{MusicId}";
    public string Title { get; set; } = "";
    public string IdText { get; set; } = "";
    public string SubLine { get; set; } = "";
    public string ChartsText { get; set; } = "";
    public string AudioText { get; set; } = "";
    public string TimeText { get; set; } = "";
    public ImageSource? Jacket { get; set; }
}

public static class VmFactory
{
    public static SongCardVm SongCard(B50Entry e, JacketService? jackets)
    {
        var idx = e.DifficultyIndex ?? 0;
        var diff = !string.IsNullOrWhiteSpace(e.Difficulty) ? e.Difficulty! : (idx is >= 0 and < 5 ? Palette.DifficultyNames[idx] : "—");
        var (bg, fg) = Palette.DifficultyColors(idx);
        var constText = e.Constant.HasValue ? e.Constant.Value.ToString("0.0", CultureInfo.InvariantCulture)
            : !string.IsNullOrWhiteSpace(e.LevelText) ? e.LevelText! : "—";
        var achv = e.Achievement.HasValue ? e.Achievement.Value.ToString("0.0000", CultureInfo.InvariantCulture) + "%" : "—";
        return new SongCardVm
        {
            RankText = (e.Rank > 0 ? e.Rank : 0).ToString("00", CultureInfo.InvariantCulture),
            Title = string.IsNullOrWhiteSpace(e.Title) ? "—" : e.Title!,
            Artist = string.IsNullOrWhiteSpace(e.Artist) ? "—" : e.Artist!,
            DifficultyText = diff.ToUpperInvariant(),
            DiffBg = bg,
            DiffFg = fg,
            ConstantText = constText,
            AchievementText = achv,
            RankLabelText = string.IsNullOrWhiteSpace(e.RankLabel) ? "—" : e.RankLabel!,
            RankFg = Palette.RankColor(e.RankLabel),
            RatingText = e.Rating.HasValue ? e.Rating.Value.ToString(CultureInfo.InvariantCulture) : "—",
            Jacket = ImageCache.ForSong(e.MusicId, jackets),
            Tooltip = $"{e.Title ?? "—"} — {e.Artist ?? "—"}\n{diff} · 定数 {constText} · 达成率 {achv} · 单曲 Rating {e.Rating?.ToString() ?? "—"}" + (string.IsNullOrWhiteSpace(e.VersionName) ? "" : $"\n版本：{e.VersionName}"),
        };
    }

    public static CustomItemVm Custom(ImportedChartItem item, JacketService? jackets)
    {
        var charts = string.Join("  ·  ", (item.Charts ?? new List<ImportedChartSummary>()).Select(c =>
        {
            var (_, _) = Palette.DifficultyColors(c.DifficultyIndex);
            return $"{Palette.DifficultyNames[Math.Clamp(c.DifficultyIndex, 0, 4)]} {c.Constant.ToString("0.0", CultureInfo.InvariantCulture)}";
        }));
        return new CustomItemVm
        {
            MusicId = item.MusicId,
            Title = string.IsNullOrWhiteSpace(item.Title) ? "—" : item.Title,
            IdText = $"#{item.MusicId}",
            SubLine = string.Join("  ·  ", new[] { item.Artist, string.IsNullOrWhiteSpace(item.Designer) ? null : "谱师 " + item.Designer }.Where(s => !string.IsNullOrWhiteSpace(s))),
            ChartsText = charts.Length > 0 ? charts : "—",
            AudioText = string.IsNullOrWhiteSpace(item.AudioSourceTitle) ? "—" : item.AudioSourceTitle!,
            TimeText = FormatTime(item.CreatedAt),
            Jacket = ImageCache.ForSong(item.MusicId, jackets),
        };
    }

    public static string FormatTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "—";
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
            return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return iso!;
    }
}
