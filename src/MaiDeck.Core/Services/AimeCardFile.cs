using System.Text.RegularExpressions;

namespace MaiDeck.Services;

/// <summary>Result of reading an Aime card (from DEVICE\aime.txt / felica.txt, a PC/SC reader, or manual input).</summary>
public sealed class AimeCardReadResult
{
    /// <summary>20-char (classic Aime / Mifare) or 16-char (FeliCa IDm) card number.</summary>
    public string? AccessCode { get; set; }
    public string? FilePath { get; set; }
    public string? Error { get; set; }
    /// <summary>"aime.txt" | "felica.txt" | "reader" | "manual".</summary>
    public string? Source { get; set; }
    /// <summary>"Mifare Classic 1K" | "FeliCa" | "Classic Aime (20 位)" | "FeliCa (16 位)".</summary>
    public string? CardKind { get; set; }
    public string? ReaderName { get; set; }
    public bool Found => !string.IsNullOrEmpty(AccessCode);
}

/// <summary>
/// Reads Aime card numbers:
///   * the simulator's local card files: &lt;Package&gt;\DEVICE\aime.txt (20 chars) and felica.txt (16 chars);
///   * (physical cards are read by <see cref="AimePcscReader"/> via a PC/SC reader, or entered manually).
/// Read-only; nothing is written.
/// </summary>
public static class AimeCardFile
{
    private static readonly Regex CodeRegex = new(@"^[0-9A-Za-z]+$", RegexOptions.Compiled);

    /// <summary>Trim separators and uppercase for comparisons. Classic Aime: 20 hex chars; FeliCa IDm: 16 hex chars.</summary>
    public static string Normalize(string? code)
    {
        if (string.IsNullOrEmpty(code)) return "";
        var chars = code.Where(char.IsLetterOrDigit).ToArray();
        return new string(chars).ToUpperInvariant();
    }

    public static bool IsValidCode(string? code, out string normalized)
    {
        normalized = Normalize(code);
        return (normalized.Length == 16 || normalized.Length == 20) && CodeRegex.IsMatch(normalized);
    }

    public static bool Matches(string? a, string? b)
    {
        if (!IsValidCode(a, out var na) || !IsValidCode(b, out var nb)) return false;
        return string.Equals(na, nb, StringComparison.Ordinal);
    }

    /// <summary>Hide the middle of the card number, e.g. "1360 •••• •••• 4109" (or 16-char: "0123 ••• •••• CDEF").</summary>
    public static string Mask(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "—";
        var c = Normalize(code);
        if (c.Length <= 8) return c.Length <= 4 ? c : c[..2] + new string('•', c.Length - 4) + c[^2..];
        if (c.Length == 16) return c[..4] + " ••• •••• " + c[^4..];
        return c[..4] + " •••• •••• " + c[^4..];
    }

    /// <summary>The simulator's card files, in priority order (virtual Aime first, then FeliCa record).</summary>
    public static List<string> CandidateFiles(GamePaths paths)
    {
        var list = new List<string>();
        try
        {
            string? pkg = paths.PackageDir;
            if (string.IsNullOrWhiteSpace(pkg) && !string.IsNullOrWhiteSpace(paths.StreamingAssets))
                pkg = Directory.GetParent(paths.StreamingAssets!)?.Parent?.FullName;
            if (!string.IsNullOrWhiteSpace(pkg))
            {
                list.Add(Path.Combine(pkg!, "DEVICE", "aime.txt"));
                list.Add(Path.Combine(pkg!, "DEVICE", "felica.txt"));
            }
        }
        catch
        {
            // ignore
        }
        return list;
    }

    public static string? DefaultPath(GamePaths paths) => CandidateFiles(paths).FirstOrDefault();

    public static AimeCardReadResult Read(GamePaths paths, string? explicitPath = null)
    {
        var candidates = string.IsNullOrWhiteSpace(explicitPath) ? CandidateFiles(paths) : new List<string> { explicitPath! };
        if (candidates.Count == 0)
            return new AimeCardReadResult { Error = "未检测到游戏路径，无法定位 DEVICE\\aime.txt / felica.txt；可使用「读取实体 Aime 卡」或手动卡号。" };

        var errors = new List<string>();
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var text = File.ReadAllText(path).Trim();
                var source = Path.GetFileName(path).ToLowerInvariant();
                if (!IsValidCode(text, out _))
                {
                    errors.Add($"{source} 中没有有效的卡号（应为 20 位经典 Aime 或 16 位 FeliCa 卡号，仅字母数字）");
                    continue;
                }
                var kind = text.Length == 20 ? "Classic Aime（20 位）" : "FeliCa（16 位）";
                return new AimeCardReadResult { AccessCode = text, FilePath = path, Source = source, CardKind = kind };
            }
            catch (Exception ex)
            {
                errors.Add($"读取 {Path.GetFileName(path)} 失败：{ex.Message}");
            }
        }

        if (errors.Count > 0)
            return new AimeCardReadResult { Error = string.Join("；", errors), Source = "file" };
        return new AimeCardReadResult
        {
            Error = "未找到本机 Aime 卡文件 DEVICE\\aime.txt 或 felica.txt（实体卡请用「读取实体 Aime 卡」或手动输入卡号，虚拟卡请先启动一次游戏）",
        };
    }
}
