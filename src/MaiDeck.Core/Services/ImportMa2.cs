using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MaiDeck.Services;

/// <summary>Raw observations about a MA2 file's note population.</summary>
public sealed class Ma2NotesInfo
{
    /// <summary>Value of the <c>T_NUM_ALL</c> stats record when the file carries one.</summary>
    public int? NumAll { get; set; }

    /// <summary>Note events counted line by line (TAP/HLD/STR/TTP/THO + every slide head, CN continuations excluded).</summary>
    public int Counted { get; set; }

    public bool HasStatsTrailer => NumAll.HasValue;
}

/// <summary>
/// Note counting for MA2 (both the 1.03 three-letter format and the 1.05 prefixed format).
/// <para>
/// Counting rule (verified against official 1.70/1.71 data: Music.xml maxNotes == T_NUM_ALL and
/// equals the number of emitted note events): every TAP / HLD / STR / TTP / THO note counts 1;
/// every slide *head* (NM*/BR*/EX*/BX* + slide type, or a 3-letter slide type in 1.03) counts 1;
/// connected-slide continuations (<c>CN…</c>) do not add a note; the star head + slide body of
/// "3-5" are two events (STR + SLD), which is how maimai itself counts them.
/// </para>
/// </summary>
public static class Ma2Notes
{
    private static readonly HashSet<string> NoteTypes = new(StringComparer.Ordinal)
    {
        "TAP", "STR", "HLD", "TTP", "THO",
        // slide type codes (MuConvert.mai.SlideType.ToString())
        "SI_", "SV_", "SCL", "SCR", "SUL", "SUR", "SXL", "SXR",
        "SLL", "SLR", "SSL", "SSR", "SF_",
        // defensive: some hand-written / converted files use the generic SLD code
        "SLD",
    };

    // MA2 1.03 short codes → their 1.05 equivalents that are taps/breaks/EX.
    private static readonly Dictionary<string, string> LegacyAliases = new(StringComparer.Ordinal)
    {
        ["BRK"] = "BRTAP",
        ["XTP"] = "EXTAP",
        ["XHO"] = "EXHLD",
        ["BST"] = "BRSTR",
        ["XST"] = "EXSTR",
    };

