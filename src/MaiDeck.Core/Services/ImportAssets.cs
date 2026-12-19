namespace MaiDeck.Services;

/// <summary>
/// Static fallback assets for the importer (no external image library needed).
/// </summary>
public static class ImportAssets
{
    // 256x256 teal/violet cover generated for MaiDeck; also serves as the last-resort default cover
    // when assets/default_cover.png has not been provided by the distribution.
    public const string FallbackCoverPngBase64 =
        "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" +
        "5v8V/w8kbyLiMPdjXQAAAABJRU5ErkJggg==";

    private static byte[]? _fallbackPng;

    /// <summary>Decoded fallback PNG bytes (cached). Always a valid PNG (> 100 bytes).</summary>
    public static byte[] FallbackCoverPng() => _fallbackPng ??= Convert.FromBase64String(FallbackCoverPngBase64);

    /// <summary>Official genre names (ids 101..106 can be used by self-made charts; 107 = 宴会场 is not supported here).</summary>
    public static readonly Dictionary<int, string> GenreNames = new()
    {
        [101] = "POPS＆アニメ",
        [102] = "niconico＆ボーカロイド",
        [103] = "東方Project",
        [104] = "ゲーム＆バラエティ",
        [105] = "maimai",
        [106] = "オンゲキ＆CHUNITHM",
    };
}
