using System.Text;
using System.Text.RegularExpressions;

namespace MaiDeck.Services;

/// <summary>Small, dependency-free helpers shared by the import pipeline.</summary>
public static class ImportUtil
{
    public static readonly string[] AudioExtensions =
        { ".mp3", ".ogg", ".wav", ".m4a", ".aac", ".flac", ".opus", ".wma" };

    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };

    static ImportUtil()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { /* best effort */ }
    }

    /// <summary>Explorer / macOS metadata that must never be treated as chart content.</summary>
    public static bool IsJunkRelativePath(string? rel)
    {
        var norm = (rel ?? "").Replace('\\', '/');
        foreach (var seg in norm.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) return true;
            if (seg.StartsWith("._", StringComparison.Ordinal)) return true;
            if (seg.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)) return true;
            if (seg.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Normalise a relative path to forward slashes and strip leading "./" / "/".</summary>
    public static string NormalizeRelative(string? rel)
    {
        var s = (rel ?? "").Trim().Replace('\\', '/');
        while (s.StartsWith("./", StringComparison.Ordinal)) s = s[2..];
        s = s.TrimStart('/');
        return s;
    }

    /// <summary>True when <paramref name="rel"/> is a plain relative path (no drive, no root, no "..").</summary>
    public static bool IsSafeRelative(string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return false;
        var norm = (rel ?? "").Replace('\\', '/');
        if (norm.StartsWith('/')) return false;
        if (norm.Length >= 2 && norm[1] == ':') return false;
        foreach (var seg in norm.Split('/', StringSplitOptions.None))
        {
            if (seg == "..") return false;
        }
        return true;
    }

    /// <summary>True when <paramref name="path"/> is strictly inside <paramref name="root"/>.</summary>
    public static bool IsWithin(string root, string path)
    {
        try
        {
            var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
            var p = Path.GetFullPath(path);
            return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Detect PNG / JPEG by magic bytes. Returns "png", "jpg", "jpeg" or null.</summary>
    public static string? SniffImageExt(byte[]? data)
    {
        if (data is null || data.Length < 8) return null;
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return "png";
        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "jpg";
        return null;
    }

    /// <summary>
    /// Decode text bytes that may come from Simai charts written on Japanese / Chinese Windows:
    /// BOM first, then strict UTF-8, then GB18030, then Shift-JIS, then Latin-1 as a last resort.
    /// </summary>
    public static string DecodeText(byte[] bytes)
    {
        if (bytes is null || bytes.Length == 0) return "";
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { /* not UTF-8 */ }

        try { return Encoding.GetEncoding(54936).GetString(bytes); } // GB18030 (GBK superset)
        catch { /* not Chinese */ }

        try { return Encoding.GetEncoding(932).GetString(bytes); } // Shift-JIS
        catch { /* not Japanese */ }

        return Encoding.Latin1.GetString(bytes);
    }

    public static string ReadTextFile(string path) => DecodeText(File.ReadAllBytes(path));

    private static readonly Regex TrailingDiffRegex = new(@"_(\d{1,2})$", RegexOptions.Compiled);

    /// <summary>
    /// Derive a display title from an uploaded file / folder name when the package has no
    /// Music.xml / &amp;title: strip extension, and for single ma2 files also strip a "_NN" suffix.
    /// </summary>
    public static string TitleFromSourceName(string? sourceName)
    {
        var name = Path.GetFileName((sourceName ?? "").Replace('\\', '/').TrimEnd('/'));
        if (string.IsNullOrWhiteSpace(name)) return "";
        var ext = Path.GetExtension(name);
        if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".ma2", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            name = Path.GetFileNameWithoutExtension(name);
        }
        var m = TrailingDiffRegex.Match(name);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var d) && d >= 0 && d <= 4 && m.Index > 0)
            name = name[..m.Index];
        return name.Trim();
    }

    /// <summary>Split text into lines accepting CRLF, LF and lone CR.</summary>
    public static IEnumerable<string> SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n' || c == '\r')
            {
                yield return text.Substring(start, i - start);
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                start = i + 1;
            }
        }
        if (start < text.Length) yield return text.Substring(start);
    }
}