    private static bool IsStatsRecord(string trimmed)
    {
        return trimmed.StartsWith("T_REC", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("T_NUM", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("T_JUDGE", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("TTM_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseTNumAll(string trimmed, out int value)
    {
        value = 0;
        if (!trimmed.StartsWith("T_NUM_ALL", StringComparison.OrdinalIgnoreCase)) return false;
        var rest = trimmed["T_NUM_ALL".Length..].Trim();
        if (rest.Length == 0) return false;
        var token = rest.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token is not null && int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Inspect MA2 text: read T_NUM_ALL (if any) and count note lines independently.</summary>
    public static Ma2NotesInfo Inspect(string text)
    {
        var info = new Ma2NotesInfo();
        var inStats = false;
        foreach (var raw in ImportUtil.SplitLines(text))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (IsStatsRecord(line))
            {
                inStats = true;
                if (TryParseTNumAll(line, out var n)) info.NumAll = n;
                continue;
            }
            if (inStats) continue;

            var cols = line.Split('\t');
            if (cols.Length < 4) continue;
            if (!int.TryParse(cols[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) continue;
            if (!int.TryParse(cols[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) continue;
            if (!int.TryParse(cols[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) continue;

            var cmd = cols[0].Trim();
            if (cmd.Length == 3)
            {
                if (LegacyAliases.TryGetValue(cmd, out var mapped))
                {
                    // BRK / XTP / XHO / BST / XST are always a note event
                    if (mapped.Length == 5) info.Counted++;
                    continue;
                }
                if (cmd == "CN" || cmd.StartsWith("CN", StringComparison.Ordinal) && NoteTypes.Contains(cmd[2..]))
                    continue;
                if (NoteTypes.Contains(cmd)) info.Counted++;
            }
            else if (cmd.Length == 5)
            {
                var md = cmd[..2];
                var code = cmd[2..5];
                if (md.Equals("CN", StringComparison.OrdinalIgnoreCase)) continue; // connected slide continuation
                if (NoteTypes.Contains(code)) info.Counted++;
            }
        }
        return info;
    }

    /// <summary>
    /// Decide the note count for a chart. T_NUM_ALL wins when present (it is exactly what the game's
    /// NotesReader stores as maxNotes), otherwise the independent line count is used.
    /// </summary>
    public static (int Notes, string Source, List<string> Warnings) Resolve(Ma2NotesInfo info, string displayName)
    {
        var warnings = new List<string>();
        if (info.NumAll is int n && n > 0)
        {
            if (info.Counted > 0 && info.Counted != n)
                warnings.Add($"MA2 的 T_NUM_ALL（{n}）与逐行音符统计（{info.Counted}）不一致（{displayName}），以 T_NUM_ALL 为准");
            return (n, "T_NUM_ALL", warnings);
        }
        if (info.Counted > 0)
        {
            warnings.Add($"MA2 缺少 T_NUM_ALL 统计行（{displayName}），已按逐行音符统计为 {info.Counted}；安装时会补写 T_NUM_ALL");
            return (info.Counted, "counted", warnings);
        }
        return (0, "none", warnings);
    }

    /// <summary>
    /// Append <c>T_NUM_ALL</c> to a MA2 file that lacks one so the game's NotesReader reports the
    /// same maxNotes as Music.xml. Files that already carry the stats trailer are returned unchanged.
    /// </summary>
    public static byte[] AppendTrailerIfMissing(byte[] original, Ma2NotesInfo info, int notes)
    {
        if (info.HasStatsTrailer || notes <= 0) return original;
        var tail = Encoding.ASCII.GetBytes($"T_NUM_ALL\t{notes}\n");
        var needsNewline = original.Length > 0 && original[^1] != (byte)'\n' && original[^1] != (byte)'\r';
        var extra = needsNewline ? 1 : 0;
        var result = new byte[original.Length + extra + tail.Length];
        Buffer.BlockCopy(original, 0, result, 0, original.Length);
        var pos = original.Length;
        if (needsNewline) result[pos++] = (byte)'\n';
        Buffer.BlockCopy(tail, 0, result, pos, tail.Length);
        return result;
    }
}

/// <summary>One &lt;notesData&gt;&lt;Notes&gt; slot parsed from a package's Music.xml.</summary>
public sealed class Ma2MusicXmlNote
{
    public int Index { get; set; }
    public string Path { get; set; } = "";
    public int Level { get; set; }
    public int LevelDecimal { get; set; }
    public string Designer { get; set; } = "";
    public int MaxNotes { get; set; }
    public bool IsEnabled { get; set; }

    public double? Constant => Level > 0 ? Math.Round(Level + LevelDecimal / 10.0, 2) : null;
}

/// <summary>Fields MaiDeck reads from a MA2 package's optional Music.xml.</summary>
public sealed class Ma2MusicXmlInfo
{
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Designer { get; set; }
    public double? Bpm { get; set; }
    public List<Ma2MusicXmlNote> Notes { get; set; } = new();
}

/// <summary>Tolerant Music.xml reader for MA2 packages (never throws; problems become warnings).</summary>
public static class Ma2MusicXmlParser
{
    private static XElement? Child(XElement? parent, string localName)
    {
        return parent?.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase));
    }

    private static string Txt(XElement? el) => (el?.Value ?? "").Trim();

    private static int IntOf(string? s) =>
        int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static double DblOf(string? s) =>
        double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0.0;

    public static Ma2MusicXmlInfo? TryParse(string xmlPath, List<string> warnings)
    {
        try
        {
            var doc = XDocument.Load(xmlPath, LoadOptions.None);
            var root = doc.Root;
            if (root is null || !root.Name.LocalName.Equals("MusicData", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("Music.xml 的根节点不是 <MusicData>，已忽略其中的元数据");
                return null;
            }

            var info = new Ma2MusicXmlInfo
            {
                Title = NullIfEmpty(Txt(Child(Child(root, "name"), "str"))),
                Artist = NullIfEmpty(Txt(Child(Child(root, "artistName"), "str"))),
                Bpm = NullIfZero(DblOf(Txt(Child(root, "bpm")))),
            };

            var notesRoot = Child(root, "notesData");
            if (notesRoot is not null)
            {
                var idx = 0;
                foreach (var n in notesRoot.Elements().Where(e => e.Name.LocalName.Equals("Notes", StringComparison.OrdinalIgnoreCase)))
                {
                    var note = new Ma2MusicXmlNote
                    {
                        Index = idx,
                        Path = Txt(Child(Child(n, "file"), "path")),
                        Level = IntOf(Txt(Child(n, "level"))),
                        LevelDecimal = IntOf(Txt(Child(n, "levelDecimal"))),
                        Designer = Txt(Child(Child(n, "notesDesigner"), "str")),
                        MaxNotes = IntOf(Txt(Child(n, "maxNotes"))),
                        IsEnabled = string.Equals(Txt(Child(n, "isEnable")), "true", StringComparison.OrdinalIgnoreCase),
                    };
                    info.Notes.Add(note);
                    idx++;
                }
            }

            info.Designer = info.Notes.Select(n => n.Designer).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));
            return info;
        }
        catch (Exception ex)
        {
            warnings.Add($"Music.xml 解析失败（{Path.GetFileName(xmlPath)}：{ex.Message}），将按文件名推断难度");
            return null;
        }
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
    private static double? NullIfZero(double v) => v > 0 ? v : null;
}

/// <summary>Difficulty index from a MA2 file name suffix (<c>_00.ma2</c> … <c>_04.ma2</c>).</summary>
public static class Ma2FileName
{
    private static readonly Regex SuffixRegex = new(@"_(\d{1,2})\.ma2$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static int? DifficultyFromName(string path)
    {
        var name = Path.GetFileName(path);
        var m = SuffixRegex.Match(name);
        if (!m.Success) return null;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d)) return null;
        return d >= 0 && d <= 4 ? d : null;
    }
}
