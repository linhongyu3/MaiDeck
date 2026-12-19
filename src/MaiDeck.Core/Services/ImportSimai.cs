using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MaiDeck.Services;

/// <summary>Parsed maidata.txt header fields (keys are lower-case, values keep their line layout).</summary>
public sealed class SimaiMaidata
{
    public Dictionary<string, string> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sorted <c>&amp;inote_N</c> numbers that carry a non-empty chart body.</summary>
    public List<int> InoteLevels { get; } = new();

    public string? Get(string key) => Fields.TryGetValue(key, out var v) ? v : null;

    public string GetClean(string key) => Clean(Get(key));

    public static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\r", "").Trim();
    }

    public string? Title => NullIfEmpty(GetClean("title"));
    public string? Artist => NullIfEmpty(GetClean("artist"));
    public string? Designer => NullIfEmpty(GetClean("des"));

    public string? GetInote(int level) => Fields.TryGetValue($"inote_{level}", out var v) ? v : null;

    public string? GetLevelRaw(int level) => NullIfEmpty(GetClean($"lv_{level}"));

    public string? GetChartDesigner(int level) => NullIfEmpty(GetClean($"des_{level}"));

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

/// <summary>How one maidata <c>&amp;inote_N</c> level was mapped onto a game difficulty slot.</summary>
public sealed class SimaiLevelMap
{
    public int MaidataLevel { get; set; }

    /// <summary>0 BASIC … 4 Re:MASTER, or -1 when the level could not be mapped (skipped).</summary>
    public int DifficultyIndex { get; set; } = -1;

    /// <summary>standard | mcm7 | mcm8 | mcm0 | fallback | skipped</summary>
    public string Kind { get; set; } = "standard";
}

/// <summary>
/// Pure parsing rules for Simai maidata.txt.  The difficulty mapping mirrors
/// MaiChartManager's <c>MaidataImportService.MapMaidataLevelToGame</c>:
/// <list type="bullet">
/// <item>2..6 → BASIC..Re:MASTER (0..4)</item>
/// <item>7, 8 → first free of [MASTER, Re:MASTER, BASIC]</item>
/// <item>0 → first free of [BASIC, MASTER, Re:MASTER]</item>
/// <item>anything else (1, 9, …) → first remaining free slot, with a warning</item>
/// </list>
/// </summary>
public static class SimaiMaidataParser
{
    private static readonly Regex LevelRegex = new(@"^\s*(\d+)(?:\.(\d+))?\s*(\+)?", RegexOptions.Compiled);
    private static readonly Regex NumberRegex = new(@"-?\d+(?:\.\d+)?", RegexOptions.Compiled);
    private static readonly Regex InoteKeyRegex = new(@"^inote_(\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LevelKeyRegex = new(@"^lv_(\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Parse a maidata.txt body into header fields + level list.</summary>
    public static SimaiMaidata Parse(string text)
    {
        var md = new SimaiMaidata();
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        string? curKey = null;
        var sb = new StringBuilder();
        void Flush()
        {
            if (curKey is not null) md.Fields[curKey] = sb.ToString();
            curKey = null;
            sb.Clear();
        }

        foreach (var line in lines)
        {
            if (line.Length > 1 && line[0] == '&')
            {
                var eq = line.IndexOf('=');
                if (eq > 1)
                {
                    Flush();
                    curKey = line[1..eq].Trim().ToLowerInvariant();
                    sb.Append(line[(eq + 1)..]);
                    continue;
                }
            }
            if (curKey is not null) sb.Append('\n').Append(line);
        }
        Flush();

        foreach (var kv in md.Fields)
        {
            var m = InoteKeyRegex.Match(kv.Key);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                && !string.IsNullOrWhiteSpace(kv.Value))
            {
                if (!md.InoteLevels.Contains(n)) md.InoteLevels.Add(n);
            }
        }
        md.InoteLevels.Sort();
        return md;
    }

    /// <summary>All <c>&amp;lv_N</c> keys present in the maidata (regardless of whether inote_N exists).</summary>
    public static List<int> LevelKeys(SimaiMaidata md)
    {
        var result = new List<int>();
        foreach (var kv in md.Fields)
        {
            var m = LevelKeyRegex.Match(kv.Key);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && !result.Contains(n)) result.Add(n);
        }
        result.Sort();
        return result;
    }

    /// <summary>
    /// Parse a Simai level/constant string: "13+" → 13.5 (contract), "13.7" → 13.7, "13" → 13.0.
    /// Trailing noise such as "13.7?" is ignored. Returns null when no leading number exists.
    /// </summary>
    public static double? ParseConstant(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().Replace('＋', '+').Replace('．', '.').Replace('。', '.');
        var m = LevelRegex.Match(s);
        if (!m.Success) return null;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) return null;
        double frac;
        if (m.Groups[2].Success)
            frac = double.Parse("0." + m.Groups[2].Value, CultureInfo.InvariantCulture);
        else if (m.Groups[3].Success)
            frac = 0.5; // contract: "13+" means 13.5
        else
            frac = 0.0;
        return Math.Round(whole + frac, 2);
    }

    /// <summary>Take the first numeric token out of a value such as "180" or "180.5, 200".</summary>
    public static double? ParseFirstNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = NumberRegex.Match(raw);
        if (!m.Success) return null;
        return double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>Map maidata levels to game difficulty indexes (MCM rules + graceful fallback).</summary>
    public static List<SimaiLevelMap> MapLevels(IReadOnlyList<int> levels)
    {
        var sorted = levels.Distinct().OrderBy(x => x).ToList();
        var used = new bool[5];
        var result = new Dictionary<int, SimaiLevelMap>();

        void Put(int lv, int target, string kind)
        {
            if (target < 0 || target > 4 || used[target]) return;
            used[target] = true;
            result[lv] = new SimaiLevelMap { MaidataLevel = lv, DifficultyIndex = target, Kind = kind };
        }

        // 1) standard green/red/yellow/purple/white: &inote_2..6 → 0..4
        foreach (var lv in sorted)
            if (lv >= 2 && lv <= 6) Put(lv, lv - 2, "standard");

        // 2) 7/8 → MASTER, Re:MASTER, BASIC (first free)
        var nonStandard7 = new[] { 3, 4, 0 };
        foreach (var lv in sorted)
        {
            if (lv is not (7 or 8)) continue;
            foreach (var t in nonStandard7)
            {
                if (used[t]) continue;
                Put(lv, t, lv == 7 ? "mcm7" : "mcm8");
                break;
            }
        }

        // 3) 0 → BASIC, MASTER, Re:MASTER (first free)
        var nonStandard0 = new[] { 0, 3, 4 };
        foreach (var lv in sorted)
        {
            if (lv != 0) continue;
            foreach (var t in nonStandard0)
            {
                if (used[t]) continue;
                Put(lv, t, "mcm0");
                break;
            }
        }

        // 4) anything else (1, 9, …): best effort — first remaining slot; skipped when the 5 slots are full
        foreach (var lv in sorted)
        {
            if (result.ContainsKey(lv)) continue;
            foreach (var t in new[] { 0, 1, 2, 3, 4 })
            {
                if (used[t]) continue;
                Put(lv, t, "fallback");
                break;
            }
        }

        foreach (var lv in sorted)
        {
            if (!result.ContainsKey(lv))
                result[lv] = new SimaiLevelMap { MaidataLevel = lv, DifficultyIndex = -1, Kind = "skipped" };
        }

        return result.Values.OrderBy(x => x.MaidataLevel).ToList();
    }
}
