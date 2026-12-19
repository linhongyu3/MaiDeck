using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MaiDeck.Models;
using MaiDeck.Services;

namespace MaiDeck.Helpers;

public sealed class AimePlayVm
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public ImageSource? Jacket { get; set; }
    public string DifficultyText { get; set; } = "";
    public Brush DiffBg { get; set; } = Palette.Muted;
    public Brush DiffFg { get; set; } = Palette.White;
    public string LevelMeta { get; set; } = "";
    public string AchievementText { get; set; } = "";
    public string RankLabel { get; set; } = "";
    public Brush RankFg { get; set; } = Palette.Muted;
    public string DxText { get; set; } = "";
    public string ComboText { get; set; } = "";
    public string SyncText { get; set; } = "";
    public string TrackDateText { get; set; } = "";
    public string JudgementText { get; set; } = "";
    public string FastLateText { get; set; } = "";
    public string RatingChangeText { get; set; } = "";
    public Brush RatingChangeFg { get; set; } = Palette.Muted;
    public Visibility RatingChangeVisibility { get; set; } = Visibility.Collapsed;
    public Visibility NewBadgeVisibility { get; set; } = Visibility.Collapsed;
}

public sealed class AimeScoreVm
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public ImageSource? Jacket { get; set; }
    public string DifficultyText { get; set; } = "";
    public Brush DiffBg { get; set; } = Palette.Muted;
    public Brush DiffFg { get; set; } = Palette.White;
    public string LevelMeta { get; set; } = "";
    public string AchievementText { get; set; } = "";
    public string RankLabel { get; set; } = "";
    public Brush RankFg { get; set; } = Palette.Muted;
    public string SubText { get; set; } = "";
}

public static class AimeVmFactory
{
    private static string LevelMeta(double? constant, string? levelText)
    {
        if (constant is > 0) return $"定数 {constant.Value.ToString("0.0", CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(levelText)) return $"等级 {levelText}";
        return "";
    }

    public static AimePlayVm Play(AimePlay p, JacketService? jackets)
    {
        var (bg, fg) = Palette.DifficultyColors(p.DifficultyIndex);
        var vm = new AimePlayVm
        {
            Title = string.IsNullOrWhiteSpace(p.Title) ? "—" : p.Title,
            Artist = string.IsNullOrWhiteSpace(p.Artist) ? "—" : p.Artist,
            Jacket = ImageCache.ForSong(p.MusicId, jackets),
            DifficultyText = string.IsNullOrWhiteSpace(p.Difficulty) ? "—" : p.Difficulty.ToUpperInvariant(),
            DiffBg = bg,
            DiffFg = fg,
            LevelMeta = LevelMeta(p.Constant, p.LevelText),
            AchievementText = p.Achievement.ToString("0.0000", CultureInfo.InvariantCulture) + "%",
            RankLabel = p.RankLabel,
            RankFg = Palette.RankColor(p.RankLabel),
            DxText = $"DX {p.DxScore} / {p.MaxDxScore}",
            ComboText = $"COMBO {p.MaxCombo} / {p.TotalCombo}",
            SyncText = p.MaxSync > 0 || p.TotalSync > 0 ? $"SYNC {p.MaxSync} / {p.TotalSync}" : "",
            TrackDateText = string.Join("  ·  ", new[]
            {
                p.Track > 0 ? $"第 {p.Track} 首" : null,
                string.IsNullOrWhiteSpace(p.PlayDate) ? null : p.PlayDate,
            }.Where(x => !string.IsNullOrWhiteSpace(x))),
            JudgementText = $"CRITICAL PERFECT {p.CriticalPerfect}  ·  PERFECT {p.Perfect}  ·  GREAT {p.Great}  ·  GOOD {p.Good}  ·  MISS {p.Miss}",
            FastLateText = p.FastCount > 0 || p.LateCount > 0 ? $"FAST {p.FastCount} / LATE {p.LateCount}" : "",
            NewBadgeVisibility = p.IsNewRecord ? Visibility.Visible : Visibility.Collapsed,
        };
        if (p.AfterRating.HasValue)
        {
            vm.RatingChangeVisibility = Visibility.Visible;
            var before = p.BeforeRating ?? p.AfterRating.Value;
            var delta = p.AfterRating.Value - before;
            vm.RatingChangeText = delta == 0
                ? $"Rating {p.AfterRating.Value}（不变）"
                : $"Rating {before} → {p.AfterRating.Value}（{delta:+#;-#;0}）";
            vm.RatingChangeFg = delta > 0 ? Palette.B("#0F9D6B") : delta < 0 ? Palette.Danger : Palette.Muted;
        }
        return vm;
    }

    public static AimeScoreVm Score(AimeScore s, JacketService? jackets)
    {
        var (bg, fg) = Palette.DifficultyColors(s.DifficultyIndex);
        return new AimeScoreVm
        {
            Title = string.IsNullOrWhiteSpace(s.Title) ? "—" : s.Title,
            Artist = string.IsNullOrWhiteSpace(s.Artist) ? "—" : s.Artist,
            Jacket = ImageCache.ForSong(s.MusicId, jackets),
            DifficultyText = string.IsNullOrWhiteSpace(s.Difficulty) ? "—" : s.Difficulty.ToUpperInvariant(),
            DiffBg = bg,
            DiffFg = fg,
            LevelMeta = LevelMeta(s.Constant, s.LevelText),
            AchievementText = s.Achievement.ToString("0.0000", CultureInfo.InvariantCulture) + "%",
            RankLabel = s.RankLabel,
            RankFg = Palette.RankColor(s.RankLabel),
            SubText = $"游玩 {s.PlayCount} 次  ·  DX {s.DxScore}" + (s.IsFullCombo ? "  ·  FC" : "") + (s.IsFullSync ? "  ·  FS" : ""),
        };
    }
}
